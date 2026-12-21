using System.Text.Json;
using System.Text.Json.Serialization;

namespace PulseDesk.Services;

public sealed class AppSettings
{
    public int SampleIntervalMs { get; set; } = 1000;
    public bool AlertsEnabled { get; set; } = true;
    public double CpuTempThreshold { get; set; } = 90;
    public double GpuTempThreshold { get; set; } = 83;
    public double CpuLoadThreshold { get; set; } = 95;
    public double GpuLoadThreshold { get; set; } = 98;
    public double RamLoadThreshold { get; set; } = 90;
    public int AlertDelaySeconds { get; set; } = 5;
    public bool CpuTempAlertEnabled { get; set; } = true;
    public bool GpuTempAlertEnabled { get; set; } = true;
    public bool CpuLoadAlertEnabled { get; set; } = true;
    public bool GpuLoadAlertEnabled { get; set; } = true;
    public bool RamLoadAlertEnabled { get; set; } = true;
    public int? CpuTempAlertDelaySeconds { get; set; }
    public int? GpuTempAlertDelaySeconds { get; set; }
    public int? CpuLoadAlertDelaySeconds { get; set; }
    public int? GpuLoadAlertDelaySeconds { get; set; }
    public int? RamLoadAlertDelaySeconds { get; set; }
    public int AlertCooldownMinutes { get; set; } = 10;
    public bool AlertSoundEnabled { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; }
    public bool AlwaysOnTop { get; set; }
    public int HistoryIntervalSeconds { get; set; } = 5;

    [JsonIgnore]
    public static string DataDirectory
    {
        get
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(root))
                root = AppContext.BaseDirectory;
            return Path.Combine(root, "PulseDesk");
        }
    }

    [JsonIgnore]
    public static string SettingsPath => Path.Combine(DataDirectory, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static AppSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsPath))
                return new AppSettings();
            var json = File.ReadAllText(SettingsPath);
            return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void Normalize()
    {
        SampleIntervalMs = SampleIntervalMs switch
        {
            <= 1000 => 1000,
            <= 2000 => 2000,
            _ => 5000
        };
        CpuTempThreshold = Math.Clamp(CpuTempThreshold, 60, 110);
        GpuTempThreshold = Math.Clamp(GpuTempThreshold, 60, 105);
        CpuLoadThreshold = Math.Clamp(CpuLoadThreshold, 30, 100);
        GpuLoadThreshold = Math.Clamp(GpuLoadThreshold, 30, 100);
        RamLoadThreshold = Math.Clamp(RamLoadThreshold, 50, 100);
        AlertDelaySeconds = Math.Clamp(AlertDelaySeconds, 1, 60);
        CpuTempAlertDelaySeconds = Math.Clamp(CpuTempAlertDelaySeconds ?? AlertDelaySeconds, 1, 120);
        GpuTempAlertDelaySeconds = Math.Clamp(GpuTempAlertDelaySeconds ?? AlertDelaySeconds, 1, 120);
        CpuLoadAlertDelaySeconds = Math.Clamp(CpuLoadAlertDelaySeconds ?? AlertDelaySeconds, 1, 120);
        GpuLoadAlertDelaySeconds = Math.Clamp(GpuLoadAlertDelaySeconds ?? AlertDelaySeconds, 1, 120);
        RamLoadAlertDelaySeconds = Math.Clamp(RamLoadAlertDelaySeconds ?? AlertDelaySeconds, 1, 120);
        AlertCooldownMinutes = Math.Clamp(AlertCooldownMinutes, 0, 720);
        HistoryIntervalSeconds = Math.Clamp(HistoryIntervalSeconds, 2, 60);
    }

    public void Save()
    {
        Normalize();
        Directory.CreateDirectory(DataDirectory);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, JsonOptions));
    }
}
