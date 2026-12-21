using LibreHardwareMonitor.Hardware;
using PulseDesk.Models;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace PulseDesk.Services;

public sealed class HardwareSensorProvider : IDisposable
{
    private static readonly Regex CpuCoreLoadRegex = new(
        @"^CPU Core #(?<core>\d+)(?: Thread #(?<thread>\d+))?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private Computer? _computer;
    private List<IHardware> _hardware = new();
    private bool _initialized;
    private string _notice = string.Empty;

    public void Initialize()
    {
        if (_initialized)
            return;
        _initialized = true;

        try
        {
            _computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                IsMemoryEnabled = true,
                IsMotherboardEnabled = true,
                IsStorageEnabled = true,
                IsNetworkEnabled = false,
                IsControllerEnabled = true,
                IsPowerMonitorEnabled = true,
                IsPsuEnabled = true,
                IsBatteryEnabled = true
            };
            _computer.Open();
            _hardware = _computer.Hardware.ToList();
            if (_hardware.Count == 0)
                _notice = "未发现可用的硬件传感器";
        }
        catch (Exception ex)
        {
            _notice = $"传感器初始化不完整：{ShortMessage(ex)}";
            _hardware = new List<IHardware>();
        }
    }

    public HardwareSensorSnapshot Collect()
    {
        var all = new List<RawSensor>(160);
        foreach (var hardware in _hardware)
        {
            try
            {
                CollectHardware(hardware, all);
            }
            catch
            {
                // A single faulty controller must not stop the remaining hardware.
            }
        }

        var cpu = all.Where(sensor => sensor.HardwareType == "Cpu").ToList();
        var cpuTemps = cpu.Where(sensor =>
            sensor.SensorType == "Temperature" && sensor.Value > 0 && sensor.Value < 150).ToList();
        var packageTemp = cpuTemps.FirstOrDefault(sensor => ContainsAny(sensor.Name, "Package", "Tctl", "Tdie"))?.Value
                          ?? cpuTemps.FirstOrDefault()?.Value;
        var maxCoreTemp = cpuTemps.Count > 0 ? cpuTemps.Max(sensor => sensor.Value) : (double?)null;

        var cpuPowerSensors = cpu.Where(sensor => sensor.SensorType == "Power" && sensor.Value > 0).ToList();
        var cpuPower = cpuPowerSensors.FirstOrDefault(sensor => sensor.Name.Contains("Package", StringComparison.OrdinalIgnoreCase))?.Value
                       ?? cpuPowerSensors.FirstOrDefault()?.Value;

        var cpuVoltageSensors = cpu.Where(sensor => sensor.SensorType == "Voltage" && sensor.Value > 0).ToList();
        var cpuVoltage = cpuVoltageSensors.FirstOrDefault(sensor => ContainsAny(sensor.Name, "Vcore", "Core", "VID"))?.Value
                         ?? cpuVoltageSensors.FirstOrDefault()?.Value;

        var cpuClockSensors = cpu.Where(sensor =>
            (sensor.SensorType == "Clock" || sensor.SensorType == "Frequency") && sensor.Value > 50).ToList();
        var cpuClock = cpuClockSensors.Count > 0 ? cpuClockSensors.Average(sensor => sensor.Value) : (double?)null;
        var cpuCoreLoads = BuildCpuCoreLoads(cpu);

        var gpuHardware = all
            .Where(sensor => sensor.HardwareType is "GpuNvidia" or "GpuAmd" or "GpuIntel")
            .GroupBy(sensor => sensor.Hardware)
            .Select(group => group.ToList())
            .OrderByDescending(list => list.Any(sensor => list[0].HardwareType == "GpuNvidia"))
            .FirstOrDefault() ?? new List<RawSensor>();

        var gpuName = gpuHardware.Count > 0 ? gpuHardware[0].Hardware : string.Empty;
        var gpuTemps = gpuHardware.Where(sensor =>
            sensor.SensorType == "Temperature" && sensor.Value > 0 && sensor.Value < 150).ToList();
        var gpuTemp = gpuTemps.FirstOrDefault(sensor =>
            sensor.Name.Contains("GPU Core", StringComparison.OrdinalIgnoreCase) ||
            sensor.Name.Equals("GPU Temperature", StringComparison.OrdinalIgnoreCase))?.Value;
        var gpuHotspot = gpuTemps.FirstOrDefault(sensor => ContainsAny(sensor.Name, "Hot Spot", "Hotspot"))?.Value;
        var gpuMemoryTemp = gpuTemps.FirstOrDefault(sensor => sensor.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase))?.Value;
        var gpuLoad = gpuHardware.FirstOrDefault(sensor =>
            sensor.SensorType == "Load" && sensor.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase))?.Value;

        var gpuPowerSensors = gpuHardware.Where(sensor => sensor.SensorType == "Power" && sensor.Value > 0).ToList();
        var gpuPower = gpuPowerSensors.FirstOrDefault(sensor => sensor.Name.Contains("Package", StringComparison.OrdinalIgnoreCase))?.Value
                       ?? gpuPowerSensors.FirstOrDefault()?.Value;

        var gpuVoltage = gpuHardware.FirstOrDefault(sensor =>
            sensor.SensorType == "Voltage" && sensor.Value > 0)?.Value;
        var gpuFanRpm = gpuHardware.FirstOrDefault(sensor =>
            sensor.SensorType == "Fan" && sensor.Value > 0)?.Value;
        var gpuFanControl = gpuHardware.FirstOrDefault(sensor =>
            sensor.SensorType == "Control" && sensor.Value > 0)?.Value;

        var gpuMemoryUsed = gpuHardware.FirstOrDefault(sensor =>
            sensor.SensorType == "SmallData" &&
            sensor.Name.Contains("GPU Memory Used", StringComparison.OrdinalIgnoreCase))?.Value;
        gpuMemoryUsed ??= gpuHardware.FirstOrDefault(sensor =>
            sensor.SensorType == "SmallData" &&
            sensor.Name.Contains("D3D Dedicated Memory Used", StringComparison.OrdinalIgnoreCase))?.Value;
        var gpuMemoryTotal = gpuHardware.FirstOrDefault(sensor =>
            sensor.SensorType == "SmallData" &&
            sensor.Name.Contains("GPU Memory Total", StringComparison.OrdinalIgnoreCase))?.Value;

        var gpuCoreClock = gpuHardware.FirstOrDefault(sensor =>
            sensor.SensorType == "Clock" && sensor.Value > 50 &&
            sensor.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase))?.Value;
        var gpuMemoryClock = gpuHardware.FirstOrDefault(sensor =>
            sensor.SensorType == "Clock" && sensor.Value > 50 &&
            sensor.Name.Equals("GPU Memory", StringComparison.OrdinalIgnoreCase))?.Value;

        var memoryHardware = all.Where(sensor => sensor.HardwareType == "Memory").ToList();
        var ramFrequency = memoryHardware.FirstOrDefault(sensor =>
            sensor.Name.Contains("Speed", StringComparison.OrdinalIgnoreCase) && sensor.Value > 100)?.Value ?? 0;

        var notice = _notice;
        if (string.IsNullOrWhiteSpace(notice) && cpuTemps.Count == 0)
            notice = "未检测到 CPU 温度，完整传感器通常需要管理员权限";

        return new HardwareSensorSnapshot
        {
            Sensors = all,
            CpuName = cpu.Count > 0 ? cpu[0].Hardware : string.Empty,
            CpuPackageTemperature = packageTemp,
            CpuMaxCoreTemperature = maxCoreTemp,
            CpuPower = cpuPower,
            CpuVoltage = cpuVoltage,
            CpuClockMhz = cpuClock,
            CpuCoreLoads = cpuCoreLoads,
            GpuName = gpuName,
            GpuTemperature = gpuTemp,
            GpuHotspotTemperature = gpuHotspot,
            GpuMemoryTemperature = gpuMemoryTemp,
            GpuLoad = gpuLoad,
            GpuPower = gpuPower,
            GpuVoltage = gpuVoltage,
            GpuFanRpm = gpuFanRpm,
            GpuFanPercent = gpuFanControl,
            GpuMemoryUsedMb = gpuMemoryUsed,
            GpuMemoryTotalMb = gpuMemoryTotal,
            GpuCoreClockMhz = gpuCoreClock,
            GpuMemoryClockMhz = gpuMemoryClock,
            RamFrequencyMhz = ramFrequency,
            Notice = notice,
            IsAvailable = _hardware.Count > 0
        };
    }

    private static void CollectHardware(IHardware hardware, List<RawSensor> target)
    {
        hardware.Update();
        foreach (var sensor in hardware.Sensors)
        {
            if (sensor.Value is not float value || float.IsNaN(value) || float.IsInfinity(value))
                continue;
            target.Add(new RawSensor
            {
                Name = sensor.Name,
                Hardware = hardware.Name,
                HardwareType = hardware.HardwareType.ToString(),
                SensorType = sensor.SensorType.ToString(),
                Value = value,
                Identifier = sensor.Identifier.ToString()
            });
        }

        foreach (var subHardware in hardware.SubHardware)
            CollectHardware(subHardware, target);
    }

    private static bool ContainsAny(string text, params string[] values) =>
        values.Any(value => text.Contains(value, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<CpuCoreMetric> BuildCpuCoreLoads(IReadOnlyList<RawSensor> cpuSensors)
    {
        var groups = new Dictionary<int, List<(int Thread, double Value)>>();
        foreach (var sensor in cpuSensors)
        {
            if (sensor.SensorType != "Load")
                continue;
            var match = CpuCoreLoadRegex.Match(sensor.Name.Trim());
            if (!match.Success)
                continue;
            var core = int.Parse(match.Groups["core"].Value, System.Globalization.CultureInfo.InvariantCulture);
            var thread = match.Groups["thread"].Success
                ? int.Parse(match.Groups["thread"].Value, System.Globalization.CultureInfo.InvariantCulture)
                : 0;
            if (!groups.TryGetValue(core, out var list))
            {
                list = new List<(int Thread, double Value)>();
                groups[core] = list;
            }
            list.Add((thread, Math.Clamp(sensor.Value, 0, 100)));
        }

        var rows = new List<CpuCoreMetric>(groups.Count);
        foreach (var group in groups.OrderBy(pair => pair.Key))
        {
            var orderedThreads = group.Value.OrderBy(item => item.Thread).ToList();
            var load = orderedThreads.Average(item => item.Value);
            var hasNamedThreads = orderedThreads.Any(item => item.Thread > 0);
            var (accent, background) = load >= 80
                ? (FrozenBrush(0xFF, 0x5E, 0x6C), FrozenBrush(0x40, 0x21, 0x2A))
                : load >= 50
                    ? (FrozenBrush(0xFF, 0xB5, 0x47), FrozenBrush(0x3C, 0x2D, 0x17))
                    : (FrozenBrush(0x34, 0xD7, 0xFF), FrozenBrush(0x10, 0x2B, 0x40));
            rows.Add(new CpuCoreMetric
            {
                CoreNumber = group.Key,
                Load = load,
                ThreadsText = hasNamedThreads
                    ? "线程 " + string.Join(" / ", orderedThreads.Select(item => $"{item.Value:0}%"))
                    : "核心综合负载",
                Accent = accent,
                SoftBackground = background
            });
        }
        return rows;
    }

    private static SolidColorBrush FrozenBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    private static string ShortMessage(Exception exception)
    {
        var message = exception.Message.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return message.Length > 90 ? message[..90] : message;
    }

    public void Dispose()
    {
        try
        {
            _computer?.Close();
        }
        catch
        {
            // Ignore shutdown errors from third-party sensor drivers.
        }
        _computer = null;
        _hardware.Clear();
    }
}
