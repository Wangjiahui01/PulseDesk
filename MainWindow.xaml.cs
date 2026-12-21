using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using PulseDesk.Models;
using PulseDesk.Services;

namespace PulseDesk;

public partial class MainWindow : Window
{
    private enum PillLevel
    {
        Good,
        Warning,
        Bad,
        Neutral
    }

    private sealed record SamplePoint(
        DateTime Time,
        double CpuLoad,
        double? CpuTemperature,
        double GpuLoad,
        double? GpuTemperature);

    private static readonly SolidColorBrush GoodBrush = FrozenBrush(0x36, 0xE0, 0xA1);
    private static readonly SolidColorBrush GoodBackground = FrozenBrush(0x12, 0x36, 0x2F);
    private static readonly SolidColorBrush WarningBrush = FrozenBrush(0xFF, 0xB5, 0x47);
    private static readonly SolidColorBrush WarningBackground = FrozenBrush(0x3C, 0x2D, 0x17);
    private static readonly SolidColorBrush BadBrush = FrozenBrush(0xFF, 0x75, 0x85);
    private static readonly SolidColorBrush BadBackground = FrozenBrush(0x40, 0x21, 0x2A);
    private static readonly SolidColorBrush NeutralBrush = FrozenBrush(0x8D, 0x9E, 0xB8);
    private static readonly SolidColorBrush NeutralBackground = FrozenBrush(0x1B, 0x2A, 0x42);
    private static readonly Color CpuColor = Color.FromRgb(0x34, 0xD7, 0xFF);
    private static readonly Color GpuColor = Color.FromRgb(0x9A, 0x80, 0xFF);
    private static readonly Color CpuTempColor = Color.FromRgb(0xFF, 0xB5, 0x47);
    private static readonly Color GpuTempColor = Color.FromRgb(0xFF, 0x6A, 0xA9);
    private static readonly TimeSpan ToastDuration = TimeSpan.FromSeconds(2.8);

    private readonly SystemMonitorService _monitor = new();
    private readonly HistoryRepository _history = new();
    private readonly List<SamplePoint> _samples = new(14600);
    private readonly List<AlertEvent> _events = new();
    private readonly DispatcherTimer _toastTimer = new() { Interval = ToastDuration };

    private AppSettings _settings;
    private AlertEngine _alerts;
    private TrayIconService? _tray;
    private MetricSnapshot? _latest;
    private IReadOnlyList<ProcessRow>? _lastProcessSource;

    private string _currentPage = "overview";
    private int _overviewRangeSeconds = 60;
    private int _cpuRangeSeconds = 60;
    private int _gpuRangeSeconds = 60;
    private bool _isLoaded;
    private bool _isExiting;
    private bool _cleanedUp;
    private bool _historyReady;
    private bool _elevated;
    private bool _pawnIoInstalled;
    private bool _installingPawnIo;
    private bool _updatingSettingsUi;
    private bool _trayHintShown;
    private readonly bool _isSmokeTest;
    private bool _isUiActive;
    private bool _hideScheduled;
    private bool _eventBadgeDirty;
    private DateTime _lastHistoryWrite = DateTime.MinValue;
    private DateTime _lastHistoryCleanupUtc = DateTime.MinValue;

    public MainWindow()
    {
        _isSmokeTest = Environment.GetCommandLineArgs().Any(argument =>
            argument.Equals("--smoke-test", StringComparison.OrdinalIgnoreCase));
        TraceLog.Write("MainWindow ctor: before InitializeComponent");
        InitializeComponent();
        TraceLog.Write("MainWindow ctor: after InitializeComponent");
        _settings = AppSettings.Load();
        _settings.Normalize();
        _alerts = new AlertEngine(_settings);

        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastBorder.Visibility = Visibility.Collapsed;
        };
        HookSettingsChangeHandlers();
        LoadSettingsIntoUi(_settings);
        TraceLog.Write("MainWindow ctor: done");
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        TraceLog.Write("Window_Loaded: start");
        _isLoaded = true;
        _isUiActive = ComputeUiActive();

        try
        {
            _history.Initialize();
            _historyReady = true;
            _lastHistoryCleanupUtc = DateTime.UtcNow;
            foreach (var alert in _history.LoadRecentEvents())
                _events.Add(alert);
        }
        catch
        {
            _historyReady = false;
        }
        TraceLog.Write($"Window_Loaded: history ready={_historyReady}");

        Topmost = _settings.AlwaysOnTop;
        DataFolderText.Text = $"数据目录：{AppSettings.DataDirectory}";

        try
        {
            _tray = new TrayIconService();
            _tray.Initialize();
            _tray.OpenRequested += ShowFromTray;
            _tray.ExitRequested += ExitApplication;
            _tray.RefreshRequested += () => _monitor.RequestRefresh();
        }
        catch
        {
            _tray = null;
        }
        TraceLog.Write("Window_Loaded: tray done");

        _monitor.SnapshotReady += Monitor_SnapshotReady;
        _monitor.StatusChanged += Monitor_StatusChanged;
        _pawnIoInstalled = PawnIoService.IsInstalled();
        TraceLog.Write($"Window_Loaded: PawnIO installed={_pawnIoInstalled}");
        SetElevationUi(_monitor.IsElevated);
        Navigate("overview", updateNavigation: false);
        UpdateEventBadge();
        UpdateAlertMuteUi();
        _monitor.Start(_settings.SampleIntervalMs);
        TraceLog.Write("Window_Loaded: monitor started");

        if (_historyReady)
            CleanupHistoryIfNeeded();

