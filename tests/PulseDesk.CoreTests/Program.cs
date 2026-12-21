using PulseDesk.Models;
using PulseDesk.Services;

var failures = new List<string>();
void Check(bool condition, string name)
{
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")} {name}");
    if (!condition)
        failures.Add(name);
}

// AlertEngine: delay, severity, hysteresis, repetition and disable/reset.
var settings = new AppSettings
{
    AlertsEnabled = true,
    CpuTempThreshold = 90,
    AlertDelaySeconds = 5,
    CpuLoadThreshold = 100,
    GpuTempThreshold = 110,
    GpuLoadThreshold = 100,
    RamLoadThreshold = 100
};
var engine = new AlertEngine(settings);
var start = new DateTime(2026, 1, 1, 12, 0, 0);
MetricSnapshot Sample(double temp) => new()
{
    CpuTemperature = temp,
    CpuLoad = 0,
    GpuAvailable = true,
    GpuLoad = 0,
    GpuTemperature = 50,
    RamLoad = 0
};

Check(engine.Evaluate(Sample(94), start).Count == 0, "alert waits before delay");
Check(engine.Evaluate(Sample(94), start.AddSeconds(4)).Count == 0, "alert still waits at 4 seconds");
var first = engine.Evaluate(Sample(94), start.AddSeconds(5));
Check(first.Count == 1 && first[0].Severity == "警告", "alert fires once at threshold");
Check(engine.Evaluate(Sample(98), start.AddSeconds(8)).Count == 0, "active alert does not repeat");
Check(engine.Evaluate(Sample(88), start.AddSeconds(9)).Count == 0, "value inside hysteresis keeps alert armed");
Check(engine.Evaluate(Sample(86), start.AddSeconds(10)).Count == 0, "value below hysteresis resets alert");
Check(engine.Evaluate(Sample(99), start.AddSeconds(11)).Count == 0, "second cycle waits again");
var second = engine.Evaluate(Sample(99), start.AddSeconds(16));
Check(second.Count == 1 && second[0].Severity == "严重", "second cycle fires as severe");
settings.AlertsEnabled = false;
Check(engine.Evaluate(Sample(120), start.AddSeconds(30)).Count == 0, "disabled engine emits nothing");

// Settings normalization.
var invalid = new AppSettings
{
    SampleIntervalMs = 123,
    CpuTempThreshold = 500,
    GpuTempThreshold = -10,
    CpuLoadThreshold = 0,
    GpuLoadThreshold = 1000,
    RamLoadThreshold = 10,
    AlertDelaySeconds = 0
};
invalid.Normalize();
Check(invalid.SampleIntervalMs == 1000, "normalize sample interval");
Check(invalid.CpuTempThreshold == 110 && invalid.GpuTempThreshold == 60, "normalize temperature thresholds");
Check(invalid.CpuLoadThreshold == 30 && invalid.GpuLoadThreshold == 100, "normalize load thresholds");
Check(invalid.RamLoadThreshold == 50 && invalid.AlertDelaySeconds == 1, "normalize ram threshold and delay");
var legacySettings = new AppSettings
{
    AlertDelaySeconds = 9,
    AlertCooldownMinutes = 999,
    CpuTempAlertDelaySeconds = null,
    AlertSoundEnabled = false
};
legacySettings.Normalize();
Check(legacySettings.CpuTempAlertDelaySeconds == 9 && legacySettings.CpuTempAlertEnabled, "legacy alert delay migrates to per-rule delay");
Check(legacySettings.AlertCooldownMinutes == 720 && !legacySettings.AlertSoundEnabled, "normalize alert cooldown and preserve sound flag");

