using System.Drawing;
using System.Windows.Forms;

namespace PulseDesk.Services;

public sealed class TrayIconService : IDisposable
{
    private NotifyIcon? _notifyIcon;
    private ContextMenuStrip? _menu;
    private Icon? _ownedIcon;
    private bool _disposed;

    public event Action? OpenRequested;
    public event Action? ExitRequested;
    public event Action? RefreshRequested;

    public void Initialize()
    {
        if (_notifyIcon != null)
            return;

        Icon icon;
        try
        {
            icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? string.Empty) ?? SystemIcons.Application;
            _ownedIcon = icon;
        }
        catch
        {
            icon = SystemIcons.Application;
        }

        _menu = new ContextMenuStrip();
        var openItem = new ToolStripMenuItem("打开 PulseDesk");
        openItem.Font = new Font(openItem.Font, FontStyle.Bold);
        openItem.Click += (_, _) => OpenRequested?.Invoke();
        var refreshItem = new ToolStripMenuItem("立即刷新");
        refreshItem.Click += (_, _) => RefreshRequested?.Invoke();
        var exitItem = new ToolStripMenuItem("退出");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();
        _menu.Items.Add(openItem);
        _menu.Items.Add(refreshItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = icon,
            Text = "PulseDesk 硬件监控",
            ContextMenuStrip = _menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => OpenRequested?.Invoke();
    }

    public void UpdateTooltip(string text)
    {
        if (_notifyIcon == null)
            return;
        var safe = string.IsNullOrWhiteSpace(text) ? "PulseDesk 硬件监控" : text;
        _notifyIcon.Text = safe.Length > 63 ? safe[..63] : safe;
    }

    public void ShowBalloon(string title, string message, bool warning)
    {
        if (_notifyIcon == null)
            return;
        try
        {
            _notifyIcon.ShowBalloonTip(3500, title, message, warning ? ToolTipIcon.Warning : ToolTipIcon.Info);
        }
        catch
        {
            // Notifications can be disabled by Windows policy.
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_notifyIcon != null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _notifyIcon = null;
        }
        _menu?.Dispose();
        _ownedIcon?.Dispose();
        _menu = null;
        _ownedIcon = null;
    }
}
