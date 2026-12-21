using System.Globalization;
using PulseDesk.Models;

namespace PulseDesk.Services;

public static class SensorFormatter
{
    public static string Category(string sensorType) => sensorType switch
    {
        "Temperature" => "温度",
        "Fan" => "风扇",
        "Control" => "风扇",
        "Voltage" => "电压",
        "Current" => "电流",
        "Power" => "功耗",
        "Clock" or "Frequency" => "频率",
        "Load" => "负载",
        "Level" => "健康",
        "Throughput" => "吞吐",
        "Energy" => "能耗",
        _ => "其他"
    };

    public static string Group(string hardwareType) => hardwareType switch
    {
        "Cpu" => "CPU",
        "GpuNvidia" or "GpuAmd" or "GpuIntel" => "显卡",
        "Memory" => "内存",
        "Motherboard" or "SuperIO" or "Cooler" or "EmbeddedController" => "主板",
        "Storage" => "存储",
        "Network" => "网络",
        "Psu" or "PowerMonitor" => "电源",
        _ => "其他"
    };

    public static string FormatValue(RawSensor sensor)
    {
        var value = sensor.Value;
        return sensor.SensorType switch
        {
            "Temperature" => $"{value:0.#} °C",
            "Fan" => $"{value:0} RPM",
            "Control" => $"{value:0} %",
            "Load" or "Level" => $"{value:0.#} %",
            "Voltage" => Math.Abs(value) < 10 ? $"{value:0.###} V" : $"{value:0.##} V",
            "Current" => $"{value:0.###} A",
            "Power" => $"{value:0.##} W",
            "Clock" or "Frequency" => $"{value:0} MHz",
            "Throughput" => FormatRate(value),
            "Data" or "SmallData" => FormatData(sensor),
            _ => value.ToString("0.##", CultureInfo.CurrentCulture)
        };
    }

    public static string FormatRate(double bytesPerSecond)
    {
        var value = Math.Abs(bytesPerSecond);
        if (value >= 1024 * 1024)
            return $"{bytesPerSecond / 1024 / 1024:0.##} MB/s";
        if (value >= 1024)
            return $"{bytesPerSecond / 1024:0.#} KB/s";
        return $"{bytesPerSecond:0} B/s";
    }

    public static string FormatRateShort(double kilobytesPerSecond)
    {
        var value = Math.Abs(kilobytesPerSecond);
        if (value >= 1024)
            return $"{kilobytesPerSecond / 1024:0.##} MB/s";
        return $"{kilobytesPerSecond:0.#} KB/s";
    }

    public static bool IsWarning(string sensorType, string name, double value) => sensorType switch
    {
        "Temperature" => value >= 85,
        "Voltage" => IsVoltageWarning(name, value),
        "Fan" => value <= 0,
        _ => false
    };

    private static bool IsVoltageWarning(string name, double value)
    {
        if (name.Contains("12V", StringComparison.OrdinalIgnoreCase))
            return value < 10.8 || value > 13.2;
        if (name.Contains("5V", StringComparison.OrdinalIgnoreCase))
            return value < 4.5 || value > 5.5;
        if (name.Contains("3.3V", StringComparison.OrdinalIgnoreCase))
            return value < 3.0 || value > 3.6;
        if (name.Contains("Vcore", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("CPU Core", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("GPU Core", StringComparison.OrdinalIgnoreCase))
            return value < 0.45 || value > 1.65;
        return value <= 0.05 || value > 16.5;
    }

    private static string FormatData(RawSensor sensor)
    {
        var lowerName = sensor.Name.ToLowerInvariant();
        var value = sensor.Value;
        if (sensor.SensorType == "SmallData")
            return $"{value:0.##} MB";
        if (lowerName.Contains("memory"))
            return $"{value:0.##} GB";
        if (lowerName.Contains("uploaded") || lowerName.Contains("downloaded"))
            return FormatRate(value);
        return value.ToString("0.##", CultureInfo.CurrentCulture);
    }
}