// AlertEngine refinements: per-rule delays, enable flags, cooldown and mute.
var cooldownSettings = new AppSettings
{
    CpuTempThreshold = 90,
    GpuTempThreshold = 110,
    CpuLoadThreshold = 100,
    GpuLoadThreshold = 100,
    RamLoadThreshold = 100,
    CpuLoadAlertEnabled = false,
    GpuLoadAlertEnabled = false,
    RamLoadAlertEnabled = false,
    GpuTempAlertEnabled = false,
    CpuTempAlertDelaySeconds = 5,
    AlertCooldownMinutes = 10
};
var cooldownEngine = new AlertEngine(cooldownSettings);
var cooldownStart = start.AddHours(3);
Check(cooldownEngine.Evaluate(Sample(94), cooldownStart).Count == 0, "cooldown cycle waits for delay");
var cooldownFirst = cooldownEngine.Evaluate(Sample(94), cooldownStart.AddSeconds(5));
Check(cooldownFirst.Count == 1 && cooldownFirst[0].Severity == "警告", "cooldown cycle fires first warning");
Check(cooldownEngine.Evaluate(Sample(94), cooldownStart.AddMinutes(9)).Count == 0, "active alert respects cooldown interval");
var cooldownRepeat = cooldownEngine.Evaluate(Sample(94), cooldownStart.AddMinutes(10).AddSeconds(5));
Check(cooldownRepeat.Count == 1 && cooldownRepeat[0].Title == "CPU 温度过高", "active alert repeats after cooldown");
Check(cooldownEngine.Evaluate(Sample(80), cooldownStart.AddMinutes(11)).Count == 0, "hysteresis resets active alert");

var ruleSettings = new AppSettings
{
    CpuTempThreshold = 90,
    GpuTempThreshold = 80,
    CpuLoadThreshold = 100,
    GpuLoadThreshold = 100,
    RamLoadThreshold = 100,
    CpuLoadAlertEnabled = false,
    GpuLoadAlertEnabled = false,
    RamLoadAlertEnabled = false,
    CpuTempAlertDelaySeconds = 2,
    GpuTempAlertDelaySeconds = 8,
    AlertCooldownMinutes = 0
};
var ruleEngine = new AlertEngine(ruleSettings);
MetricSnapshot TwoTemperatures(double cpu, double gpu) => new()
{
    CpuTemperature = cpu,
    GpuTemperature = gpu,
    GpuAvailable = true,
    CpuLoad = 0,
    GpuLoad = 0,
    RamLoad = 0
};
var ruleStart = start.AddHours(4);
Check(ruleEngine.Evaluate(TwoTemperatures(95, 85), ruleStart).Count == 0, "per-rule delays wait initially");
var cpuFirst = ruleEngine.Evaluate(TwoTemperatures(95, 85), ruleStart.AddSeconds(2));
Check(cpuFirst.Count == 1 && cpuFirst[0].Title == "CPU 温度过高", "shorter rule delay fires CPU first");
Check(ruleEngine.Evaluate(TwoTemperatures(95, 85), ruleStart.AddSeconds(4)).Count == 0, "longer rule delay still waiting");
var gpuSecond = ruleEngine.Evaluate(TwoTemperatures(95, 85), ruleStart.AddSeconds(8));
Check(gpuSecond.Count == 1 && gpuSecond[0].Title == "GPU 温度过高", "longer rule delay fires GPU separately");

var disabledSettings = new AppSettings
{
    CpuTempAlertEnabled = false,
    GpuTempAlertEnabled = false,
    CpuLoadAlertEnabled = false,
    GpuLoadAlertEnabled = false,
    RamLoadAlertEnabled = false,
    CpuTempThreshold = 90,
    GpuTempThreshold = 80,
    CpuLoadThreshold = 100,
    GpuLoadThreshold = 100,
    RamLoadThreshold = 100,
    CpuTempAlertDelaySeconds = 1
};
var disabledEngine = new AlertEngine(disabledSettings);
Check(disabledEngine.Evaluate(Sample(200), start.AddHours(5)).Count == 0 &&
      disabledEngine.Evaluate(Sample(200), start.AddHours(5).AddSeconds(20)).Count == 0,
    "disabled rules emit nothing");

