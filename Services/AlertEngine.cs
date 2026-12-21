using PulseDesk.Models;

namespace PulseDesk.Services;

public sealed class AlertEngine
{
    private sealed class RuleState
    {
        public DateTime? AboveSince { get; set; }
        public DateTime? LastFired { get; set; }
        public bool Active { get; set; }
        public double Threshold { get; set; }
        public int DelaySeconds { get; set; }
        public int CooldownSeconds { get; set; }
    }

    private readonly Dictionary<string, RuleState> _states = new();
    private AppSettings _settings;
    private DateTime _mutedUntil = DateTime.MinValue;

    public AlertEngine(AppSettings settings)
    {
        _settings = settings;
    }

    public DateTime MutedUntil => _mutedUntil;

    public bool IsMuted(DateTime? nowOverride = null) =>
        (_mutedUntil != DateTime.MinValue) && (nowOverride ?? DateTime.Now) < _mutedUntil;

    public void Mute(TimeSpan duration, DateTime? now = null)
    {
        _mutedUntil = (now ?? DateTime.Now) + duration;
        _states.Clear();
    }

    public void Unmute()
    {
        _mutedUntil = DateTime.MinValue;
        _states.Clear();
    }

    public void UpdateSettings(AppSettings settings)
    {
        _settings = settings;
        _states.Clear();
    }

    public IReadOnlyList<AlertEvent> Evaluate(MetricSnapshot snapshot, DateTime? nowOverride = null)
    {
        var now = nowOverride ?? DateTime.Now;
        if (!_settings.AlertsEnabled || IsMuted(now))
        {
            _states.Clear();
            return Array.Empty<AlertEvent>();
        }

        var cooldownSeconds = Math.Max(0, _settings.AlertCooldownMinutes * 60);
        var events = new List<AlertEvent>();
        EvaluateRule(events, "cpu_temp", "CPU 温度过高", _settings.CpuTempAlertEnabled,
            snapshot.CpuTemperature, _settings.CpuTempThreshold, "°C", 5, 3,
            _settings.CpuTempAlertDelaySeconds ?? _settings.AlertDelaySeconds, cooldownSeconds, now);
        EvaluateRule(events, "gpu_temp", "GPU 温度过高", _settings.GpuTempAlertEnabled,
            snapshot.GpuTemperature, _settings.GpuTempThreshold, "°C", 5, 3,
            _settings.GpuTempAlertDelaySeconds ?? _settings.AlertDelaySeconds, cooldownSeconds, now);
        EvaluateRule(events, "cpu_load", "CPU 负载持续偏高", _settings.CpuLoadAlertEnabled,
            snapshot.CpuLoad, _settings.CpuLoadThreshold, "%", 5, 5,
            _settings.CpuLoadAlertDelaySeconds ?? _settings.AlertDelaySeconds, cooldownSeconds, now);
        EvaluateRule(events, "gpu_load", "GPU 负载持续偏高", _settings.GpuLoadAlertEnabled,
            snapshot.GpuAvailable ? snapshot.GpuLoad : null, _settings.GpuLoadThreshold, "%", 5, 5,
            _settings.GpuLoadAlertDelaySeconds ?? _settings.AlertDelaySeconds, cooldownSeconds, now);
        EvaluateRule(events, "ram_load", "内存占用过高", _settings.RamLoadAlertEnabled,
            snapshot.RamLoad, _settings.RamLoadThreshold, "%", 5, 3,
            _settings.RamLoadAlertDelaySeconds ?? _settings.AlertDelaySeconds, cooldownSeconds, now);
        return events;
    }

    private void EvaluateRule(
        List<AlertEvent> events,
        string key,
        string title,
        bool enabled,
        double? value,
        double threshold,
        string unit,
        double severeDelta,
        double hysteresis,
        int delaySeconds,
        int cooldownSeconds,
        DateTime now)
    {
        if (!enabled)
        {
            _states.Remove(key);
            return;
        }

        if (!_states.TryGetValue(key, out var state) ||
            Math.Abs(state.Threshold - threshold) > 0.001 ||
            state.DelaySeconds != delaySeconds ||
            state.CooldownSeconds != cooldownSeconds)
        {
            state = new RuleState
            {
                Threshold = threshold,
                DelaySeconds = delaySeconds,
                CooldownSeconds = cooldownSeconds
            };
            _states[key] = state;
        }

        if (!value.HasValue)
        {
            state.AboveSince = null;
            state.LastFired = null;
            state.Active = false;
            return;
        }

        var current = value.Value;
        if (state.Active)
        {
            if (current < threshold - hysteresis)
            {
                state.Active = false;
                state.AboveSince = null;
                state.LastFired = null;
                return;
            }

            if (current >= threshold &&
                cooldownSeconds > 0 &&
                state.LastFired.HasValue &&
                (now - state.LastFired.Value).TotalSeconds >= cooldownSeconds)
            {
                state.LastFired = now;
                events.Add(BuildAlert(title, current, threshold, unit, severeDelta, delaySeconds, cooldownSeconds, true, now));
            }
            return;
        }

        if (current < threshold)
        {
            state.AboveSince = null;
            state.LastFired = null;
            return;
        }

        state.AboveSince ??= now;
        if ((now - state.AboveSince.Value).TotalSeconds < delaySeconds)
            return;

        state.Active = true;
        state.LastFired = now;
        events.Add(BuildAlert(title, current, threshold, unit, severeDelta, delaySeconds, cooldownSeconds, false, now));
    }

    private static AlertEvent BuildAlert(
        string title,
        double current,
        double threshold,
        string unit,
        double severeDelta,
        int delaySeconds,
        int cooldownSeconds,
        bool repeated,
        DateTime now)
    {
        var severity = current >= threshold + severeDelta ? "严重" : "警告";
        var detail = repeated
            ? $"当前 {current:0.#} {unit}，仍高于阈值 {threshold:0.#} {unit}；持续超限，距离上次提醒约 {Math.Max(1, cooldownSeconds / 60)} 分钟"
            : $"当前 {current:0.#} {unit}，已超过阈值 {threshold:0.#} {unit} 持续 {delaySeconds} 秒";
        return new AlertEvent
        {
            Time = now,
            Severity = severity,
            Title = title,
            Detail = detail
        };
    }
}
