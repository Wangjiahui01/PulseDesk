using System.Windows.Media;

namespace PulseDesk.Models;

public sealed class SensorRow
{
    public string Name { get; init; } = string.Empty;
    public string Hardware { get; init; } = string.Empty;
    public string Group { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string ValueText { get; init; } = "--";
    public double? NumericValue { get; init; }
    public bool IsWarning { get; init; }
}

public sealed class ProcessRow
{
    public int Rank { get; init; }
    public int Pid { get; init; }
    public string Name { get; init; } = string.Empty;
    public double CpuPercent { get; init; }
    public double MemoryMb { get; init; }
    public string CpuText => $"{CpuPercent:0.0}%";
    public string MemoryText => MemoryMb >= 1024 ? $"{MemoryMb / 1024:0.00} GB" : $"{MemoryMb:0} MB";
    public double CpuBarWidth => Math.Clamp(CpuPercent, 0, 100) * 2.2;
}

public sealed class VolumeRow
{
    public string Name { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public double TotalGb { get; init; }
    public double FreeGb { get; init; }
    public double UsedPercent { get; init; }
    public string UsageText => $"{TotalGb - FreeGb:0.0} / {TotalGb:0.0} GB";
    public double BarWidth => Math.Clamp(UsedPercent, 0, 100) * 1.55;
}

public sealed class PhysicalDiskRow
{
    public string Name { get; init; } = string.Empty;
    public string MediaType { get; init; } = string.Empty;
    public string HealthText { get; init; } = "正常";
    public string HealthDetail { get; init; } = string.Empty;
    public double SizeGb { get; init; }
    public bool IsWarning { get; init; }
}

public sealed class AlertEvent
{
    public long Id { get; init; }
    public DateTime Time { get; init; }
    public string Severity { get; init; } = "警告";
    public string Title { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public string TimeText => Time.ToString("MM-dd HH:mm:ss");
}

public sealed class QuickMetric
{
    public string Name { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public string ValueText { get; init; } = "--";
    public double Fraction { get; init; }
    public Brush Accent { get; init; } = Brushes.Transparent;
}

public sealed class CpuCoreMetric
{
    public int CoreNumber { get; init; }
    public string Label => $"核心 {CoreNumber}";
    public double Load { get; init; }
    public string LoadText => $"{Load:0.#}%";
    public string ThreadsText { get; init; } = string.Empty;
    public Brush Accent { get; init; } = Brushes.Transparent;
    public Brush SoftBackground { get; init; } = Brushes.Transparent;
}

public sealed class SystemHealthRow
{
    public string Component { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public bool IsWarning { get; init; }
}

public sealed class MetricSnapshot
{
    public long Tick { get; init; }
    public DateTime Timestamp { get; init; } = DateTime.Now;
    public bool IsElevated { get; init; }
    public string CollectionNotice { get; init; } = string.Empty;

    public string CpuName { get; init; } = "未知处理器";
    public int CpuCores { get; init; }
    public int CpuThreads { get; init; }
    public double CpuLoad { get; init; }
    public double CpuFrequencyMhz { get; init; }
    public double? CpuTemperature { get; init; }
    public double? CpuMaxCoreTemperature { get; init; }
    public double? CpuPower { get; init; }
    public double? CpuVoltage { get; init; }
    public IReadOnlyList<CpuCoreMetric> CpuCoreLoads { get; init; } = Array.Empty<CpuCoreMetric>();

    public string GpuName { get; init; } = "未检测到显卡";
    public bool GpuAvailable { get; init; }
    public double GpuLoad { get; init; }
    public double? GpuTemperature { get; init; }
    public double? GpuHotspotTemperature { get; init; }
    public double? GpuMemoryTemperature { get; init; }
    public double GpuMemoryUsedMb { get; init; }
    public double GpuMemoryTotalMb { get; init; }
    public double? GpuPower { get; init; }
    public double? GpuPowerLimit { get; init; }
    public double? GpuFanPercent { get; init; }
    public double? GpuFanRpm { get; init; }
    public double? GpuCoreClockMhz { get; init; }
    public double? GpuMemoryClockMhz { get; init; }
    public double? GpuVoltage { get; init; }
    public string GpuDriverVersion { get; init; } = string.Empty;
    public double GpuMemoryPercent => GpuMemoryTotalMb > 0 ? GpuMemoryUsedMb / GpuMemoryTotalMb * 100 : 0;

    public double RamLoad { get; init; }
    public double RamTotalGb { get; init; }
    public double RamUsedGb { get; init; }
    public double RamAvailableGb { get; init; }
    public double RamFrequencyMhz { get; init; }

    public double DiskActivePercent { get; init; }
    public double DiskReadMBs { get; init; }
    public double DiskWriteMBs { get; init; }
    public double NetworkUpKBps { get; init; }
    public double NetworkDownKBps { get; init; }
    public string ActiveNetworkName { get; init; } = string.Empty;
    public TimeSpan Uptime { get; init; }

