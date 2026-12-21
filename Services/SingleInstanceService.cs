namespace PulseDesk.Services;

public sealed class SingleInstanceService : IDisposable
{
    private const string MutexBaseName = @"Local\PulseDesk.SingleInstance.";
    private const string ActivateEventBaseName = @"Local\PulseDesk.Activate.";

    private readonly string _mutexName;
    private readonly string _activateEventName;
    private readonly object _gate = new();
    private readonly EventWaitHandle _activateEvent;
    private readonly ManualResetEvent _stopEvent = new(false);

    private Mutex? _mutex;
    private Thread? _listenerThread;
    private Action? _onActivate;
    private bool _ownsMutex;
    private bool _disposed;

    public SingleInstanceService(string scope = "v2")
    {
        _mutexName = MutexBaseName + scope;
        _activateEventName = ActivateEventBaseName + scope;
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, _activateEventName);
    }

    public bool TryAcquire(bool waitForRelease = false)
    {
        lock (_gate)
        {
            if (_disposed)
                return false;
            if (_ownsMutex)
                return true;

            var deadline = DateTime.UtcNow.AddMilliseconds(waitForRelease ? 7000 : 0);
            while (true)
            {
                var mutex = new Mutex(false, _mutexName);
                var acquired = false;
                try
                {
                    acquired = mutex.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }

                if (acquired)
                {
                    _mutex = mutex;
                    _ownsMutex = true;
                    return true;
                }

                mutex.Dispose();
                if (DateTime.UtcNow >= deadline)
                    return false;
                Thread.Sleep(100);
            }
        }
    }

    public bool SignalExistingInstance()
    {
        try
        {
            using var signal = EventWaitHandle.OpenExisting(_activateEventName);
            return signal.Set();
        }
        catch
        {
            return false;
        }
    }

    public void StartListening(Action onActivate)
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _onActivate = onActivate;
            if (_listenerThread is { IsAlive: true })
                return;
            _stopEvent.Reset();
            _listenerThread = new Thread(ListenLoop)
            {
                IsBackground = true,
                Name = "PulseDesk.InstanceListener"
            };
            _listenerThread.Start();
        }
    }

    public void PauseForReplacement()
    {
        lock (_gate)
        {
            StopListenerCore();
            ReleaseMutexCore();
        }
    }

    public void ResumeAfterFailedReplacement()
    {
        if (!TryAcquire(waitForRelease: true))
            return;
        if (_onActivate != null)
            StartListening(_onActivate);
    }

    private void ListenLoop()
    {
        var handles = new WaitHandle[] { _activateEvent, _stopEvent };
        while (true)
        {
            int signaled;
            try
            {
                signaled = WaitHandle.WaitAny(handles);
            }
            catch
            {
                return;
            }
            if (signaled == 1)
                return;
            if (signaled == 0)
            {
                try
                {
                    _onActivate?.Invoke();
                }
                catch
                {
                    // Activation is best-effort and must not terminate the listener.
                }
            }
        }
    }

    private void StopListenerCore()
    {
        _stopEvent.Set();
        var thread = _listenerThread;
        _listenerThread = null;
        if (thread is { IsAlive: true } && thread != Thread.CurrentThread)
            thread.Join(1000);
    }

    private void ReleaseMutexCore()
    {
        if (_mutex == null)
            return;
        if (_ownsMutex)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
                // The mutex can already be abandoned during forced shutdown.
            }
        }
        _mutex.Dispose();
        _mutex = null;
        _ownsMutex = false;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            StopListenerCore();
            ReleaseMutexCore();
            _activateEvent.Dispose();
            _stopEvent.Dispose();
        }
    }
}
