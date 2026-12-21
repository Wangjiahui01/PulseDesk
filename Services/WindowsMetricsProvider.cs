using System.Diagnostics;
using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using PulseDesk.Models;

namespace PulseDesk.Services;

public sealed class WindowsMetricsProvider : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
        public ulong ToUInt64() => ((ulong)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessorPowerInformation
    {
        public uint Number;
        public uint MaxMhz;
        public uint CurrentMhz;
        public uint MhzLimit;
        public uint MaxIdleState;
        public uint CurrentIdleState;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetLogicalProcessorInformationEx(int relationshipType, IntPtr buffer, ref uint returnedLength);

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern uint CallNtPowerInformation(
        int informationLevel,
        IntPtr inputBuffer,
        uint inputBufferLength,
        [Out] ProcessorPowerInformation[] outputBuffer,
        uint outputBufferLength);

    private ulong _lastIdle;
    private ulong _lastKernel;
    private ulong _lastUser;
    private bool _hasCpuBaseline;
    private double _lastCpuLoad;

    private readonly Dictionary<string, (long Sent, long Received, DateTime At)> _networkHistory = new();
    private double _lastNetUpKbps;
    private double _lastNetDownKbps;
    private string _lastNetworkName = string.Empty;

    private PerformanceCounter? _diskTimeCounter;
    private PerformanceCounter? _diskReadCounter;
    private PerformanceCounter? _diskWriteCounter;
    private bool _diskCountersUnavailable;
    private double _lastDiskActive;
    private double _lastDiskReadMBs;
    private double _lastDiskWriteMBs;

    private readonly Dictionary<int, (TimeSpan Cpu, DateTime At)> _processCpuHistory = new();
    private readonly Dictionary<int, string> _processNameHistory = new();
    private DateTime _lastProcessSample = DateTime.MinValue;
    private IReadOnlyList<ProcessRow> _lastProcesses = Array.Empty<ProcessRow>();

    private DateTime _lastVolumeSample = DateTime.MinValue;
    private IReadOnlyList<VolumeRow> _cachedVolumes = Array.Empty<VolumeRow>();
    private readonly object _diskHealthGate = new();
    private Task<IReadOnlyList<PhysicalDiskRow>>? _diskHealthTask;
    private DateTime _lastDiskHealthCompletedUtc = DateTime.MinValue;
    private IReadOnlyList<PhysicalDiskRow> _cachedPhysicalDisks = Array.Empty<PhysicalDiskRow>();

    private readonly int _logicalProcessors;
    private readonly int _physicalCores;
    private readonly string _motherboardName;
    private readonly string _biosVersion;
    private readonly string _osName;
    private readonly string _cpuName;

    public bool IsElevated { get; }

    public WindowsMetricsProvider()
    {
        TraceLog.Write("WindowsMetricsProvider ctor: start");
        _logicalProcessors = Math.Max(1, Environment.ProcessorCount);
        _physicalCores = ReadPhysicalCoreCount();
        _motherboardName = ReadBoardName();
        _biosVersion = ReadRegistryString(@"HARDWARE\DESCRIPTION\System\BIOS", "BIOSVersion");
        _osName = ReadOsName();
        _cpuName = ReadRegistryString(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString");
        IsElevated = CheckElevated();
        TraceLog.Write("WindowsMetricsProvider ctor: warmup cpu");
        WarmupCpu();
        TraceLog.Write("WindowsMetricsProvider ctor: warmup network");
        SeedNetworkBaseline();
        TraceLog.Write("WindowsMetricsProvider ctor: warmup disk counters");
        WarmupDiskCounters();
        TraceLog.Write("WindowsMetricsProvider ctor: done");
    }

    public string CpuName => _cpuName;
    public int PhysicalCores => _physicalCores;
    public int LogicalProcessors => _logicalProcessors;
    public string MotherboardName => _motherboardName;
    public string BiosVersion => _biosVersion;
    public string OsName => _osName;

    public BasicMetrics CollectBasic()
    {
        var cpuLoad = ReadCpuLoad();
        var frequency = ReadCpuFrequency();
        var memory = ReadMemory();
        ReadDiskCounters();
        var network = ReadNetwork();

        return new BasicMetrics
        {
            CpuLoad = cpuLoad,
            CpuFrequencyMhz = frequency,
            RamLoad = memory.Load,
            RamTotalGb = memory.TotalGb,
            RamUsedGb = memory.UsedGb,
            RamAvailableGb = memory.AvailableGb,
            DiskActivePercent = _lastDiskActive,
            DiskReadMBs = _lastDiskReadMBs,
            DiskWriteMBs = _lastDiskWriteMBs,
            NetworkUpKBps = network.UpKBps,
            NetworkDownKBps = network.DownKBps,
            ActiveNetworkName = network.Name
        };
    }

    public IReadOnlyList<ProcessRow> CollectProcesses()
    {
        var now = DateTime.UtcNow;
        if ((now - _lastProcessSample).TotalMilliseconds < 1500)
            return _lastProcesses;

        var elapsed = _lastProcessSample == DateTime.MinValue
            ? 1.0
            : Math.Max(0.25, (now - _lastProcessSample).TotalSeconds);
        var rows = new List<ProcessRow>(96);
        var alive = new HashSet<int>();

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var pid = process.Id;
                alive.Add(pid);
                var name = process.ProcessName;
                var totalCpu = process.TotalProcessorTime;
                var memoryMb = process.WorkingSet64 / 1024d / 1024d;
                var cpuPercent = 0d;

                if (_processCpuHistory.TryGetValue(pid, out var previous) &&
                    _processNameHistory.TryGetValue(pid, out var previousName) &&
                    previousName == name &&
                    totalCpu >= previous.Cpu)
                {
                    cpuPercent = (totalCpu - previous.Cpu).TotalSeconds / elapsed / _logicalProcessors * 100d;
                    cpuPercent = Math.Clamp(cpuPercent, 0, 100 * _logicalProcessors);
                }

                _processCpuHistory[pid] = (totalCpu, now);
                _processNameHistory[pid] = name;
                rows.Add(new ProcessRow
                {
                    Pid = pid,
                    Name = name,
                    CpuPercent = cpuPercent,
                    MemoryMb = memoryMb
                });
            }
            catch
            {
                // Protected and short-lived processes are skipped.
            }
            finally
            {
                process.Dispose();
            }
        }

        foreach (var stalePid in _processCpuHistory.Keys.Where(pid => !alive.Contains(pid)).Take(128).ToList())
        {
            _processCpuHistory.Remove(stalePid);
            _processNameHistory.Remove(stalePid);
        }

        _lastProcesses = rows
            .OrderByDescending(row => row.CpuPercent)
            .ThenByDescending(row => row.MemoryMb)
            .Take(12)
            .Select((row, index) => new ProcessRow
            {
                Rank = index + 1,
                Pid = row.Pid,
                Name = row.Name,
                CpuPercent = row.CpuPercent,
                MemoryMb = row.MemoryMb
            })
            .ToList();
        _lastProcessSample = now;
        return _lastProcesses;
    }

    public IReadOnlyList<VolumeRow> GetVolumes()
    {
        if ((DateTime.UtcNow - _lastVolumeSample).TotalSeconds < 10 && _cachedVolumes.Count > 0)
            return _cachedVolumes;

        var rows = new List<VolumeRow>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (!drive.IsReady || drive.DriveType != DriveType.Fixed)
                        continue;
                    var total = drive.TotalSize / 1024d / 1024d / 1024d;
                    var free = drive.AvailableFreeSpace / 1024d / 1024d / 1024d;
                    rows.Add(new VolumeRow
                    {
                        Name = drive.Name.TrimEnd('\\'),
                        Label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "本地磁盘" : drive.VolumeLabel,
                        TotalGb = total,
                        FreeGb = free,
                        UsedPercent = total > 0 ? (total - free) / total * 100 : 0
                    });
                }
                catch
                {
                    // Skip removable or inaccessible volumes.
                }
            }
        }
        catch
        {
            // Keep the last snapshot.
        }

        _cachedVolumes = rows;
        _lastVolumeSample = DateTime.UtcNow;
        return _cachedVolumes;
    }

    public IReadOnlyList<PhysicalDiskRow> GetPhysicalDisks()
    {
        lock (_diskHealthGate)
        {
            if (_diskHealthTask != null)
            {
                if (!_diskHealthTask.IsCompleted)
                    return _cachedPhysicalDisks;
                if (_diskHealthTask.Status == TaskStatus.RanToCompletion)
                    _cachedPhysicalDisks = _diskHealthTask.Result;
                _diskHealthTask = null;
                _lastDiskHealthCompletedUtc = DateTime.UtcNow;
            }

            if (_lastDiskHealthCompletedUtc == DateTime.MinValue ||
                (DateTime.UtcNow - _lastDiskHealthCompletedUtc).TotalSeconds >= 60)
                _diskHealthTask = Task.Run(QueryPhysicalDisks);

            return _cachedPhysicalDisks;
        }
    }

    private static IReadOnlyList<PhysicalDiskRow> QueryPhysicalDisks()
    {
        var rows = new List<PhysicalDiskRow>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "root\\Microsoft\\Windows\\Storage",
                "SELECT FriendlyName, HealthStatus, MediaType, Size, OperationalStatus FROM MSFT_PhysicalDisk");
            using var results = searcher.Get();
            foreach (ManagementObject item in results)
            {
                try
                {
                    var healthCode = Convert.ToInt32(item["HealthStatus"] ?? 2);
                    var mediaCode = Convert.ToInt32(item["MediaType"] ?? 0);
                    var sizeBytes = Convert.ToUInt64(item["Size"] ?? 0UL);
                    var statusValue = item["OperationalStatus"];
                    var statusText = statusValue is Array array
                        ? string.Join(", ", array.Cast<object>().Select(value => Convert.ToString(value)))
                        : Convert.ToString(statusValue) ?? string.Empty;

                    var (healthText, warning) = healthCode switch
                    {
                        0 => ("健康", false),
                        1 => ("注意", true),
                        2 => ("异常", true),
                        _ => ("未知", false)
                    };
                    var mediaText = mediaCode switch
                    {
                        3 => "HDD",
                        4 => "SSD",
                        5 => "SCM",
                        _ => "磁盘"
                    };

                    rows.Add(new PhysicalDiskRow
                    {
                        Name = Convert.ToString(item["FriendlyName"]) ?? "物理磁盘",
                        MediaType = mediaText,
                        HealthText = healthText,
                        HealthDetail = string.IsNullOrWhiteSpace(statusText) || statusText == "2"
                            ? "运行状态正常"
                            : $"运行状态：{statusText}",
                        SizeGb = sizeBytes / 1024d / 1024d / 1024d,
                        IsWarning = warning
                    });
                }
                catch
                {
                    // Skip malformed WMI records.
                }
            }
        }
        catch
        {
            // Storage provider may be unavailable without elevation or on older Windows builds.
        }

        return rows;
    }

    private void WarmupCpu() => ReadCpuLoad();

    private double ReadCpuLoad()
    {
        try
        {
            if (!GetSystemTimes(out var idle, out var kernel, out var user))
                return _lastCpuLoad;
            var idleValue = idle.ToUInt64();
            var kernelValue = kernel.ToUInt64();
            var userValue = user.ToUInt64();
            if (!_hasCpuBaseline)
            {
                _lastIdle = idleValue;
                _lastKernel = kernelValue;
                _lastUser = userValue;
                _hasCpuBaseline = true;
                return 0;
            }

            var idleDelta = idleValue - _lastIdle;
            var kernelDelta = kernelValue - _lastKernel;
            var userDelta = userValue - _lastUser;
            _lastIdle = idleValue;
            _lastKernel = kernelValue;
            _lastUser = userValue;
            var total = kernelDelta + userDelta;
            if (total == 0)
                return _lastCpuLoad;
            _lastCpuLoad = Math.Clamp((1d - idleDelta / (double)total) * 100d, 0, 100);
        }
        catch
        {
            // Keep the previous reading.
        }
        return _lastCpuLoad;
    }

    private double ReadCpuFrequency()
    {
        try
        {
            var info = new ProcessorPowerInformation[_logicalProcessors];
            var size = (uint)(Marshal.SizeOf<ProcessorPowerInformation>() * info.Length);
            var status = CallNtPowerInformation(11, IntPtr.Zero, 0, info, size);
            if (status != 0)
                return 0;
            var active = info.Where(item => item.CurrentMhz > 0).Select(item => (double)item.CurrentMhz).ToArray();
            return active.Length > 0 ? active.Average() : 0;
        }
        catch
        {
            return 0;
        }
    }

    private (double Load, double TotalGb, double UsedGb, double AvailableGb) ReadMemory()
    {
        try
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (!GlobalMemoryStatusEx(ref status))
                return (0, 0, 0, 0);
            const double bytesPerGb = 1024d * 1024d * 1024d;
            var total = status.TotalPhys / bytesPerGb;
            var available = status.AvailPhys / bytesPerGb;
            return (status.MemoryLoad, total, total - available, available);
        }
        catch
        {
            return (0, 0, 0, 0);
        }
    }

    private void SeedNetworkBaseline()
    {
        try
        {
            var now = DateTime.UtcNow;
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;
                var stats = nic.GetIPStatistics();
                _networkHistory[nic.Id] = (stats.BytesSent, stats.BytesReceived, now);
            }
        }
        catch
        {
            _networkHistory.Clear();
        }
    }

    private (double UpKBps, double DownKBps, string Name) ReadNetwork()
    {
        try
        {
            var now = DateTime.UtcNow;
            double totalUp = 0;
            double totalDown = 0;
            double bestTraffic = -1;
            var bestName = _lastNetworkName;
            var hasPhysicalFallback = false;
            var alive = new HashSet<string>();

            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                try
                {
                    if (nic.OperationalStatus != OperationalStatus.Up ||
                        nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                        continue;

                    alive.Add(nic.Id);
                    var stats = nic.GetIPStatistics();
                    var isVirtual = IsVirtualAdapter(nic);
                    var up = 0d;
                    var down = 0d;
                    if (_networkHistory.TryGetValue(nic.Id, out var previous))
                    {
                        var elapsed = (now - previous.At).TotalSeconds;
                        if (elapsed > 0.15)
                        {
                            up = Math.Max(0, stats.BytesSent - previous.Sent) / 1024d / elapsed;
                            down = Math.Max(0, stats.BytesReceived - previous.Received) / 1024d / elapsed;
                            totalUp += up;
                            totalDown += down;
                        }
                    }

                    _networkHistory[nic.Id] = (stats.BytesSent, stats.BytesReceived, now);
                    var traffic = up + down;
                    if (traffic > bestTraffic || (traffic == bestTraffic && !isVirtual && hasPhysicalFallback == false && traffic == 0))
                    {
                        bestTraffic = traffic;
                        bestName = nic.Name;
                        hasPhysicalFallback = !isVirtual;
                    }
                    else if (bestTraffic <= 0 && !isVirtual && !hasPhysicalFallback)
                    {
                        bestName = nic.Name;
                        hasPhysicalFallback = true;
                    }
                }
                catch
                {
                    // Ignore virtual adapters that disappear while enumerating.
                }
            }

            foreach (var stale in _networkHistory.Keys.Where(key => !alive.Contains(key)).Take(16).ToList())
                _networkHistory.Remove(stale);

            _lastNetUpKbps = totalUp;
            _lastNetDownKbps = totalDown;
            if (!string.IsNullOrWhiteSpace(bestName))
                _lastNetworkName = bestName;
        }
        catch
        {
            // Keep the previous reading.
        }
        return (_lastNetUpKbps, _lastNetDownKbps, _lastNetworkName);
    }

    private static bool IsVirtualAdapter(NetworkInterface nic)
    {
        var text = $"{nic.Name} {nic.Description}";
        return text.Contains("virtual", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("hyper-v", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("wsl", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("vEthernet", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("loopback", StringComparison.OrdinalIgnoreCase);
    }

    private void WarmupDiskCounters()
    {
        try
        {
            _diskTimeCounter = new PerformanceCounter("PhysicalDisk", "% Disk Time", "_Total", true);
            _diskReadCounter = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", "_Total", true);
            _diskWriteCounter = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", "_Total", true);
            _ = _diskTimeCounter.NextValue();
            _ = _diskReadCounter.NextValue();
            _ = _diskWriteCounter.NextValue();
        }
        catch
        {
            _diskCountersUnavailable = true;
            DisposeDiskCounters();
        }
    }

    private void ReadDiskCounters()
    {
        if (_diskCountersUnavailable || _diskTimeCounter == null || _diskReadCounter == null || _diskWriteCounter == null)
            return;
        try
        {
            _lastDiskActive = Math.Clamp(_diskTimeCounter.NextValue(), 0, 100);
            _lastDiskReadMBs = Math.Max(0, _diskReadCounter.NextValue() / 1024d / 1024d);
            _lastDiskWriteMBs = Math.Max(0, _diskWriteCounter.NextValue() / 1024d / 1024d);
        }
        catch
        {
            _diskCountersUnavailable = true;
            DisposeDiskCounters();
        }
    }

    private void DisposeDiskCounters()
    {
        _diskTimeCounter?.Dispose();
        _diskReadCounter?.Dispose();
        _diskWriteCounter?.Dispose();
        _diskTimeCounter = null;
        _diskReadCounter = null;
        _diskWriteCounter = null;
    }

    private static bool CheckElevated()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var principal = new System.Security.Principal.WindowsPrincipal(identity);
            return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static int ReadPhysicalCoreCount()
    {
        try
        {
            uint length = 0;
            GetLogicalProcessorInformationEx(0, IntPtr.Zero, ref length);
            if (length == 0)
                return Environment.ProcessorCount;
            var buffer = Marshal.AllocHGlobal((int)length);
            try
            {
                if (!GetLogicalProcessorInformationEx(0, buffer, ref length))
                    return Environment.ProcessorCount;
                var count = 0;
                var offset = 0;
                while (offset + 8 <= length)
                {
                    var relationship = Marshal.ReadInt32(buffer, offset);
                    var size = Marshal.ReadInt32(buffer, offset + 4);
                    if (size <= 0)
                        break;
                    if (relationship == 0)
                        count++;
                    offset += size;
                }
                return count > 0 ? count : Environment.ProcessorCount;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            return Environment.ProcessorCount;
        }
    }

    private static string ReadBoardName()
    {
        var manufacturer = ReadRegistryString(@"HARDWARE\DESCRIPTION\System\BIOS", "BaseBoardManufacturer");
        var product = ReadRegistryString(@"HARDWARE\DESCRIPTION\System\BIOS", "BaseBoardProduct");
        if (string.IsNullOrWhiteSpace(product))
            product = ReadRegistryString(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName");
        if (string.IsNullOrWhiteSpace(product))
            return "未知主板";
        return string.IsNullOrWhiteSpace(manufacturer) || product.Contains(manufacturer, StringComparison.OrdinalIgnoreCase)
            ? product
            : $"{manufacturer} {product}";
    }

    private static string ReadOsName()
    {
        try
        {
            var product = ReadRegistryString(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName");
            var build = ReadRegistryString(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber");
            var display = ReadRegistryString(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion");
            if (string.IsNullOrWhiteSpace(product))
                return RuntimeInformation.OSDescription;
            var versionPart = string.IsNullOrWhiteSpace(display) ? build : display;
            return string.IsNullOrWhiteSpace(versionPart) ? product : $"{product} · {versionPart}";
        }
        catch
        {
            return RuntimeInformation.OSDescription;
        }
    }

    private static string ReadRegistryString(string subKey, string valueName)
    {
        try
        {
            return Convert.ToString(Registry.GetValue($@"HKEY_LOCAL_MACHINE\{subKey}", valueName, string.Empty))?
                .Trim() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public void Dispose() => DisposeDiskCounters();
}