var muteSettings = new AppSettings
{
    CpuTempThreshold = 90,
    GpuTempThreshold = 110,
    CpuLoadThreshold = 100,
    GpuLoadThreshold = 100,
    RamLoadThreshold = 100,
    GpuTempAlertEnabled = false,
    CpuLoadAlertEnabled = false,
    GpuLoadAlertEnabled = false,
    RamLoadAlertEnabled = false,
    CpuTempAlertDelaySeconds = 5,
    AlertCooldownMinutes = 0
};
var muteEngine = new AlertEngine(muteSettings);
var muteStart = start.AddHours(6);
muteEngine.Mute(TimeSpan.FromHours(1), muteStart);
Check(muteEngine.IsMuted(muteStart.AddMinutes(30)), "mute active for one hour");
Check(!muteEngine.IsMuted(muteStart.AddHours(2)), "mute expires after one hour");
Check(muteEngine.Evaluate(Sample(120), muteStart.AddMinutes(10)).Count == 0, "muted engine emits nothing");
Check(muteEngine.Evaluate(Sample(120), muteStart.AddHours(2)).Count == 0, "unmuted cycle waits for delay");
Check(muteEngine.Evaluate(Sample(120), muteStart.AddHours(2).AddSeconds(5)).Count == 1, "unmuted cycle fires when delay satisfied");

// Single-instance lock, activation signal, replacement pause/resume.
var instanceScope = "Core." + Guid.NewGuid().ToString("N");
using var firstInstance = new SingleInstanceService(instanceScope);
using var secondInstance = new SingleInstanceService(instanceScope);
using var thirdInstance = new SingleInstanceService(instanceScope);
Check(firstInstance.TryAcquire(), "single instance first acquires lock");
var secondAcquired = false;
var secondTryThread = new Thread(() => secondAcquired = secondInstance.TryAcquire());
secondTryThread.Start();
secondTryThread.Join();
Check(!secondAcquired, "single instance second cannot acquire lock from another thread");
using var activated = new ManualResetEventSlim(false);
firstInstance.StartListening(() => activated.Set());
Check(secondInstance.SignalExistingInstance(), "duplicate instance signals existing instance");
Check(activated.Wait(1500), "existing instance receives activation signal");
firstInstance.PauseForReplacement();
var replacementAcquired = false;
using var replacementAcquiredEvent = new ManualResetEventSlim(false);
using var releaseReplacement = new ManualResetEventSlim(false);
var replacementThread = new Thread(() =>
{
    replacementAcquired = secondInstance.TryAcquire(waitForRelease: true);
    replacementAcquiredEvent.Set();
    releaseReplacement.Wait();
    secondInstance.PauseForReplacement();
});
replacementThread.Start();
Check(replacementAcquiredEvent.Wait(2500) && replacementAcquired, "replacement instance acquires lock after pause");
releaseReplacement.Set();
replacementThread.Join();
firstInstance.ResumeAfterFailedReplacement();
var thirdAcquired = false;
var thirdTryThread = new Thread(() => thirdAcquired = thirdInstance.TryAcquire());
thirdTryThread.Start();
thirdTryThread.Join();
Check(!thirdAcquired, "resumed first instance reacquires lock");
activated.Reset();
Check(thirdInstance.SignalExistingInstance() && activated.Wait(1500), "resumed listener receives activation");

// Diagnostics HTML escaping and required sections.
var diagnosticHtml = DiagnosticsService.BuildHtml(
    new MetricSnapshot
    {
        CpuName = "<CPU&>",
        OsName = "TestOS",
        CpuCores = 8,
        CpuThreads = 16,
        CpuTemperature = 60,
        CpuCoreLoads = new[]
        {
            new CpuCoreMetric { CoreNumber = 1, Load = 33.3, ThreadsText = "线程 30% / 36%" }
        }
    },
    elevated: false,
    pawnIoInstalled: false,
    embeddedInstallerHashOk: true,
    appVersion: "1.1.0");
Check(diagnosticHtml.Contains("PulseDesk 传感器诊断报告", StringComparison.Ordinal) &&
      diagnosticHtml.Contains("&lt;CPU&amp;&gt;", StringComparison.Ordinal) &&
      diagnosticHtml.Contains("逐核心负载", StringComparison.Ordinal),
    "diagnostic HTML includes escaped hardware info and per-core section");