        var launchArguments = Environment.GetCommandLineArgs();
        var explicitlyShown = launchArguments.Any(argument =>
            argument.Equals("--show", StringComparison.OrdinalIgnoreCase));
        var startHidden = !explicitlyShown &&
                          (_settings.StartMinimized || launchArguments.Any(argument =>
                              argument.Equals("--minimized", StringComparison.OrdinalIgnoreCase)));
        if (startHidden && _tray != null)
        {
            _trayHintShown = true;
            _hideScheduled = true;
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (!_hideScheduled)
                    return;
                _hideScheduled = false;
                HideToTray();
            }));
        }

        _ = RunSmokeTestIfRequestedAsync();
        TraceLog.Write("Window_Loaded: end");
    }

    private void HookSettingsChangeHandlers()
    {
        foreach (var box in new[]
                 {
                     CpuTempThresholdBox, GpuTempThresholdBox, CpuLoadThresholdBox,
                     GpuLoadThresholdBox, RamLoadThresholdBox,
                     CpuTempDelayBox, GpuTempDelayBox, CpuLoadDelayBox, GpuLoadDelayBox, RamLoadDelayBox,
                     AlertCooldownBox
                 })
            box.TextChanged += SettingsControl_Changed;

        foreach (var checkBox in new[]
                 {
                     AlertsEnabledCheck, MinimizeToTrayCheck, StartWithWindowsCheck,
                     StartMinimizedCheck, AlwaysOnTopCheck, AlertSoundCheck,
                     CpuTempAlertEnabledCheck, GpuTempAlertEnabledCheck, CpuLoadAlertEnabledCheck,
                     GpuLoadAlertEnabledCheck, RamLoadAlertEnabledCheck
                 })
            checkBox.Click += SettingsControl_Changed;

        foreach (var radio in new[] { Interval1000, Interval2000, Interval5000 })
            radio.Click += SettingsControl_Changed;
    }

    private void SettingsControl_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingSettingsUi)
            return;
        SettingsDirtyText.Text = "有未保存的修改";
        SettingsDirtyText.Foreground = WarningBrush;
    }

    private void LoadSettingsIntoUi(AppSettings settings)
    {
        _updatingSettingsUi = true;
        try
        {
            Interval1000.IsChecked = settings.SampleIntervalMs <= 1000;
            Interval2000.IsChecked = settings.SampleIntervalMs == 2000;
            Interval5000.IsChecked = settings.SampleIntervalMs >= 5000;
            AlertsEnabledCheck.IsChecked = settings.AlertsEnabled;
            MinimizeToTrayCheck.IsChecked = settings.MinimizeToTray;
            StartWithWindowsCheck.IsChecked = settings.StartWithWindows;
            StartMinimizedCheck.IsChecked = settings.StartMinimized;
            AlwaysOnTopCheck.IsChecked = settings.AlwaysOnTop;
            CpuTempThresholdBox.Text = settings.CpuTempThreshold.ToString("0.#", CultureInfo.InvariantCulture);
            GpuTempThresholdBox.Text = settings.GpuTempThreshold.ToString("0.#", CultureInfo.InvariantCulture);
            CpuLoadThresholdBox.Text = settings.CpuLoadThreshold.ToString("0.#", CultureInfo.InvariantCulture);
            GpuLoadThresholdBox.Text = settings.GpuLoadThreshold.ToString("0.#", CultureInfo.InvariantCulture);
            RamLoadThresholdBox.Text = settings.RamLoadThreshold.ToString("0.#", CultureInfo.InvariantCulture);
            CpuTempDelayBox.Text = (settings.CpuTempAlertDelaySeconds ?? settings.AlertDelaySeconds).ToString(CultureInfo.InvariantCulture);
            GpuTempDelayBox.Text = (settings.GpuTempAlertDelaySeconds ?? settings.AlertDelaySeconds).ToString(CultureInfo.InvariantCulture);
            CpuLoadDelayBox.Text = (settings.CpuLoadAlertDelaySeconds ?? settings.AlertDelaySeconds).ToString(CultureInfo.InvariantCulture);
            GpuLoadDelayBox.Text = (settings.GpuLoadAlertDelaySeconds ?? settings.AlertDelaySeconds).ToString(CultureInfo.InvariantCulture);
            RamLoadDelayBox.Text = (settings.RamLoadAlertDelaySeconds ?? settings.AlertDelaySeconds).ToString(CultureInfo.InvariantCulture);
            AlertCooldownBox.Text = settings.AlertCooldownMinutes.ToString(CultureInfo.InvariantCulture);
            AlertSoundCheck.IsChecked = settings.AlertSoundEnabled;
            CpuTempAlertEnabledCheck.IsChecked = settings.CpuTempAlertEnabled;
            GpuTempAlertEnabledCheck.IsChecked = settings.GpuTempAlertEnabled;
            CpuLoadAlertEnabledCheck.IsChecked = settings.CpuLoadAlertEnabled;
            GpuLoadAlertEnabledCheck.IsChecked = settings.GpuLoadAlertEnabled;
            RamLoadAlertEnabledCheck.IsChecked = settings.RamLoadAlertEnabled;
            SettingsDirtyText.Text = "修改设置后请点击保存";
            SettingsDirtyText.Foreground = NeutralBrush;
        }
        finally
        {
            _updatingSettingsUi = false;
        }
    }

    private void Monitor_StatusChanged(string status)
    {
        if (_isExiting)
            return;
        Dispatcher.BeginInvoke(() =>
        {
            LiveStatusText.Text = status;
            if (status == "实时监测中")
            {
                LiveDot.Fill = GoodBrush;
                LiveStatusText.Foreground = GoodBrush;
            }
            else if (status.Contains("重试", StringComparison.Ordinal))
            {
                LiveDot.Fill = BadBrush;
                LiveStatusText.Foreground = BadBrush;
            }
            else
            {
                LiveDot.Fill = WarningBrush;
                LiveStatusText.Foreground = WarningBrush;
            }
        });
    }

    private void Monitor_SnapshotReady(MetricSnapshot snapshot)
    {
        if (_isExiting)
            return;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() => ApplySnapshot(snapshot)));
    }

    private void ApplySnapshot(MetricSnapshot snapshot)
    {
        if (_isExiting)
            return;

        _latest = snapshot;
        _samples.Add(new SamplePoint(
            snapshot.Timestamp,
            snapshot.CpuLoad,
            snapshot.CpuTemperature,
            snapshot.GpuLoad,
            snapshot.GpuTemperature));
        if (_samples.Count > 14600)
            _samples.RemoveRange(0, _samples.Count - 14400);

        if (snapshot.IsElevated && snapshot.CpuTemperature.HasValue)
            _pawnIoInstalled = true;

        EvaluateAlerts(snapshot);
        PersistSample(snapshot);
        UpdateTray(snapshot);

        if (ComputeUiActive())
            RenderActiveSnapshot(snapshot, forceLists: false);
    }

    private bool ComputeUiActive() => IsVisible && WindowState != WindowState.Minimized;

    private void RenderActiveSnapshot(MetricSnapshot snapshot, bool forceLists)
    {
        ClockText.Text = snapshot.Timestamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        SetElevationUi(snapshot.IsElevated);

        if (_eventBadgeDirty)
        {
            UpdateEventBadge();
            _eventBadgeDirty = false;
        }

        switch (_currentPage)
        {
            case "cpu":
                UpdateCpuHero(snapshot);
                UpdateCpuCoreGrid(snapshot);
                if (forceLists || snapshot.Tick % 2 == 0)
                    UpdateCpuTable(snapshot);
                UpdateCpuChart();
                break;
            case "gpu":
                UpdateGpuHero(snapshot);
                if (forceLists || snapshot.Tick % 2 == 0)
                    UpdateGpuTable(snapshot);
                UpdateGpuChart();
                break;
            case "sensors":
                if (forceLists || snapshot.Tick % 2 == 0)
                    UpdateHardwareLists(snapshot);
                break;
            case "processes":
                if (forceLists || !ReferenceEquals(_lastProcessSource, snapshot.Processes))
                    UpdateProcesses(snapshot, forceLists);
                break;
            case "events":
                if (forceLists)
                    UpdateEventsUi();
                else
                    UpdateAlertMuteUi();
                break;
            case "settings":
                UpdateDiagnosticsSummary();
                break;
            default:
                UpdateOverview(snapshot);
                UpdateOverviewChart();
                break;
        }
    }

    private void UpdateOverview(MetricSnapshot snapshot)
    {
        CpuGauge.Value = snapshot.CpuLoad;
        CpuGauge.IsAvailable = true;
        CpuHeroNameText.Text = snapshot.CpuName;
        CpuTempHeroText.Text = FormatTemperature(snapshot.CpuTemperature);
        CpuPowerHeroText.Text = FormatPower(snapshot.CpuPower);
        CpuFreqHeroText.Text = FormatFrequency(snapshot.CpuFrequencyMhz);
        CpuCoresHeroText.Text = $"{snapshot.CpuCores}C / {snapshot.CpuThreads}T";
        if (snapshot.CpuTemperature.HasValue)
        {
            var (text, level) = snapshot.CpuTemperature >= 85
                ? ("温度偏高", PillLevel.Bad)
                : snapshot.CpuTemperature >= 75
                    ? ("偏热", PillLevel.Warning)
                    : ("运行良好", PillLevel.Good);
            SetPill(CpuHeroStatus, text, level);
        }
        else
        {
            SetPill(CpuHeroStatus, snapshot.CpuLoad >= 90 ? "高负载" : "实时", snapshot.CpuLoad >= 90 ? PillLevel.Warning : PillLevel.Good);
        }

        GpuGauge.IsAvailable = snapshot.GpuAvailable;
        GpuGauge.Value = snapshot.GpuAvailable ? snapshot.GpuLoad : 0;
        GpuHeroNameText.Text = snapshot.GpuName;
        GpuTempHeroText.Text = FormatTemperature(snapshot.GpuTemperature);
        GpuHotspotHeroText.Text = FormatTemperature(snapshot.GpuHotspotTemperature);
        GpuPowerHeroText.Text = FormatPower(snapshot.GpuPower);
        GpuFanHeroText.Text = FormatFanAndMemory(snapshot);
        if (!snapshot.GpuAvailable)
            SetPill(GpuHeroStatus, "未检测到", PillLevel.Neutral);
        else if (snapshot.GpuTemperature.HasValue)
        {
            var (text, level) = snapshot.GpuTemperature >= 83
                ? ("温度偏高", PillLevel.Bad)
                : snapshot.GpuTemperature >= 75
                    ? ("偏热", PillLevel.Warning)
                    : ("运行良好", PillLevel.Good);
            SetPill(GpuHeroStatus, text, level);
        }
        else
            SetPill(GpuHeroStatus, "实时", PillLevel.Good);

        RamGauge.Value = snapshot.RamLoad;
        RamGauge.IsAvailable = true;
        RamHeroSubText.Text = $"{snapshot.OsName} · 物理内存";
        RamUsedHeroText.Text = $"{snapshot.RamUsedGb:0.0} GB";
        RamAvailHeroText.Text = $"{snapshot.RamAvailableGb:0.0} GB";
        RamTotalHeroText.Text = $"{snapshot.RamTotalGb:0.0} GB";
        RamSpeedHeroText.Text = snapshot.RamFrequencyMhz > 100 ? $"{snapshot.RamFrequencyMhz:0} MHz" : "自动";
        var ramLevel = snapshot.RamLoad >= 90 ? PillLevel.Bad : snapshot.RamLoad >= 75 ? PillLevel.Warning : PillLevel.Good;
        SetPill(RamHeroStatus,
            snapshot.RamLoad >= 90 ? "内存紧张" : snapshot.RamLoad >= 75 ? "占用偏高" : "状态良好",
            ramLevel);

        ThermalList.ItemsSource = snapshot.ThermalMetrics;
        ThermalEmptyText.Visibility = snapshot.ThermalMetrics.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        OverviewFanList.ItemsSource = snapshot.FanMetrics;
        OverviewFanEmpty.Visibility = snapshot.FanMetrics.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        OverviewVoltageList.ItemsSource = snapshot.VoltageMetrics;
        OverviewVoltageEmpty.Visibility = snapshot.VoltageMetrics.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HealthList.ItemsSource = snapshot.HealthRows;

        if (snapshot.FanMetrics.Count == 0)
            OverviewFanSummary.Text = "风扇：未发现可读的风扇传感器";
        else
        {
            var summary = string.Join("  ·  ", snapshot.FanMetrics.Take(3).Select(metric => $"{metric.Name} {metric.ValueText}"));
            OverviewFanSummary.Text = $"风扇：{summary}";
        }

        MotherboardInfoText.Text = $"{snapshot.MotherboardName} · {snapshot.OsName}";
        DiskActiveText.Text = $"{snapshot.DiskActivePercent:0.#} %";
        DiskRwText.Text = $"读 {snapshot.DiskReadMBs:0.##} MB/s · 写 {snapshot.DiskWriteMBs:0.##} MB/s";
        NetUpText.Text = $"↑ {SensorFormatter.FormatRateShort(snapshot.NetworkUpKBps)}";
        var networkName = string.IsNullOrWhiteSpace(snapshot.ActiveNetworkName) ? "活动网卡" : snapshot.ActiveNetworkName;
        NetDownText.Text = $"↓ {SensorFormatter.FormatRateShort(snapshot.NetworkDownKBps)} · {networkName}";
        UptimeText.Text = FormatUptime(snapshot.Uptime);
    }

    private void UpdateCpuHero(MetricSnapshot snapshot)
    {
        CpuPageGauge.Value = snapshot.CpuLoad;
        CpuPageGauge.IsAvailable = true;
        CpuPageNameText.Text = snapshot.CpuName;
        CpuPageMetaText.Text =
            $"{snapshot.CpuCores} 核 {snapshot.CpuThreads} 线程 · {snapshot.MotherboardName} · {snapshot.OsName}";
        CpuTempText.Text = FormatTemperature(snapshot.CpuTemperature);
        CpuMaxCoreText.Text = FormatTemperature(snapshot.CpuMaxCoreTemperature);
        CpuPowerText.Text = FormatPower(snapshot.CpuPower);
        CpuVoltageText.Text = FormatVoltage(snapshot.CpuVoltage);
        CpuFreqText.Text = FormatFrequency(snapshot.CpuFrequencyMhz);
        CpuCoreThreadText.Text = $"{snapshot.CpuCores} / {snapshot.CpuThreads}";
        CpuUptimeText.Text = FormatUptime(snapshot.Uptime);
        CpuSensorCountText.Text = snapshot.Sensors.Count(sensor => sensor.Group is "CPU" or "主板").ToString(CultureInfo.InvariantCulture);

        if (snapshot.CpuTemperature.HasValue)
        {
            var (text, level) = snapshot.CpuTemperature >= 85
                ? ("温度偏高", PillLevel.Bad)
                : snapshot.CpuTemperature >= 75
                    ? ("偏热", PillLevel.Warning)
                    : ("状态良好", PillLevel.Good);
            SetPill(CpuPageStatusText, text, level);
        }
        else
            SetPill(CpuPageStatusText,
                snapshot.IsElevated ? "温度不可用" : "标准权限",
                snapshot.IsElevated ? PillLevel.Warning : PillLevel.Neutral);
    }

    private void UpdateGpuHero(MetricSnapshot snapshot)
    {
        GpuPageGauge.IsAvailable = snapshot.GpuAvailable;
        GpuPageGauge.Value = snapshot.GpuAvailable ? snapshot.GpuLoad : 0;
        GpuPageNameText.Text = snapshot.GpuName;
        GpuPageMetaText.Text = snapshot.GpuAvailable
            ? $"{(snapshot.GpuDriverVersion.Length > 0 ? $"驱动 {snapshot.GpuDriverVersion} · " : string.Empty)}显存 {snapshot.GpuMemoryTotalMb / 1024d:0.#} GB · {snapshot.GpuLoad:0.#}% 负载"
            : "未检测到可用的独立显卡，已保留 CPU 与系统监控";
        GpuTempText.Text = FormatTemperature(snapshot.GpuTemperature);
        GpuHotspotText.Text = FormatTemperature(snapshot.GpuHotspotTemperature);
        GpuMemTempText.Text = FormatTemperature(snapshot.GpuMemoryTemperature);
        GpuPowerText.Text = FormatPower(snapshot.GpuPower);
        GpuFanRpmText.Text = snapshot.GpuFanRpm.HasValue ? $"{snapshot.GpuFanRpm:0} RPM" : "--";
        GpuFanPctText.Text = snapshot.GpuFanPercent.HasValue ? $"{snapshot.GpuFanPercent:0.#} %" : "--";
        GpuVramText.Text = snapshot.GpuMemoryTotalMb > 0
            ? $"{snapshot.GpuMemoryUsedMb / 1024d:0.0} / {snapshot.GpuMemoryTotalMb / 1024d:0.#} GB"
            : "--";
        GpuMemClockText.Text = snapshot.GpuMemoryClockMhz.HasValue ? $"{snapshot.GpuMemoryClockMhz:0} MHz" : "--";
        GpuCoreClockText.Text = snapshot.GpuCoreClockMhz.HasValue ? $"{snapshot.GpuCoreClockMhz:0} MHz" : "--";
        GpuVoltageText.Text = FormatVoltage(snapshot.GpuVoltage);
        GpuPowerLimitText.Text = snapshot.GpuPowerLimit.HasValue ? $"{snapshot.GpuPowerLimit:0} W" : "--";
        GpuDriverText.Text = string.IsNullOrWhiteSpace(snapshot.GpuDriverVersion) ? "--" : snapshot.GpuDriverVersion;

        if (!snapshot.GpuAvailable)
            SetPill(GpuPageStatusText, "未检测到", PillLevel.Neutral);
        else if (snapshot.GpuTemperature.HasValue)
        {
            var (text, level) = snapshot.GpuTemperature >= 83
                ? ("温度偏高", PillLevel.Bad)
                : snapshot.GpuTemperature >= 75
                    ? ("偏热", PillLevel.Warning)
                    : ("状态良好", PillLevel.Good);
            SetPill(GpuPageStatusText, text, level);
        }
        else
            SetPill(GpuPageStatusText, "实时", PillLevel.Good);
    }

    private void UpdateCpuCoreGrid(MetricSnapshot snapshot)
    {
        CpuCoreGrid.ItemsSource = snapshot.CpuCoreLoads;
        CpuCoreSummaryText.Text = snapshot.CpuCoreLoads.Count > 0
            ? $"{snapshot.CpuCoreLoads.Count} 个核心 · {snapshot.CpuThreads} 个逻辑线程"
            : $"{snapshot.CpuThreads} 个逻辑线程";
        CpuCoreEmptyText.Visibility = snapshot.CpuCoreLoads.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateCpuTable(MetricSnapshot snapshot)
    {
        var cpuRows = snapshot.Sensors
            .Where(sensor => sensor.Group is "CPU" or "主板")
            .ToList();
        CpuSensorList.ItemsSource = cpuRows;
        CpuTableCountText.Text = $"{cpuRows.Count} 项";
        CpuSensorEmptyText.Visibility = cpuRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateGpuTable(MetricSnapshot snapshot)
    {
        var gpuRows = snapshot.Sensors
            .Where(sensor => sensor.Group == "显卡")
            .OrderBy(sensor => CategoryOrder(sensor.Category))
            .ToList();
        GpuSensorList.ItemsSource = gpuRows;
        GpuTableCountText.Text = $"{gpuRows.Count} 项";
        GpuSensorEmptyText.Visibility = gpuRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateHardwareLists(MetricSnapshot snapshot)
    {
        FanList.ItemsSource = snapshot.FanMetrics;
        FanEmptyText.Visibility = snapshot.FanMetrics.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FanCountText.Text = $"{snapshot.FanSensors.Count} 项";

        VoltageList.ItemsSource = snapshot.VoltageMetrics;
        VoltageEmptyText.Visibility = snapshot.VoltageMetrics.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        VoltageCountText.Text = $"{snapshot.VoltageSensors.Count} 项";

        var temperatureMetrics = BuildTemperatureQuickMetrics(snapshot.TemperatureSensors);
        TemperatureList.ItemsSource = temperatureMetrics;
        TemperatureEmptyText.Visibility = temperatureMetrics.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TemperatureCountText.Text = $"{snapshot.TemperatureSensors.Count} 项";

        DiskList.ItemsSource = snapshot.PhysicalDisks;
        DiskEmptyText.Visibility = snapshot.PhysicalDisks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        VolumeList.ItemsSource = snapshot.Volumes;
        DiskCountText.Text = snapshot.PhysicalDisks.Count > 0
            ? $"{snapshot.PhysicalDisks.Count} 块磁盘"
            : $"{snapshot.Volumes.Count} 个卷";

        AllSensorList.ItemsSource = snapshot.Sensors;
        AllSensorCountText.Text = $"{snapshot.Sensors.Count} 项";
        AllSensorEmptyText.Visibility = snapshot.Sensors.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateProcesses(MetricSnapshot snapshot, bool force)
    {
        if (!force && ReferenceEquals(_lastProcessSource, snapshot.Processes))
            return;
        _lastProcessSource = snapshot.Processes;
        ProcessList.ItemsSource = snapshot.Processes;
        ProcessEmptyText.Visibility = snapshot.Processes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ProcessCountText.Text = snapshot.Processes.Count.ToString(CultureInfo.InvariantCulture);

        var topCpu = snapshot.Processes.OrderByDescending(process => process.CpuPercent).FirstOrDefault();
        TopCpuProcessText.Text = topCpu?.Name ?? "--";
        TopCpuProcessValueText.Text = topCpu == null ? "暂无数据" : $"{topCpu.CpuPercent:0.0}% · PID {topCpu.Pid}";

        var topMemory = snapshot.Processes.OrderByDescending(process => process.MemoryMb).FirstOrDefault();
        TopMemoryProcessText.Text = topMemory?.Name ?? "--";
        TopMemoryProcessValueText.Text = topMemory == null ? "暂无数据" : $"{topMemory.MemoryText} · PID {topMemory.Pid}";
    }

    private void UpdateDiagnosticsSummary()
    {
        var snapshot = _latest;
        var hashOk = false;
        try
        {
            hashOk = PawnIoService.GetEmbeddedInstallerHash() == PawnIoService.ExpectedSha256;
        }
        catch
        {
            // Reported as a failed check in the diagnostics summary.
        }
        var permission = _elevated ? "管理员模式" : "标准权限";
        var driver = _pawnIoInstalled ? "PawnIO 已安装" : "PawnIO 未安装";
        var sensorText = snapshot == null ? "等待首次采样" : $"有效传感器 {snapshot.Sensors.Count} 项";
        DiagStatusText.Text = $"当前状态：{permission} · {driver} · {sensorText} · 内置安装包{(hashOk ? "校验通过" : "校验失败")}";
    }

    private static IReadOnlyList<QuickMetric> BuildTemperatureQuickMetrics(IReadOnlyList<SensorRow> sensors)
    {
        return sensors
            .Where(sensor => sensor.NumericValue.HasValue && sensor.NumericValue.Value > 0 && sensor.NumericValue.Value < 130)
            .OrderByDescending(sensor => sensor.NumericValue)
            .Take(12)
            .Select(sensor =>
            {
                var value = sensor.NumericValue ?? 0;
                var (accent, background) = value >= 85
                    ? (BadBrush, BadBackground)
                    : value >= 75
                        ? (WarningBrush, WarningBackground)
                        : (GoodBrush, GoodBackground);
                _ = background;
                return new QuickMetric
                {
                    Name = sensor.Name,
                    Detail = sensor.Hardware,
                    ValueText = sensor.ValueText,
                    Fraction = Math.Clamp(value, 0, 100),
                    Accent = accent
                };
            })
            .ToList();
    }

    private static int CategoryOrder(string category) => category switch
    {
        "负载" => 0,
        "温度" => 1,
        "风扇" => 2,
        "功耗" => 3,
        "频率" => 4,
        "电压" => 5,
        _ => 6
    };

    private void UpdateChartsForCurrentPage()
    {
        if (_latest == null)
            return;
        switch (_currentPage)
        {
            case "overview":
                UpdateOverviewChart();
                break;
            case "cpu":
                UpdateCpuChart();
                break;
            case "gpu":
                UpdateGpuChart();
                break;
        }
    }

    private void UpdateOverviewChart()
    {
        var points = PointsInWindow(_overviewRangeSeconds);
        OverviewChart.WindowSeconds = _overviewRangeSeconds;
        OverviewChart.ExpectedPoints = ExpectedPoints(_overviewRangeSeconds);
        OverviewChart.Series = new[]
        {
            new ChartSeries
            {
                Name = "CPU 负载",
                Color = CpuColor,
                Values = points.Select(point => (double?)point.CpuLoad).ToList(),
                Fill = true
            },
            new ChartSeries
            {
                Name = "GPU 负载",
                Color = GpuColor,
                Values = points.Select(point => (double?)point.GpuLoad).ToList(),
                Fill = true
            },
            new ChartSeries
            {
                Name = "CPU 温度",
                Color = CpuTempColor,
                Values = points.Select(point => point.CpuTemperature).ToList()
            },
            new ChartSeries
            {
                Name = "GPU 温度",
                Color = GpuTempColor,
                Values = points.Select(point => point.GpuTemperature).ToList()
            }
        };
    }

    private void UpdateCpuChart()
    {
        var points = PointsInWindow(_cpuRangeSeconds);
        CpuChart.WindowSeconds = _cpuRangeSeconds;
        CpuChart.ExpectedPoints = ExpectedPoints(_cpuRangeSeconds);
        CpuChart.Series = new[]
        {
            new ChartSeries
            {
                Name = "CPU 负载",
                Color = CpuColor,
                Values = points.Select(point => (double?)point.CpuLoad).ToList(),
                Fill = true
            },
            new ChartSeries
            {
                Name = "CPU 温度",
                Color = CpuTempColor,
                Values = points.Select(point => point.CpuTemperature).ToList()
            }
        };
    }

    private void UpdateGpuChart()
    {
        var points = PointsInWindow(_gpuRangeSeconds);
        GpuChart.WindowSeconds = _gpuRangeSeconds;
        GpuChart.ExpectedPoints = ExpectedPoints(_gpuRangeSeconds);
        GpuChart.Series = new[]
        {
            new ChartSeries
            {
                Name = "GPU 负载",
                Color = GpuColor,
                Values = points.Select(point => (double?)point.GpuLoad).ToList(),
                Fill = true
            },
            new ChartSeries
            {
                Name = "GPU 温度",
                Color = GpuTempColor,
                Values = points.Select(point => point.GpuTemperature).ToList()
            }
        };
    }

    private List<SamplePoint> PointsInWindow(int seconds)
    {
        var cutoff = DateTime.Now.AddSeconds(-seconds);
        var startIndex = 0;
        for (var i = _samples.Count - 1; i >= 0; i--)
        {
            if (_samples[i].Time >= cutoff)
                startIndex = i;
            else
                break;
        }
        return startIndex >= _samples.Count ? new List<SamplePoint>() : _samples.GetRange(startIndex, _samples.Count - startIndex);
    }

    private int ExpectedPoints(int seconds) =>
        Math.Max(2, (int)Math.Round(seconds * 1000d / Math.Max(500, _settings.SampleIntervalMs)));

    private void EvaluateAlerts(MetricSnapshot snapshot)
    {
        foreach (var alert in _alerts.Evaluate(snapshot))
            HandleNewAlert(alert);
    }

    private void HandleNewAlert(AlertEvent alert)
    {
        var persisted = alert;
        if (_historyReady)
        {
            try
            {
                persisted = _history.InsertEvent(alert);
            }
            catch
            {
                // Alert display still works even if disk logging fails.
            }
        }
        _events.Insert(0, persisted);
        if (_events.Count > 250)
            _events.RemoveRange(250, _events.Count - 250);

        if (_isUiActive && _currentPage == "events")
            UpdateEventsUi();
        else
        {
            UpdateEventBadge();
            _eventBadgeDirty = true;
        }
        if (_settings.AlertSoundEnabled && !_isSmokeTest)
            AlertSound.Play(persisted.Severity == "严重");
        _tray?.ShowBalloon(persisted.Title, persisted.Detail, persisted.Severity == "严重");
        if (_isUiActive)
            ShowToast($"{persisted.Title}：{persisted.Detail}", true);
    }

    private void PersistSample(MetricSnapshot snapshot)
    {
        if (!_historyReady)
            return;
        if ((snapshot.Timestamp - _lastHistoryWrite).TotalSeconds < _settings.HistoryIntervalSeconds)
            return;
        _lastHistoryWrite = snapshot.Timestamp;
        var cleanupDue = _lastHistoryCleanupUtc == DateTime.MinValue ||
                         DateTime.UtcNow - _lastHistoryCleanupUtc >= TimeSpan.FromDays(1);
        if (cleanupDue)
            _lastHistoryCleanupUtc = DateTime.UtcNow;

        _ = Task.Run(() =>
        {
            try
            {
                _history.InsertSample(snapshot.Timestamp, snapshot);
            }
            catch
            {
                _historyReady = false;
                return;
            }

            if (cleanupDue)
            {
                try
                {
                    _history.CleanupExpired();
                }
                catch
                {
                    // Cleanup runs again after the next restart.
                }
            }
        });
    }

    private void UpdateTray(MetricSnapshot snapshot)
    {
        var cpuTemp = snapshot.CpuTemperature.HasValue ? $"{snapshot.CpuTemperature:0}°C" : "--";
        var gpuTemp = snapshot.GpuTemperature.HasValue ? $"{snapshot.GpuTemperature:0}°C" : "--";
        _tray?.UpdateTooltip(
            $"CPU {snapshot.CpuLoad:0}% {cpuTemp} | GPU {snapshot.GpuLoad:0}% {gpuTemp} | RAM {snapshot.RamLoad:0}%");
    }

    private void UpdateEventsUi()
    {
        EventsList.ItemsSource = null;
        EventsList.ItemsSource = _events;
        var count = _events.Count;
        EventsEmptyPanel.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateEventBadge();
        UpdateAlertMuteUi();
    }

    private void UpdateEventBadge()
    {
        var count = _events.Count;
        EventCountBadge.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        EventCountText.Text = count > 99 ? "99+" : count.ToString(CultureInfo.InvariantCulture);
    }

    private void UpdateAlertMuteUi()
    {
        var muted = _alerts.IsMuted(DateTime.Now);
        MuteAlertsButton.Content = muted ? "取消静音" : "静音 1 小时";
        var enabledRules = new[]
        {
            _settings.CpuTempAlertEnabled, _settings.GpuTempAlertEnabled, _settings.CpuLoadAlertEnabled,
            _settings.GpuLoadAlertEnabled, _settings.RamLoadAlertEnabled
        }.Count(enabled => enabled);
        var cooldownText = _settings.AlertCooldownMinutes == 0 ? "仅首次提醒" : $"重复提醒间隔 {_settings.AlertCooldownMinutes} 分钟";
        var text = _events.Count == 0
            ? $"已启用 {enabledRules}/5 条告警规则 · 超过阈值并持续设定时间后触发 · {cooldownText}"
            : $"共 {_events.Count} 条记录 · 启用 {enabledRules}/5 条规则 · {cooldownText}";
        if (!_settings.AlertsEnabled)
            text = "告警当前已关闭，可在设置页重新启用 · " + text;
        if (muted)
            text += $" · 已静音至 {_alerts.MutedUntil:HH:mm}";
        EventsSummaryText.Text = text;
    }

    private void MuteAlerts_Click(object sender, RoutedEventArgs e)
    {
        if (_alerts.IsMuted(DateTime.Now))
        {
            _alerts.Unmute();
            ShowToast("告警已恢复");
        }
        else
        {
            _alerts.Mute(TimeSpan.FromHours(1));
            ShowToast("告警已静音 1 小时");
        }
        UpdateAlertMuteUi();
    }

    private void Navigate(string page, bool updateNavigation = true)
    {
        _currentPage = page;
        foreach (var scrollViewer in new[] { PageOverview, PageCpu, PageGpu, PageSensors, PageProcesses, PageEvents, PageSettings })
            scrollViewer.Visibility = Visibility.Collapsed;

        switch (page)
        {
            case "cpu":
                PageCpu.Visibility = Visibility.Visible;
                PageTitleText.Text = "处理器";
                PageSubtitleText.Text = "CPU 负载、温度、频率与主板传感器";
                break;
            case "gpu":
                PageGpu.Visibility = Visibility.Visible;
                PageTitleText.Text = "显卡";
                PageSubtitleText.Text = "GPU 核心、显存、功耗与风扇状态";
                break;
            case "sensors":
                PageSensors.Visibility = Visibility.Visible;
                PageTitleText.Text = "硬件传感器";
                PageSubtitleText.Text = "风扇转速、供电电压、温度与存储健康";
                break;
            case "processes":
                PageProcesses.Visibility = Visibility.Visible;
                PageTitleText.Text = "资源进程";
                PageSubtitleText.Text = "查看最消耗 CPU 与内存的进程";
                break;
            case "events":
                PageEvents.Visibility = Visibility.Visible;
                PageTitleText.Text = "事件日志";
                PageSubtitleText.Text = "阈值告警与历史记录";
                break;
            case "settings":
                PageSettings.Visibility = Visibility.Visible;
                PageTitleText.Text = "设置";
                PageSubtitleText.Text = "采样频率、告警阈值与启动行为";
                break;
            default:
                page = "overview";
                _currentPage = "overview";
                PageOverview.Visibility = Visibility.Visible;
                PageTitleText.Text = "总览面板";
                PageSubtitleText.Text = "处理器、显卡与系统状态的实时脉搏";
                break;
        }

        if (updateNavigation)
            SetNavigationSelection(page);

        if (!_isLoaded)
            return;
        if (_latest != null)
            RenderActiveSnapshot(_latest, forceLists: true);
        else
        {
            UpdateChartsForCurrentPage();
            if (page == "events")
                UpdateEventsUi();
            else if (page == "settings")
                UpdateDiagnosticsSummary();
        }
    }

    private void SetNavigationSelection(string page)
    {
        var buttons = FindVisualChildren<RadioButton>(this)
            .Where(button => button.GroupName == "MainNav")
            .ToList();
        foreach (var button in buttons)
            button.IsChecked = string.Equals(button.Tag as string, page, StringComparison.Ordinal);
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded || sender is not RadioButton { Tag: string page })
            return;
        Navigate(page, updateNavigation: false);
    }

    private void OverviewRange_Checked(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded || sender is not RadioButton { Tag: string tag } || !int.TryParse(tag, out var seconds))
            return;
        _overviewRangeSeconds = seconds;
        if (_currentPage == "overview")
            UpdateOverviewChart();
    }

    private void CpuRange_Checked(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded || sender is not RadioButton { Tag: string tag } || !int.TryParse(tag, out var seconds))
            return;
        _cpuRangeSeconds = seconds;
        if (_currentPage == "cpu")
            UpdateCpuChart();
    }

    private void GpuRange_Checked(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded || sender is not RadioButton { Tag: string tag } || !int.TryParse(tag, out var seconds))
            return;
        _gpuRangeSeconds = seconds;
        if (_currentPage == "gpu")
            UpdateGpuChart();
    }

    private void SetElevationUi(bool elevated)
    {
        _elevated = elevated;
        var fullSensorMode = elevated && _pawnIoInstalled;
        AdminStatusText.Text = !elevated ? "标准权限" : fullSensorMode ? "管理员权限" : "管理员 · 缺驱动";
        AdminDot.Fill = fullSensorMode ? GoodBrush : WarningBrush;
        if (!elevated)
            AdminHintText.Text = "启用管理员模式可读取完整温度、主板风扇与电压。";
        else if (!fullSensorMode)
            AdminHintText.Text = "管理员模式已启用；安装 PawnIO 传感器驱动后可读取 CPU 温度、主板风扇与供电轨。";
        else
            AdminHintText.Text = "完整传感器模式已启用，可读取处理器温度、主板风扇与供电轨。";

        ElevateButton.Visibility = fullSensorMode ? Visibility.Collapsed : Visibility.Visible;
        ElevateButton.IsEnabled = !_installingPawnIo;
        ElevateButton.Content = _installingPawnIo
            ? "正在安装驱动…"
            : elevated
                ? "安装传感器驱动"
                : "启用完整传感器";
        ApplyPermissionBanner();
    }

    private void ApplyPermissionBanner()
    {
        if (_elevated && _pawnIoInstalled)
        {
            OverviewPermissionBanner.Visibility = Visibility.Collapsed;
            return;
        }
        OverviewPermissionBanner.Visibility = Visibility.Visible;
        if (!_elevated)
        {
            PermissionBannerText.Text = _latest?.CollectionNotice.Length > 0
                ? $"{_latest.CollectionNotice}。"
                : "当前为标准权限，CPU 温度、主板风扇与电压可能不可见。启用管理员模式后可读取完整传感器。";
            PermissionBannerButton.Content = "管理员模式";
            PermissionBannerButton.IsEnabled = !_installingPawnIo;
        }
        else
        {
            PermissionBannerText.Text = _installingPawnIo
                ? "正在安装官方签名的 PawnIO 2.2.0 传感器驱动，请稍候…"
                : "管理员模式已启用，但尚未安装 PawnIO 传感器驱动。安装后才能读取 CPU 温度、主板风扇、风扇转速与供电电压（约 3.3 MB，官方签名）。";
            PermissionBannerButton.Content = _installingPawnIo ? "正在安装…" : "安装传感器驱动";
            PermissionBannerButton.IsEnabled = !_installingPawnIo;
        }
    }

    private static (string Text, PillLevel Level) PillForState(PillLevel level) => level switch
    {
        PillLevel.Good => ("运行良好", PillLevel.Good),
        PillLevel.Warning => ("需要关注", PillLevel.Warning),
        PillLevel.Bad => ("状态异常", PillLevel.Bad),
        _ => ("未知", PillLevel.Neutral)
    };

    private static void SetPill(TextBlock textBlock, string text, PillLevel level)
    {
        textBlock.Text = text;
        textBlock.Foreground = level switch
        {
            PillLevel.Good => GoodBrush,
            PillLevel.Warning => WarningBrush,
            PillLevel.Bad => BadBrush,
            _ => NeutralBrush
        };
        if (textBlock.Parent is Border border)
        {
            border.Background = level switch
            {
                PillLevel.Good => GoodBackground,
                PillLevel.Warning => WarningBackground,
                PillLevel.Bad => BadBackground,
                _ => NeutralBackground
            };
        }
    }

    private static string FormatTemperature(double? value) => value.HasValue ? $"{value:0.#} °C" : "--";
    private static string FormatPower(double? value) => value.HasValue ? $"{value:0.#} W" : "--";
    private static string FormatVoltage(double? value) => value.HasValue ? $"{value:0.###} V" : "--";

    private static string FormatFrequency(double value)
    {
        if (value <= 0)
            return "--";
        return value >= 1000 ? $"{value / 1000d:0.00} GHz" : $"{value:0} MHz";
    }

    private static string FormatFanAndMemory(MetricSnapshot snapshot)
    {
        var parts = new List<string>(2);
        if (snapshot.GpuFanPercent.HasValue)
            parts.Add($"{snapshot.GpuFanPercent:0}%");
        else if (snapshot.GpuFanRpm.HasValue)
            parts.Add($"{snapshot.GpuFanRpm:0}R");
        if (snapshot.GpuMemoryTotalMb > 0)
            parts.Add($"{snapshot.GpuMemoryUsedMb / 1024d:0.0}G");
        return parts.Count > 0 ? string.Join(" / ", parts) : "--";
    }

    private static string FormatUptime(TimeSpan uptime) =>
        uptime.TotalDays >= 1
            ? $"{(int)uptime.TotalDays}天 {uptime.Hours}小时"
            : $"{uptime.Hours}小时 {uptime.Minutes}分";

    private static SolidColorBrush FrozenBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch
            {
                // The mouse button can be released before DragMove begins.
            }
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Window_StateChanged(object sender, EventArgs e)
    {
        if (MaximizeButton != null)
            MaximizeButton.Content = WindowState == WindowState.Maximized ? "\u25A3" : "\u25A1";
        if (_isLoaded)
            RefreshUiActivity();
    }

    private void Window_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_isLoaded)
            RefreshUiActivity();
    }

    private void RefreshUiActivity()
    {
        var active = ComputeUiActive();
        if (active && !_isUiActive && _latest != null)
        {
            _isUiActive = true;
            TraceLog.Write($"UI activated: refreshing page={_currentPage} tick={_latest.Tick}");
            RenderActiveSnapshot(_latest, forceLists: true);
        }
        else
        {
            _isUiActive = active;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        _monitor.RequestRefresh();
        ShowToast("已请求立即采样");
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_isExiting)
            return;

        if (_settings.MinimizeToTray && _tray != null)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        _isExiting = true;
        Cleanup();
        Dispatcher.BeginInvoke(new Action(() => Application.Current.Shutdown()));
    }

    private void HideToTray()
    {
        _hideScheduled = false;
        _isUiActive = false;
        TraceLog.Write("UI hidden: rendering paused, monitoring continues");
        Hide();
        _ = Task.Run(() =>
        {
            try
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            }
            catch
            {
                // Memory trimming is best-effort and must not affect tray behavior.
            }
        });
        if (!_trayHintShown)
        {
            _trayHintShown = true;
            _tray?.ShowBalloon("PulseDesk 仍在后台监控", "双击托盘图标可以重新打开面板，右键可退出。", false);
        }
    }

    public void ShowFromTray()
    {
        _hideScheduled = false;
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        _isUiActive = ComputeUiActive();
        ShowInTaskbar = true;
        Activate();
        var wasTopmost = Topmost;
        Topmost = true;
        Topmost = wasTopmost || _settings.AlwaysOnTop;
        Focus();
    }

    private void ExitApplication()
    {
        if (_isExiting)
            return;
        _isExiting = true;
        Cleanup();
        Application.Current.Shutdown();
    }

    private async void Elevate_Click(object sender, RoutedEventArgs e)
    {
        if (_installingPawnIo)
            return;

        if (_elevated)
        {
            _pawnIoInstalled = PawnIoService.IsInstalled();
            if (_pawnIoInstalled)
            {
                SetElevationUi(true);
                ShowToast("完整传感器驱动已经就绪");
                return;
            }
            await InstallPawnIoAsync();
            return;
        }

        StartElevationLaunch();
    }

    private void StartElevationLaunch()
    {
        try
        {
            LaunchReplacement("--elevated --show --replace-instance", requireElevation: true);
        }
        catch (Win32Exception)
        {
            ShowToast("已取消管理员授权", true);
        }
        catch (Exception ex)
        {
            ShowToast($"无法启动管理员模式：{ex.Message}", true);
        }
    }

    private void LaunchReplacement(string extraArguments, bool requireElevation)
    {
        var processPath = Environment.ProcessPath
                          ?? throw new InvalidOperationException("无法定位程序路径");
        var arguments = extraArguments;
        if (string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
            arguments = $"\"{Assembly.GetExecutingAssembly().Location}\" {extraArguments}";
        var startInfo = new ProcessStartInfo
        {
            FileName = processPath,
            Arguments = arguments,
            UseShellExecute = true,
            WorkingDirectory = AppContext.BaseDirectory
        };
        if (requireElevation)
            startInfo.Verb = "runas";
        var app = Application.Current as App;
        app?.PrepareForReplacement();
        try
        {
            if (Process.Start(startInfo) == null)
                throw new InvalidOperationException("新进程未能启动");
        }
        catch
        {
            app?.ResumeAfterFailedReplacement();
            throw;
        }

        _isExiting = true;
        Cleanup();
        Application.Current.Shutdown();
    }

    private async Task InstallPawnIoAsync()
    {
        if (!_elevated)
        {
            StartElevationLaunch();
            return;
        }

        var confirmation = MessageBox.Show(
            this,
            "读取 CPU 温度、主板风扇转速和供电电压需要安装 PawnIO 内核驱动。\n\n" +
            "• 版本：PawnIO 2.2.0（官方签名安装包）\n" +
            "• 来源：github.com/namazso/PawnIO.Setup\n" +
            "• 校验：安装程序内置于 PulseDesk，执行前会验证 SHA-256\n" +
            "• 用途：仅用于 LibreHardwareMonitor 读取硬件传感器\n\n" +
            "安装完成后 PulseDesk 会自动重启并加载完整传感器。\n\n是否现在安装？",
            "安装 PawnIO 传感器驱动",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirmation != MessageBoxResult.Yes)
            return;

        _installingPawnIo = true;
        SetElevationUi(true);
        ShowToast("正在安装 PawnIO 传感器驱动…");
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var result = await PawnIoService.InstallAsync();
            _installingPawnIo = false;
            if (result.Success)
            {
                _pawnIoInstalled = true;
                SetElevationUi(true);
                ShowToast("PawnIO 安装成功，正在重启以加载传感器…");
                await Task.Delay(900);
                try
                {
                    LaunchReplacement("--elevated --show --replace-instance", requireElevation: false);
                }
                catch (Exception ex)
                {
                    ShowToast($"PawnIO 已安装，但自动重启失败：{ex.Message}", true);
                    MessageBox.Show(this, "PawnIO 已安装成功。请手动关闭并重新打开 PulseDesk 以启用完整传感器。",
                        "PulseDesk", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                return;
            }

            SetElevationUi(true);
            MessageBox.Show(
                this,
                $"{result.Message}\n\n你可以访问 https://pawnio.eu/ 查看官方说明或手动安装，然后重新打开 PulseDesk。",
                "PawnIO 安装未完成",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            Mouse.OverrideCursor = null;
            if (!_isExiting)
            {
                _installingPawnIo = false;
                SetElevationUi(_elevated);
            }
        }
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadSettingsFromUi(out var updated, out var error))
        {
            ShowToast(error, true);
            return;
        }

        updated.Save();
        _settings = updated;
        _alerts.UpdateSettings(_settings);
        _monitor.UpdateInterval(_settings.SampleIntervalMs);
        Topmost = _settings.AlwaysOnTop;

        string? startupError = null;
        try
        {
            StartupManager.Apply(_settings.StartWithWindows, _settings.StartMinimized);
        }
        catch (Exception ex)
        {
            startupError = ex.Message;
        }

        SettingsDirtyText.Text = $"已保存并应用 · {DateTime.Now:HH:mm:ss}";
        SettingsDirtyText.Foreground = GoodBrush;
        UpdateAlertMuteUi();
        if (_latest != null)
            RenderActiveSnapshot(_latest, forceLists: true);
        ShowToast(startupError == null ? "设置已保存并生效" : "设置已保存，但开机启动项更新失败", startupError != null);
    }

    private bool TryReadSettingsFromUi(out AppSettings settings, out string error)
    {
        settings = new AppSettings();
        error = string.Empty;
        if (!TryReadNumber(CpuTempThresholdBox, "CPU 温度阈值", 60, 110, out var cpuTemp))
        {
            error = $"CPU 温度阈值需要在 60–110°C 之间";
            return false;
        }
        if (!TryReadNumber(GpuTempThresholdBox, "GPU 温度阈值", 60, 105, out var gpuTemp))
        {
            error = "GPU 温度阈值需要在 60–105°C 之间";
            return false;
        }
        if (!TryReadNumber(CpuLoadThresholdBox, "CPU 负载阈值", 30, 100, out var cpuLoad))
        {
            error = "CPU 负载阈值需要在 30–100% 之间";
            return false;
        }
        if (!TryReadNumber(GpuLoadThresholdBox, "GPU 负载阈值", 30, 100, out var gpuLoad))
        {
            error = "GPU 负载阈值需要在 30–100% 之间";
            return false;
        }
        if (!TryReadNumber(RamLoadThresholdBox, "内存占用阈值", 50, 100, out var ramLoad))
        {
            error = "内存占用阈值需要在 50–100% 之间";
            return false;
        }
        if (!TryReadInteger(CpuTempDelayBox, 1, 120, out var cpuTempDelay))
        {
            error = "CPU 温度告警持续时间需要是 1–120 之间的整数秒";
            return false;
        }
        if (!TryReadInteger(GpuTempDelayBox, 1, 120, out var gpuTempDelay))
        {
            error = "GPU 温度告警持续时间需要是 1–120 之间的整数秒";
            return false;
        }
        if (!TryReadInteger(CpuLoadDelayBox, 1, 120, out var cpuLoadDelay))
        {
            error = "CPU 负载告警持续时间需要是 1–120 之间的整数秒";
            return false;
        }
        if (!TryReadInteger(GpuLoadDelayBox, 1, 120, out var gpuLoadDelay))
        {
            error = "GPU 负载告警持续时间需要是 1–120 之间的整数秒";
            return false;
        }
        if (!TryReadInteger(RamLoadDelayBox, 1, 120, out var ramLoadDelay))
        {
            error = "内存告警持续时间需要是 1–120 之间的整数秒";
            return false;
        }
        if (!TryReadInteger(AlertCooldownBox, 0, 720, out var cooldownMinutes))
        {
            error = "重复提醒间隔需要是 0–720 之间的整数分钟";
            return false;
        }

        int interval = 1000;
        if (Interval2000.IsChecked == true)
            interval = 2000;
        else if (Interval5000.IsChecked == true)
            interval = 5000;

        settings.SampleIntervalMs = interval;
        settings.AlertsEnabled = AlertsEnabledCheck.IsChecked == true;
        settings.CpuTempThreshold = cpuTemp;
        settings.GpuTempThreshold = gpuTemp;
        settings.CpuLoadThreshold = cpuLoad;
        settings.GpuLoadThreshold = gpuLoad;
        settings.RamLoadThreshold = ramLoad;
        settings.AlertDelaySeconds = _settings.AlertDelaySeconds;
        settings.CpuTempAlertEnabled = CpuTempAlertEnabledCheck.IsChecked == true;
        settings.GpuTempAlertEnabled = GpuTempAlertEnabledCheck.IsChecked == true;
        settings.CpuLoadAlertEnabled = CpuLoadAlertEnabledCheck.IsChecked == true;
        settings.GpuLoadAlertEnabled = GpuLoadAlertEnabledCheck.IsChecked == true;
        settings.RamLoadAlertEnabled = RamLoadAlertEnabledCheck.IsChecked == true;
        settings.CpuTempAlertDelaySeconds = cpuTempDelay;
        settings.GpuTempAlertDelaySeconds = gpuTempDelay;
        settings.CpuLoadAlertDelaySeconds = cpuLoadDelay;
        settings.GpuLoadAlertDelaySeconds = gpuLoadDelay;
        settings.RamLoadAlertDelaySeconds = ramLoadDelay;
        settings.AlertCooldownMinutes = cooldownMinutes;
        settings.AlertSoundEnabled = AlertSoundCheck.IsChecked == true;
        settings.MinimizeToTray = MinimizeToTrayCheck.IsChecked == true;
        settings.StartWithWindows = StartWithWindowsCheck.IsChecked == true;
        settings.StartMinimized = StartMinimizedCheck.IsChecked == true;
        settings.AlwaysOnTop = AlwaysOnTopCheck.IsChecked == true;
        settings.HistoryIntervalSeconds = _settings.HistoryIntervalSeconds;
        settings.Normalize();
        return true;
    }

    private static bool TryReadInteger(TextBox box, int minimum, int maximum, out int value)
    {
        value = 0;
        if (!int.TryParse(box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return false;
        return value >= minimum && value <= maximum;
    }

    private static bool TryReadNumber(TextBox box, string label, double minimum, double maximum, out double value)
    {
        var text = box.Text.Trim();
        var parsed = double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
                     double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        if (!parsed || double.IsNaN(value) || double.IsInfinity(value) || value < minimum || value > maximum)
            return false;
        _ = label;
        return true;
    }

    private void ResetSettings_Click(object sender, RoutedEventArgs e)
    {
        var defaults = new AppSettings();
        LoadSettingsIntoUi(defaults);
        SettingsDirtyText.Text = "已填入默认值，点击保存后生效";
        SettingsDirtyText.Foreground = WarningBrush;
        ShowToast("已填入默认设置，请点击保存");
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.DataDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{AppSettings.DataDirectory}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ShowToast($"无法打开数据目录：{ex.Message}", true);
        }
    }

    private void ExportDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出 PulseDesk 诊断报告",
            Filter = "HTML 报告 (*.html)|*.html",
            FileName = $"PulseDesk_diagnostic_{DateTime.Now:yyyyMMdd_HHmm}.html",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            var hashOk = false;
            try
            {
                hashOk = PawnIoService.GetEmbeddedInstallerHash() == PawnIoService.ExpectedSha256;
            }
            catch
            {
                hashOk = false;
            }
            var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.1.0";
            var html = DiagnosticsService.BuildHtml(_latest, _elevated, _pawnIoInstalled, hashOk, version);
            File.WriteAllText(dialog.FileName, html, new System.Text.UTF8Encoding(true));
            ShowToast("诊断报告已导出");
        }
        catch (Exception ex)
        {
            ShowToast($"导出诊断报告失败：{ex.Message}", true);
        }
    }

    private void ExportSamples_Click(object sender, RoutedEventArgs e)
    {
        if (!_historyReady)
        {
            ShowToast("历史记录数据库不可用", true);
            return;
        }
        var dialog = new SaveFileDialog
        {
            Title = "导出历史监控数据",
            Filter = "CSV 文件 (*.csv)|*.csv",
            FileName = $"PulseDesk_history_{DateTime.Now:yyyyMMdd_HHmm}.csv",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            var count = _history.ExportSamplesCsv(dialog.FileName);
            ShowToast($"已导出 {count} 条历史采样");
        }
        catch (Exception ex)
        {
            ShowToast($"导出失败：{ex.Message}", true);
        }
    }

    private void ExportEvents_Click(object sender, RoutedEventArgs e)
    {
        if (_events.Count == 0)
        {
            ShowToast("当前没有可导出的事件");
            return;
        }
        var dialog = new SaveFileDialog
        {
            Title = "导出告警事件",
            Filter = "CSV 文件 (*.csv)|*.csv",
            FileName = $"PulseDesk_events_{DateTime.Now:yyyyMMdd_HHmm}.csv",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            using var writer = new StreamWriter(dialog.FileName, false, new System.Text.UTF8Encoding(true));
            writer.WriteLine("time,severity,title,detail");
            foreach (var alert in _events.OrderBy(alert => alert.Time))
            {
                writer.WriteLine(string.Join(",",
                    alert.Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    CsvField(alert.Severity),
                    CsvField(alert.Title),
                    CsvField(alert.Detail)));
            }
            ShowToast($"已导出 {_events.Count} 条事件");
        }
        catch (Exception ex)
        {
            ShowToast($"导出失败：{ex.Message}", true);
        }
    }

    private static string CsvField(string value) =>
        value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;

    private void ClearEvents_Click(object sender, RoutedEventArgs e)
    {
        if (_events.Count == 0)
        {
            ShowToast("当前没有事件记录");
            return;
        }
        if (MessageBox.Show(this, "确定要清空全部告警记录吗？此操作不可撤销。", "清空记录",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        _events.Clear();
        if (_historyReady)
        {
            try
            {
                _history.DeleteAllEvents();
            }
            catch
            {
                // The in-memory list is already cleared.
            }
        }
        UpdateEventsUi();
        ShowToast("告警记录已清空");
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => ExitApplication();

    private void ShowToast(string message, bool error = false)
    {
        ToastText.Text = message;
        ToastText.Foreground = error ? BadBrush : GoodBrush;
        ToastBorder.Background = error ? BadBackground : FrozenBrush(0x16, 0x33, 0x4C);
        ToastBorder.BorderBrush = error ? FrozenBrush(0x6A, 0x35, 0x42) : FrozenBrush(0x31, 0x6D, 0x96);
        ToastBorder.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void CleanupHistoryIfNeeded()
    {
        try
        {
            var count = _history.CountSamples();
            _ = count;
        }
        catch
        {
            _historyReady = false;
        }
    }

    private async Task RunSmokeTestIfRequestedAsync()
    {
        var arguments = Environment.GetCommandLineArgs();
        var index = Array.FindIndex(arguments, argument =>
            argument.Equals("--smoke-test", StringComparison.OrdinalIgnoreCase));
        if (index < 0 || index + 1 >= arguments.Length)
            return;

        var outputDirectory = arguments[index + 1];
        var report = new List<string>();
        try
        {
            Directory.CreateDirectory(outputDirectory);
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while ((_latest == null || _latest.Tick < 4) && DateTime.UtcNow < deadline)
                await Task.Delay(250);

            if (_latest == null)
                throw new InvalidOperationException("等待首个监控快照超时");

            var initial = _latest;
            report.Add($"snapshot_tick={initial.Tick}");
            report.Add($"cpu={initial.CpuName}");
            report.Add($"cpu_load={initial.CpuLoad:0.0}");
            report.Add($"cpu_temp={initial.CpuTemperature?.ToString("0.0", CultureInfo.InvariantCulture) ?? "unavailable"}");
            report.Add($"gpu={initial.GpuName}");
            report.Add($"gpu_available={initial.GpuAvailable}");
            report.Add($"gpu_load={initial.GpuLoad:0.0}");
            report.Add($"gpu_temp={initial.GpuTemperature?.ToString("0.0", CultureInfo.InvariantCulture) ?? "unavailable"}");
            report.Add($"gpu_power={initial.GpuPower?.ToString("0.0", CultureInfo.InvariantCulture) ?? "unavailable"}");
            report.Add($"gpu_fan_rpm={initial.GpuFanRpm?.ToString("0", CultureInfo.InvariantCulture) ?? "unavailable"}");
            report.Add($"gpu_fan_percent={initial.GpuFanPercent?.ToString("0", CultureInfo.InvariantCulture) ?? "unavailable"}");
            report.Add($"ram={initial.RamUsedGb:0.0}/{initial.RamTotalGb:0.0}GB ({initial.RamLoad:0.0}%)");
            report.Add($"disk_active={initial.DiskActivePercent:0.0}%");
            report.Add($"disk_read_write={initial.DiskReadMBs:0.00}/{initial.DiskWriteMBs:0.00}MB/s");
            report.Add($"network_up_down={initial.NetworkUpKBps:0.0}/{initial.NetworkDownKBps:0.0}KB/s ({initial.ActiveNetworkName})");
            report.Add($"sensors={initial.Sensors.Count}");
            report.Add($"cpu_core_loads={initial.CpuCoreLoads.Count}");
            report.Add($"processes={initial.Processes.Count}");
            report.Add($"volumes={initial.Volumes.Count}");
            report.Add($"physical_disks={initial.PhysicalDisks.Count}");
            report.Add($"elevated={initial.IsElevated}");
            report.Add($"notice={initial.CollectionNotice}");

            var pages = new[]
            {
                ("overview", "overview.png"),
                ("cpu", "cpu.png"),
                ("gpu", "gpu.png"),
                ("sensors", "sensors.png"),
                ("processes", "processes.png"),
                ("events", "events.png"),
                ("settings", "settings.png")
            };
            foreach (var (page, fileName) in pages)
            {
                if (page == "events")
                {
                    var now = DateTime.Now;
                    var synthetic = new MetricSnapshot
                    {
                        Timestamp = now,
                        CpuLoad = 99,
                        GpuLoad = 99,
                        CpuTemperature = 100,
                        GpuTemperature = 95,
                        GpuAvailable = true,
                        RamLoad = 95
                    };
                    _ = _alerts.Evaluate(synthetic, now.AddSeconds(-_settings.AlertDelaySeconds - 1));
                    foreach (var alert in _alerts.Evaluate(synthetic, now))
                        HandleNewAlert(alert);
                }

                Navigate(page, updateNavigation: true);
                await Task.Delay(260);
                CaptureVisual(RootGrid, Path.Combine(outputDirectory, fileName));

                if (page == "overview")
                {
                    PageOverview.ScrollToVerticalOffset(PageOverview.ScrollableHeight);
                    await Task.Delay(220);
                    CaptureVisual(RootGrid, Path.Combine(outputDirectory, "overview_bottom.png"));
                    PageOverview.ScrollToTop();
                }
                else if (page == "sensors")
                {
                    PageSensors.ScrollToVerticalOffset(PageSensors.ScrollableHeight);
                    await Task.Delay(220);
                    CaptureVisual(RootGrid, Path.Combine(outputDirectory, "sensors_bottom.png"));
                    PageSensors.ScrollToTop();
                }
                else if (page == "settings")
                {
                    PageSettings.ScrollToVerticalOffset(PageSettings.ScrollableHeight);
                    await Task.Delay(220);
                    CaptureVisual(RootGrid, Path.Combine(outputDirectory, "settings_bottom.png"));
                    PageSettings.ScrollToTop();
                }
            }

            Navigate("overview", updateNavigation: true);
            await Task.Delay(200);

            var historySamples = 0L;
            var sampleRows = 0;
            var eventRows = 0;
            if (_historyReady)
            {
                historySamples = _history.CountSamples();
                sampleRows = _history.ExportSamplesCsv(Path.Combine(outputDirectory, "history-export.csv"));
                eventRows = _history.ExportEventsCsv(Path.Combine(outputDirectory, "events-export.csv"));
            }
            var settingsParsed = TryReadSettingsFromUi(out var parsedSettings, out _);
            var settingsOk = settingsParsed &&
                             parsedSettings.AlertCooldownMinutes == 10 &&
                             parsedSettings.CpuTempAlertDelaySeconds == 5 &&
                             parsedSettings.AlertSoundEnabled;
            var pawnIoHashOk = PawnIoService.GetEmbeddedInstallerHash() == PawnIoService.ExpectedSha256;
            var diagnosticsPath = Path.Combine(outputDirectory, "diagnostic-report.html");
            var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.1.0";
            var diagnosticsHtml = DiagnosticsService.BuildHtml(initial, initial.IsElevated, PawnIoService.IsInstalled(), pawnIoHashOk, version);
            File.WriteAllText(diagnosticsPath, diagnosticsHtml, new System.Text.UTF8Encoding(true));
            var diagnosticsOk = File.Exists(diagnosticsPath) &&
                                diagnosticsHtml.Contains("PulseDesk 传感器诊断报告", StringComparison.Ordinal) &&
                                diagnosticsHtml.Contains("逐核心负载", StringComparison.Ordinal) &&
                                diagnosticsHtml.Contains("PawnIO", StringComparison.Ordinal);

            MuteAlerts_Click(this, new RoutedEventArgs());
            var muteOn = _alerts.IsMuted();
            MuteAlerts_Click(this, new RoutedEventArgs());
            var muteOff = !_alerts.IsMuted();
            var muteToggleOk = muteOn && muteOff;

            report.Add($"chart_series={OverviewChart.Series.Count}");
            report.Add($"pawnio_installed={PawnIoService.IsInstalled()}");
            report.Add($"pawnio_embedded_hash_ok={pawnIoHashOk}");
            report.Add($"diagnostics_report_ok={diagnosticsOk}");
            report.Add($"alert_mute_toggle_ok={muteToggleOk}");
            report.Add($"events_in_memory={_events.Count}");
            report.Add($"history_samples={historySamples}");
            report.Add($"sample_csv_rows={sampleRows}");
            report.Add($"event_csv_rows={eventRows}");
            report.Add($"settings_parse={settingsParsed}");
            report.Add($"settings_ok={settingsOk}");
            report.Add($"history_ready={_historyReady}");
            report.Add($"main_window_visible={IsVisible}");
            report.Add($"working_set_mb={Process.GetCurrentProcess().WorkingSet64 / 1024d / 1024d:0.0}");

            var passed =
                _latest.GpuAvailable &&
                _latest.Sensors.Count >= 10 &&
                _latest.Processes.Count > 0 &&
                _latest.RamTotalGb > 0 &&
                OverviewChart.Series.Count == 4 &&
                _events.Count >= 1 &&
                _historyReady &&
                sampleRows >= 1 &&
                eventRows >= 1 &&
                settingsOk &&
                pawnIoHashOk &&
                diagnosticsOk &&
                muteToggleOk &&
                initial.CpuCoreLoads.Count > 0;
            report.Insert(0, passed ? "RESULT=PASS" : "RESULT=FAIL");
            File.WriteAllLines(Path.Combine(outputDirectory, "smoke-report.txt"), report);
        }
        catch (Exception ex)
        {
            report.Insert(0, "RESULT=ERROR");
            report.Add(ex.ToString());
            try
            {
                Directory.CreateDirectory(outputDirectory);
                File.WriteAllLines(Path.Combine(outputDirectory, "smoke-report.txt"), report);
            }
            catch
            {
                // Nothing else to do in an isolated smoke-test run.
            }
        }
        finally
        {
            _isExiting = true;
            Cleanup();
            Application.Current.Shutdown();
        }
    }

    private static void CaptureVisual(UIElement element, string path)
    {
        element.UpdateLayout();
        var width = Math.Max(1, (int)Math.Ceiling(element.RenderSize.Width));
        var height = Math.Max(1, (int)Math.Ceiling(element.RenderSize.Height));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    public void PrepareForSystemShutdown()
    {
        _isExiting = true;
        Cleanup();
    }

    public void ShutdownResources() => Cleanup();

    private void Cleanup()
    {
        if (_cleanedUp)
            return;
        _cleanedUp = true;
        _toastTimer.Stop();
        _monitor.SnapshotReady -= Monitor_SnapshotReady;
        _monitor.StatusChanged -= Monitor_StatusChanged;
        _monitor.Dispose();
        _tray?.Dispose();
        _tray = null;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent == null)
            yield break;
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
                yield return match;
            foreach (var descendant in FindVisualChildren<T>(child))
                yield return descendant;
        }
    }
}
