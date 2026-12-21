namespace PulseDesk.Services;

public static class TraceLog
{
    private static readonly string? TraceFile = Environment.GetEnvironmentVariable("PULSEDESK_TRACE_FILE");
    private static readonly object Gate = new();

    public static void Write(string message)
    {
        if (string.IsNullOrWhiteSpace(TraceFile))
            return;
        try
        {
            lock (Gate)
                File.AppendAllText(TraceFile, $"{DateTime.Now:HH:mm:ss.fff} [{Environment.CurrentManagedThreadId}] {message}\r\n");
        }
        catch
        {
            // Diagnostics must never affect the application.
        }
    }
}
