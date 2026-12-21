using System.Diagnostics;
using System.Windows.Media;
using PulseDesk.Models;

namespace PulseDesk.Services;

public sealed class SystemMonitorService : IDisposable
{
    private readonly HardwareSensorProvider _hardware = new();
    private readonly NvidiaProvider _nvidia = new();
    private readonly WindowsMetricsProvider _windows = new();
    private readonly AutoResetEvent _wake = new(false);

    private CancellationTokenSource? _cancellation;
    private Thread? _thread;
    private volatile int _intervalMs = 1000;
    private bool _disposed;

    private IReadOnlyList<ProcessRow> _cachedProcesses = Array.Empty<ProcessRow>();
    private long _tick;

    public event Action<MetricSnapshot>? SnapshotReady;
    public event Action<string>? StatusChanged;

    public bool IsElevated => _windows.IsElevated;
    public string CpuName => _windows.CpuName;
    public string MotherboardName => _windows.MotherboardName;
    public string BiosVersion => _windows.BiosVersion;
    public string OsName => _windows.OsName;
    public int PhysicalCores => _windows.PhysicalCores;
    public int LogicalProcessors => _windows.LogicalProcessors;

    public void Start(int intervalMs)
    {
        if (_thread != null)
            return;
        _intervalMs = Math.Clamp(intervalMs, 500, 10000);
        _cancellation = new CancellationTokenSource();
        _thread = new Thread(() => Run(_cancellation.Token))
        {
            IsBackground = true,
            Name = "PulseDesk.Monitor",
            Priority = ThreadPriority.BelowNormal
        };
        _thread.Start();
    }

    public void UpdateInterval(int intervalMs)
    {
        _intervalMs = Math.Clamp(intervalMs, 500, 10000);
        _wake.Set();
    }

    public void RequestRefresh() => _wake.Set();

    private void Run(CancellationToken token)
    {
        TraceLog.Write("Monitor Run: start");
        StatusChanged?.Invoke("正在连接硬件传感器…");
        TraceLog.Write("Monitor Run: LHM initialize begin");
        _hardware.Initialize();
        TraceLog.Write("Monitor Run: LHM initialize end");
        StatusChanged?.Invoke("实时监测中");

        while (!token.IsCancellationRequested)
        {
            var stopwatch = Stopwatch.StartNew();
            try
            {
                TraceLog.Write("Monitor Run: collect begin");
                var snapshot = Collect();
                TraceLog.Write("Monitor Run: collect end");
                SnapshotReady?.Invoke(snapshot);
            }
            catch
            {
                StatusChanged?.Invoke("采集暂时中断，正在重试");
            }

            var wait = Math.Max(80, _intervalMs - (int)stopwatch.ElapsedMilliseconds);
            _wake.WaitOne(wait);
        }
    }

