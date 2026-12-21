using System.Runtime.InteropServices;

namespace PulseDesk.Services;

public static class AlertSound
{
    [DllImport("user32.dll")]
    private static extern bool MessageBeep(uint type);

    public static void Play(bool severe)
    {
        try
        {
            _ = MessageBeep(severe ? 0x10u : 0x30u);
        }
        catch
        {
            // Sound feedback must never interrupt monitoring.
        }
    }
}