    public string MotherboardName { get; init; } = "未知主板";
    public string BiosVersion { get; init; } = string.Empty;
    public string OsName { get; init; } = string.Empty;

    public IReadOnlyList<SensorRow> Sensors { get; init; } = Array.Empty<SensorRow>();
    public IReadOnlyList<SensorRow> TemperatureSensors { get; init; } = Array.Empty<SensorRow>();
    public IReadOnlyList<SensorRow> FanSensors { get; init; } = Array.Empty<SensorRow>();
    public IReadOnlyList<SensorRow> VoltageSensors { get; init; } = Array.Empty<SensorRow>();
    public IReadOnlyList<SensorRow> PowerSensors { get; init; } = Array.Empty<SensorRow>();
    public IReadOnlyList<SensorRow> StorageSensors { get; init; } = Array.Empty<SensorRow>();
    public IReadOnlyList<SensorRow> OtherSensors { get; init; } = Array.Empty<SensorRow>();
    public IReadOnlyList<ProcessRow> Processes { get; init; } = Array.Empty<ProcessRow>();
    public IReadOnlyList<VolumeRow> Volumes { get; init; } = Array.Empty<VolumeRow>();
    public IReadOnlyList<PhysicalDiskRow> PhysicalDisks { get; init; } = Array.Empty<PhysicalDiskRow>();
    public IReadOnlyList<SystemHealthRow> HealthRows { get; init; } = Array.Empty<SystemHealthRow>();
    public IReadOnlyList<QuickMetric> FanMetrics { get; init; } = Array.Empty<QuickMetric>();
    public IReadOnlyList<QuickMetric> VoltageMetrics { get; init; } = Array.Empty<QuickMetric>();
    public IReadOnlyList<QuickMetric> ThermalMetrics { get; init; } = Array.Empty<QuickMetric>();
}

public sealed class ChartSeries
{
    public string Name { get; init; } = string.Empty;
    public Color Color { get; init; }
    public IReadOnlyList<double?> Values { get; init; } = Array.Empty<double?>();
    public bool Fill { get; init; }
}

public sealed class RawSensor
{
    public string Name { get; init; } = string.Empty;
    public string Hardware { get; init; } = string.Empty;
    public string HardwareType { get; init; } = string.Empty;
    public string SensorType { get; init; } = string.Empty;
    public double Value { get; init; }
    public string Identifier { get; init; } = string.Empty;
}

public sealed class HardwareSensorSnapshot
{
    public List<RawSensor> Sensors { get; init; } = new();
    public string CpuName { get; init; } = string.Empty;
    public double? CpuPackageTemperature { get; init; }
    public double? CpuMaxCoreTemperature { get; init; }
    public double? CpuPower { get; init; }
    public double? CpuVoltage { get; init; }
    public double? CpuClockMhz { get; init; }
    public IReadOnlyList<CpuCoreMetric> CpuCoreLoads { get; init; } = Array.Empty<CpuCoreMetric>();
    public string GpuName { get; init; } = string.Empty;
    public double? GpuTemperature { get; init; }
    public double? GpuHotspotTemperature { get; init; }
    public double? GpuMemoryTemperature { get; init; }
    public double? GpuLoad { get; init; }
    public double? GpuPower { get; init; }
    public double? GpuVoltage { get; init; }
    public double? GpuFanRpm { get; init; }
    public double? GpuFanPercent { get; init; }
    public double? GpuMemoryUsedMb { get; init; }
    public double? GpuMemoryTotalMb { get; init; }
    public double? GpuCoreClockMhz { get; init; }
    public double? GpuMemoryClockMhz { get; init; }
    public double RamFrequencyMhz { get; init; }
    public string Notice { get; init; } = string.Empty;
    public bool IsAvailable { get; init; }
}

public sealed class NvidiaMetrics
{
    public string Name { get; init; } = "NVIDIA GPU";
    public string DriverVersion { get; init; } = string.Empty;
    public double? Load { get; init; }
    public double? Temperature { get; init; }
    public double? MemoryUsedMb { get; init; }
    public double? MemoryTotalMb { get; init; }
    public double? PowerWatts { get; init; }
    public double? PowerLimitWatts { get; init; }
    public double? FanPercent { get; init; }
    public double? CoreClockMhz { get; init; }
    public double? MemoryClockMhz { get; init; }
}

public sealed class BasicMetrics
{
    public double CpuLoad { get; init; }
    public double CpuFrequencyMhz { get; init; }
    public double RamLoad { get; init; }
    public double RamTotalGb { get; init; }
    public double RamUsedGb { get; init; }
    public double RamAvailableGb { get; init; }
    public double DiskActivePercent { get; init; }
    public double DiskReadMBs { get; init; }
    public double DiskWriteMBs { get; init; }
    public double NetworkUpKBps { get; init; }
    public double NetworkDownKBps { get; init; }
    public string ActiveNetworkName { get; init; } = string.Empty;
}