    private MetricSnapshot Collect()
    {
        _tick++;
        var now = DateTime.Now;
        var basic = _windows.CollectBasic();
        var hardware = _hardware.Collect();
        var nvidia = _nvidia.GetMetrics();

        if (_tick == 1 || _tick % 2 == 0 || _cachedProcesses.Count == 0)
            _cachedProcesses = _windows.CollectProcesses();

        var gpuAvailable = nvidia != null || !string.IsNullOrWhiteSpace(hardware.GpuName);
        var gpuName = nvidia?.Name;
        if (string.IsNullOrWhiteSpace(gpuName))
            gpuName = hardware.GpuName;
        if (string.IsNullOrWhiteSpace(gpuName))
            gpuName = "未检测到独立显卡";

        var gpuTemp = nvidia?.Temperature ?? hardware.GpuTemperature;
        var gpuLoad = nvidia?.Load ?? hardware.GpuLoad ?? 0;
        var gpuPower = nvidia?.PowerWatts ?? hardware.GpuPower;
        var gpuPowerLimit = nvidia?.PowerLimitWatts;
        var gpuFanPercent = nvidia?.FanPercent ?? hardware.GpuFanPercent;
        var gpuFanRpm = hardware.GpuFanRpm;
        var gpuMemoryUsed = nvidia?.MemoryUsedMb ?? hardware.GpuMemoryUsedMb ?? 0;
        var gpuMemoryTotal = nvidia?.MemoryTotalMb ?? hardware.GpuMemoryTotalMb ?? 0;
        var gpuCoreClock = FirstPositive(nvidia?.CoreClockMhz, hardware.GpuCoreClockMhz);
        var gpuMemoryClock = FirstPositive(nvidia?.MemoryClockMhz, hardware.GpuMemoryClockMhz);
        var gpuVoltage = hardware.GpuVoltage;

        var cpuTemp = hardware.CpuPackageTemperature ?? hardware.CpuMaxCoreTemperature;
        var cpuFreq = basic.CpuFrequencyMhz > 100 ? basic.CpuFrequencyMhz : hardware.CpuClockMhz ?? 0;
        var cpuName = string.IsNullOrWhiteSpace(_windows.CpuName) ? hardware.CpuName : _windows.CpuName;
        if (string.IsNullOrWhiteSpace(cpuName))
            cpuName = "未知处理器";

        var sensorRows = BuildSensorRows(
            hardware,
            gpuAvailable,
            gpuLoad,
            gpuTemp,
            hardware.GpuHotspotTemperature,
            hardware.GpuMemoryTemperature,
            gpuMemoryUsed,
            gpuMemoryTotal,
            gpuPower,
            gpuPowerLimit,
            gpuFanRpm,
            gpuFanPercent,
            gpuCoreClock,
            gpuMemoryClock,
            gpuVoltage);

        var temperatureSensors = sensorRows.Where(row => row.Category == "温度").ToList();
        var fanSensors = sensorRows.Where(row => row.Category == "风扇").ToList();
        var voltageSensors = sensorRows.Where(row => row.Category == "电压").ToList();
        var powerSensors = sensorRows.Where(row => row.Category == "功耗").ToList();
        var storageSensors = sensorRows.Where(row => row.Group == "存储").ToList();
        var otherSensors = sensorRows
            .Where(row => row.Category is not ("温度" or "风扇" or "电压" or "功耗") && row.Group != "存储")
            .ToList();

        var volumes = _windows.GetVolumes();
        var physicalDisks = _windows.GetPhysicalDisks();
        var healthRows = BuildHealthRows(
            cpuTemp,
            basic.CpuLoad,
            gpuAvailable,
            gpuTemp,
            gpuAvailable ? gpuLoad : null,
            basic.RamLoad,
            basic.RamUsedGb,
            basic.RamTotalGb,
            volumes,
            physicalDisks,
            temperatureSensors,
            hardware.Notice);

        string notice;
        if (cpuTemp == null)
        {
            notice = _windows.IsElevated
                ? "未检测到 CPU 温度传感器；该硬件或驱动可能未向系统暴露此读数"
                : "标准权限下部分温度、风扇和电压不可见，启用完整传感器需要管理员权限";
        }
        else
        {
            notice = hardware.Sensors.Count == 0 && !string.IsNullOrWhiteSpace(hardware.Notice)
                ? hardware.Notice
                : string.Empty;
        }

        return new MetricSnapshot
        {
            Tick = _tick,
            Timestamp = now,
            IsElevated = _windows.IsElevated,
            CollectionNotice = notice,
            CpuName = cpuName,
            CpuCores = _windows.PhysicalCores,
            CpuThreads = _windows.LogicalProcessors,
            CpuLoad = Math.Clamp(basic.CpuLoad, 0, 100),
            CpuFrequencyMhz = Math.Max(0, cpuFreq),
            CpuTemperature = cpuTemp,
            CpuMaxCoreTemperature = hardware.CpuMaxCoreTemperature,
            CpuPower = hardware.CpuPower,
            CpuVoltage = hardware.CpuVoltage,
            CpuCoreLoads = hardware.CpuCoreLoads,
            GpuName = gpuName,
            GpuAvailable = gpuAvailable,
            GpuLoad = Math.Clamp(gpuLoad, 0, 100),
            GpuTemperature = gpuTemp,
            GpuHotspotTemperature = hardware.GpuHotspotTemperature,
            GpuMemoryTemperature = hardware.GpuMemoryTemperature,
            GpuMemoryUsedMb = Math.Max(0, gpuMemoryUsed),
            GpuMemoryTotalMb = Math.Max(0, gpuMemoryTotal),
            GpuPower = gpuPower,
            GpuPowerLimit = gpuPowerLimit,
            GpuFanPercent = gpuFanPercent,
            GpuFanRpm = gpuFanRpm,
            GpuCoreClockMhz = gpuCoreClock,
            GpuMemoryClockMhz = gpuMemoryClock,
            GpuVoltage = gpuVoltage,
            GpuDriverVersion = nvidia?.DriverVersion ?? string.Empty,
            RamLoad = Math.Clamp(basic.RamLoad, 0, 100),
            RamTotalGb = basic.RamTotalGb,
            RamUsedGb = basic.RamUsedGb,
            RamAvailableGb = basic.RamAvailableGb,
            RamFrequencyMhz = hardware.RamFrequencyMhz,
            DiskActivePercent = basic.DiskActivePercent,
            DiskReadMBs = basic.DiskReadMBs,
            DiskWriteMBs = basic.DiskWriteMBs,
            NetworkUpKBps = basic.NetworkUpKBps,
            NetworkDownKBps = basic.NetworkDownKBps,
            ActiveNetworkName = basic.ActiveNetworkName,
            Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64),
            MotherboardName = _windows.MotherboardName,
            BiosVersion = _windows.BiosVersion,
            OsName = _windows.OsName,
            Sensors = sensorRows,
            TemperatureSensors = temperatureSensors,
            FanSensors = fanSensors,
            VoltageSensors = voltageSensors,
            PowerSensors = powerSensors,
            StorageSensors = storageSensors,
            OtherSensors = otherSensors,
            Processes = _cachedProcesses,
            Volumes = volumes,
            PhysicalDisks = physicalDisks,
            HealthRows = healthRows,
            FanMetrics = BuildFanMetrics(fanSensors),
            VoltageMetrics = BuildVoltageMetrics(voltageSensors),
            ThermalMetrics = BuildThermalMetrics(temperatureSensors)
        };
    }

    private static List<SensorRow> BuildSensorRows(
        HardwareSensorSnapshot hardware,
        bool gpuAvailable,
        double gpuLoad,
        double? gpuTemp,
        double? gpuHotspot,
        double? gpuMemoryTemp,
        double gpuMemoryUsed,
        double gpuMemoryTotal,
        double? gpuPower,
        double? gpuPowerLimit,
        double? gpuFanRpm,
        double? gpuFanPercent,
        double? gpuCoreClock,
        double? gpuMemoryClock,
        double? gpuVoltage)
    {
        var rows = new List<SensorRow>(128);
        foreach (var sensor in hardware.Sensors)
        {
            if (sensor.HardwareType is "GpuNvidia" or "GpuAmd" or "GpuIntel")
                continue;
            var formatted = SensorFormatter.FormatValue(sensor);
            rows.Add(new SensorRow
            {
                Name = sensor.Name,
                Hardware = sensor.Hardware,
                Group = SensorFormatter.Group(sensor.HardwareType),
                Category = SensorFormatter.Category(sensor.SensorType),
                ValueText = formatted,
                NumericValue = sensor.Value,
                IsWarning = SensorFormatter.IsWarning(sensor.SensorType, sensor.Name, sensor.Value)
            });
        }

        if (gpuAvailable)
        {
            rows.Add(GpuRow("核心负载", "显卡", "负载", $"{gpuLoad:0.#} %", gpuLoad));
            if (gpuTemp.HasValue)
                rows.Add(GpuRow("核心温度", "显卡", "温度", $"{gpuTemp:0.#} °C", gpuTemp, gpuTemp >= 83));
            if (gpuHotspot.HasValue)
                rows.Add(GpuRow("热点温度", "显卡", "温度", $"{gpuHotspot:0.#} °C", gpuHotspot, gpuHotspot >= 95));
            if (gpuMemoryTemp.HasValue)
                rows.Add(GpuRow("显存温度", "显卡", "温度", $"{gpuMemoryTemp:0.#} °C", gpuMemoryTemp, gpuMemoryTemp >= 95));
            if (gpuMemoryTotal > 0)
                rows.Add(GpuRow("显存占用", "显卡", "负载", $"{gpuMemoryUsed:0.#} / {gpuMemoryTotal:0.#} MB",
                    gpuMemoryTotal > 0 ? gpuMemoryUsed / gpuMemoryTotal * 100 : 0));
            if (gpuPower.HasValue)
                rows.Add(GpuRow("显卡功耗", "显卡", "功耗", $"{gpuPower:0.##} W", gpuPower));
            if (gpuPowerLimit.HasValue)
                rows.Add(GpuRow("功耗上限", "显卡", "功耗", $"{gpuPowerLimit:0.##} W", gpuPowerLimit));
            if (gpuFanRpm.HasValue)
                rows.Add(GpuRow("风扇转速", "显卡风扇", "风扇", $"{gpuFanRpm:0} RPM", gpuFanRpm));
            if (gpuFanPercent.HasValue)
                rows.Add(GpuRow("风扇占空比", "显卡风扇", "风扇", $"{gpuFanPercent:0.#} %", gpuFanPercent));
            if (gpuCoreClock.HasValue)
                rows.Add(GpuRow("核心频率", "显卡", "频率", $"{gpuCoreClock:0} MHz", gpuCoreClock));
            if (gpuMemoryClock.HasValue)
                rows.Add(GpuRow("显存频率", "显卡", "频率", $"{gpuMemoryClock:0} MHz", gpuMemoryClock));
            if (gpuVoltage.HasValue)
                rows.Add(GpuRow("核心电压", "显卡", "电压", $"{gpuVoltage:0.###} V", gpuVoltage));
        }
        return rows;
    }

    private static SensorRow GpuRow(
        string name,
        string hardware,
        string category,
        string valueText,
        double? numericValue,
        bool warning = false) => new()
    {
        Name = name,
        Hardware = hardware,
        Group = "显卡",
        Category = category,
        ValueText = valueText,
        NumericValue = numericValue,
        IsWarning = warning
    };

    private static IReadOnlyList<SystemHealthRow> BuildHealthRows(
        double? cpuTemp,
        double cpuLoad,
        bool gpuAvailable,
        double? gpuTemp,
        double? gpuLoad,
        double ramLoad,
        double ramUsedGb,
        double ramTotalGb,
        IReadOnlyList<VolumeRow> volumes,
        IReadOnlyList<PhysicalDiskRow> physicalDisks,
        IReadOnlyList<SensorRow> temperatureSensors,
        string hardwareNotice)
    {
        var rows = new List<SystemHealthRow>(4);

        if (cpuTemp.HasValue)
        {
            var (status, warning) = TemperatureHealth(cpuTemp.Value, 75, 85);
            rows.Add(new SystemHealthRow
            {
                Component = "CPU",
                Status = status,
                Detail = $"{cpuTemp:0.#} °C · 负载 {cpuLoad:0}%",
                IsWarning = warning
            });
        }
        else
        {
            rows.Add(new SystemHealthRow
            {
                Component = "CPU",
                Status = "温度待启用",
                Detail = $"负载 {cpuLoad:0}% · 完整温度需管理员权限",
                IsWarning = false
            });
        }

        if (gpuAvailable)
        {
            var (status, warning) = gpuTemp.HasValue
                ? TemperatureHealth(gpuTemp.Value, 75, 83)
                : ("已就绪", false);
            rows.Add(new SystemHealthRow
            {
                Component = "显卡",
                Status = status,
                Detail = gpuTemp.HasValue
                    ? $"{gpuTemp:0.#} °C · 负载 {gpuLoad ?? 0:0}%"
                    : $"负载 {gpuLoad ?? 0:0}%",
                IsWarning = warning
            });
        }
        else
        {
            rows.Add(new SystemHealthRow
            {
                Component = "显卡",
                Status = "未检测到",
                Detail = "仅使用 CPU 与其他传感器",
                IsWarning = false
            });
        }

        var (ramStatus, ramWarning) = ramLoad >= 90
            ? ("内存紧张", true)
            : ramLoad >= 75
                ? ("占用偏高", false)
                : ("内存充足", false);
        rows.Add(new SystemHealthRow
        {
            Component = "内存",
            Status = ramStatus,
            Detail = $"{ramUsedGb:0.0} / {ramTotalGb:0.0} GB · {ramLoad:0}%",
            IsWarning = ramWarning
        });

        var diskWarning = physicalDisks.Any(disk => disk.IsWarning);
        var maxStorageTemp = temperatureSensors
            .Where(sensor => sensor.Group == "存储" && sensor.NumericValue.HasValue)
            .Select(sensor => sensor.NumericValue ?? 0)
            .DefaultIfEmpty(0)
            .Max();
        var maxVolumeUse = volumes.Count > 0 ? volumes.Max(volume => volume.UsedPercent) : 0;
        var storageStatus = diskWarning ? "需要关注"
            : maxVolumeUse >= 92 ? "空间紧张"
            : maxStorageTemp >= 65 ? "温度偏高"
            : "存储正常";
        var storageDetailParts = new List<string>();
        if (maxVolumeUse > 0)
            storageDetailParts.Add($"最高卷占用 {maxVolumeUse:0}%");
        if (maxStorageTemp > 0)
            storageDetailParts.Add($"磁盘 {maxStorageTemp:0}°C");
        else if (physicalDisks.Count > 0)
            storageDetailParts.Add($"{physicalDisks.Count} 块物理磁盘健康");
        rows.Add(new SystemHealthRow
        {
            Component = "存储",
            Status = storageStatus,
            Detail = storageDetailParts.Count > 0 ? string.Join(" · ", storageDetailParts) : "容量与温度正常",
            IsWarning = diskWarning || maxVolumeUse >= 92 || maxStorageTemp >= 65
        });

        return rows;
    }

    private static (string Status, bool Warning) TemperatureHealth(double temperature, double warm, double hot)
    {
        if (temperature >= hot)
            return ("温度偏高", true);
        if (temperature >= warm)
            return ("温度偏热", false);
        return ("状态良好", false);
    }

    private static IReadOnlyList<QuickMetric> BuildFanMetrics(IReadOnlyList<SensorRow> fanSensors)
    {
        var accent = new SolidColorBrush(Color.FromRgb(0x34, 0xD7, 0xFF));
        accent.Freeze();
        return fanSensors
            .Where(sensor => sensor.NumericValue.HasValue)
            .OrderByDescending(sensor => sensor.ValueText.EndsWith("RPM", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(sensor => sensor.NumericValue)
            .Take(5)
            .Select(sensor =>
            {
                var isPercent = sensor.ValueText.EndsWith("%", StringComparison.OrdinalIgnoreCase);
                var fraction = isPercent
                    ? Math.Clamp(sensor.NumericValue ?? 0, 0, 100)
                    : Math.Clamp((sensor.NumericValue ?? 0) / 2500d * 100d, 0, 100);
                return new QuickMetric
                {
                    Name = sensor.Name,
                    Detail = sensor.Hardware,
                    ValueText = sensor.ValueText,
                    Fraction = fraction,
                    Accent = sensor.IsWarning
                        ? new SolidColorBrush(Color.FromRgb(0xFF, 0x5E, 0x6C))
                        : accent
                };
            })
            .ToList();
    }

    private static IReadOnlyList<QuickMetric> BuildVoltageMetrics(IReadOnlyList<SensorRow> voltageSensors)
    {
        return voltageSensors
            .Where(sensor => sensor.NumericValue.HasValue && sensor.NumericValue.Value > 0 && sensor.NumericValue.Value < 30)
            .OrderBy(sensor => sensor.Hardware == "主板" ? 0 : 1)
            .Take(5)
            .Select(sensor =>
            {
                var value = sensor.NumericValue ?? 0;
                var fraction = EstimateRailFraction(sensor.Name, value);
                var color = sensor.IsWarning
                    ? Color.FromRgb(0xFF, 0x5E, 0x6C)
                    : Color.FromRgb(0x8B, 0x6C, 0xFF);
                return new QuickMetric
                {
                    Name = sensor.Name,
                    Detail = sensor.Hardware,
                    ValueText = sensor.ValueText,
                    Fraction = fraction,
                    Accent = FrozenBrush(color)
                };
            })
            .ToList();
    }

    private static IReadOnlyList<QuickMetric> BuildThermalMetrics(IReadOnlyList<SensorRow> temperatureSensors)
    {
        return temperatureSensors
            .Where(sensor => sensor.NumericValue.HasValue && sensor.NumericValue.Value > 0 && sensor.NumericValue.Value < 130)
            .OrderByDescending(sensor => sensor.NumericValue)
            .Take(5)
            .Select(sensor =>
            {
                var value = sensor.NumericValue ?? 0;
                var color = value >= 85
                    ? Color.FromRgb(0xFF, 0x5E, 0x6C)
                    : value >= 75
                        ? Color.FromRgb(0xFF, 0xB5, 0x47)
                        : Color.FromRgb(0x36, 0xE0, 0xA1);
                return new QuickMetric
                {
                    Name = sensor.Name,
                    Detail = sensor.Hardware,
                    ValueText = sensor.ValueText,
                    Fraction = Math.Clamp(value / 100d * 100d, 0, 100),
                    Accent = FrozenBrush(color)
                };
            })
            .ToList();
    }

    private static double EstimateRailFraction(string name, double value)
    {
        if (name.Contains("12V", StringComparison.OrdinalIgnoreCase))
            return Math.Clamp(value / 13.2 * 100, 0, 100);
        if (name.Contains("5V", StringComparison.OrdinalIgnoreCase))
            return Math.Clamp(value / 5.5 * 100, 0, 100);
        if (name.Contains("3.3V", StringComparison.OrdinalIgnoreCase))
            return Math.Clamp(value / 3.6 * 100, 0, 100);
        return Math.Clamp(value / 1.6 * 100, 0, 100);
    }

    private static SolidColorBrush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static double? FirstPositive(double? primary, double? fallback) =>
        primary.HasValue && primary.Value > 0 ? primary : fallback.HasValue && fallback.Value > 0 ? fallback : null;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _cancellation?.Cancel();
        _wake.Set();
        _thread?.Join(1500);
        _hardware.Dispose();
        _nvidia.Dispose();
        _windows.Dispose();
        _wake.Dispose();
        _cancellation?.Dispose();
    }
}