Check(diagnosticHtml.Contains("标准权限", StringComparison.Ordinal) &&
      diagnosticHtml.Contains("PawnIO", StringComparison.Ordinal),
    "diagnostic HTML includes permission and PawnIO status");

// Formatter smoke checks.
Check(SensorFormatter.FormatRate(512) == "512 B/s", "format bytes per second");
Check(SensorFormatter.FormatRate(2048) == "2 KB/s", "format kilobytes per second");
Check(SensorFormatter.FormatRate(2 * 1024 * 1024) == "2 MB/s", "format megabytes per second");
Check(!SensorFormatter.IsWarning("Voltage", "+12V", 12.1), "12V rail in range is not warning");
Check(SensorFormatter.IsWarning("Voltage", "+12V", 9.8), "12V rail out of range is warning");
Check(!SensorFormatter.IsWarning("Voltage", "Vcore", 1.15), "Vcore in range is not warning");
Check(SensorFormatter.IsWarning("Voltage", "Vcore", 1.8), "Vcore out of range is warning");
Check(PawnIoService.GetEmbeddedInstallerHash() == PawnIoService.ExpectedSha256, "embedded PawnIO installer hash matches pinned official build");
Check(PawnIoService.ExpectedSha256 == "1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032", "PawnIO pinned hash is unchanged");

// History repository: insert, read, export, cleanup and delete events.
var testRoot = Path.Combine(Path.GetTempPath(), "PulseDeskCoreTests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(testRoot);
try
{
    var dbPath = Path.Combine(testRoot, "history.db");
    var repository = new HistoryRepository(dbPath, retentionDays: 14);
    repository.Initialize();
    var now = DateTime.Now;
    for (var i = 0; i < 4; i++)
    {
        repository.InsertSample(now.AddSeconds(i), new MetricSnapshot
        {
            Timestamp = now.AddSeconds(i),
            CpuLoad = 10 + i,
            CpuTemperature = 55 + i,
            GpuLoad = 20 + i,
            GpuTemperature = 45 + i,
            GpuPower = 100 + i,
            GpuFanRpm = 1200 + i * 10,
            RamLoad = 30 + i,
            DiskActivePercent = i,
            DiskReadMBs = i * 1.5,
            DiskWriteMBs = i * 0.5,
            NetworkUpKBps = i * 2,
            NetworkDownKBps = i * 5
        });
    }
    Check(repository.CountSamples() == 4, "history inserted four samples");
    var inserted = repository.InsertEvent(new AlertEvent
    {
        Time = now,
        Severity = "警告",
        Title = "CPU 温度过高",
        Detail = "当前 95 °C，含逗号, 与\"引号\""
    });
    Check(inserted.Id > 0, "history inserted event and returned id");
    var loaded = repository.LoadRecentEvents();
    Check(loaded.Count == 1 && loaded[0].Title == "CPU 温度过高", "history loaded event");
    var sampleCsv = Path.Combine(testRoot, "samples.csv");
    var eventCsv = Path.Combine(testRoot, "events.csv");
    Check(repository.ExportSamplesCsv(sampleCsv) == 4, "history exported four samples");
    Check(repository.ExportEventsCsv(eventCsv) == 1, "history exported one event");
    Check(File.ReadAllLines(sampleCsv).Length == 5, "sample CSV has header and four rows");
    Check(File.ReadAllLines(eventCsv).Length == 2, "event CSV has header and one row");
    repository.DeleteAllEvents();
    Check(repository.LoadRecentEvents().Count == 0, "history deleted events");
}
finally
{
    try { Directory.Delete(testRoot, recursive: true); } catch { }
}

Console.WriteLine(failures.Count == 0 ? "ALL CORE TESTS PASSED" : $"FAILED: {string.Join(", ", failures)}");
return failures.Count == 0 ? 0 : 1;
