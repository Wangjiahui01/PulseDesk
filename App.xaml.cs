using System.IO;
using System.Windows;
using System.Windows.Threading;
using PulseDesk.Services;

namespace PulseDesk;

public partial class App : Application
{
    private SingleInstanceService? _singleInstance;
    private bool _pendingActivation;

    protected override void OnStartup(StartupEventArgs e)
    {
        TraceLog.Write("App OnStartup: begin");
        base.OnStartup(e);
        TraceLog.Write($"App OnStartup: merged dictionaries={Resources.MergedDictionaries.Count}");

        var arguments = Environment.GetCommandLineArgs();
        var isSmokeTest = arguments.Any(argument =>
            argument.Equals("--smoke-test", StringComparison.OrdinalIgnoreCase));
        var isReplacement = arguments.Any(argument =>
            argument.Equals("--replace-instance", StringComparison.OrdinalIgnoreCase));
        var scope = isSmokeTest ? $"Smoke.{Environment.ProcessId}" : "v2";
        _singleInstance = new SingleInstanceService(scope);
        if (!_singleInstance.TryAcquire(waitForRelease: isReplacement))
        {
            var signaled = _singleInstance.SignalExistingInstance();
            TraceLog.Write($"App OnStartup: duplicate instance, signaled={signaled}, replacement={isReplacement}");
            if (!isSmokeTest && !signaled)
            {
                MessageBox.Show(
                    "PulseDesk 已经在运行。请在任务栏或系统托盘中切换到现有窗口。",
                    "PulseDesk",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            Shutdown(0);
            return;
        }

        TraceLog.Write("App OnStartup: single-instance lock acquired");
        _singleInstance.StartListening(ActivateExistingInstance);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TraceLog.Write("App OnStartup: creating MainWindow");
        var window = new MainWindow();
        TraceLog.Write("App OnStartup: MainWindow created");
        MainWindow = window;
        window.Show();
        if (_pendingActivation)
        {
            _pendingActivation = false;
            window.ShowFromTray();
        }
        TraceLog.Write("App OnStartup: MainWindow shown");
    }

    private void ActivateExistingInstance()
    {
        if (Dispatcher.HasShutdownStarted)
            return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (MainWindow is PulseDesk.MainWindow window)
                window.ShowFromTray();
            else
                _pendingActivation = true;
        }));
    }

    public void PrepareForReplacement()
    {
        _singleInstance?.PauseForReplacement();
    }

    public void ResumeAfterFailedReplacement()
    {
        _singleInstance?.ResumeAfterFailedReplacement();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        (MainWindow as PulseDesk.MainWindow)?.PrepareForSystemShutdown();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        (MainWindow as PulseDesk.MainWindow)?.ShutdownResources();
        _singleInstance?.Dispose();
        _singleInstance = null;
        base.OnExit(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        TraceLog.Write($"Unhandled exception: {e.Exception}");
        var isSmokeTest = Environment.GetCommandLineArgs().Any(argument =>
            argument.Equals("--smoke-test", StringComparison.OrdinalIgnoreCase));
        var startupFailure = Current.MainWindow is not Window { IsLoaded: true };
        try
        {
            Directory.CreateDirectory(AppSettings.DataDirectory);
            File.AppendAllText(
                Path.Combine(AppSettings.DataDirectory, "errors.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {e.Exception}\r\n\r\n");
        }
        catch
        {
            // Logging must never block the fallback dialog.
        }

        if (!isSmokeTest)
        {
            MessageBox.Show(
                $"PulseDesk 遇到未处理的错误：\n{e.Exception.Message}\n\n错误详情已写入数据目录的 errors.log。",
                "PulseDesk",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        e.Handled = true;
        if (startupFailure || isSmokeTest)
            Current.Shutdown(1);
    }
}
