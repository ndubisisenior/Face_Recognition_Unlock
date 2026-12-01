using System.Runtime.InteropServices;

namespace FaceGuard.Services;

/// <summary>
/// Win32 helpers for turning the monitor off/on, keeping the PC awake while blacked out,
/// and detecting keyboard/mouse activity.
/// </summary>
internal static class DisplayPower
{
    private const int WM_SYSCOMMAND = 0x0112;
    private const int SC_MONITORPOWER = 0xF170;
    private const int MONITOR_OFF = 2;

    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_SYSTEM_REQUIRED = 0x00000001;
    private const uint ES_DISPLAY_REQUIRED = 0x00000002;

    private const uint INPUT_MOUSE = 0;
    private const uint MOUSEEVENTF_MOVE = 0x0001;

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        // MOUSEINPUT is the largest member of the native INPUT union, so this layout matches its size.
        public MOUSEINPUT mi;
    }

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    /// <summary>Asks Windows to power the monitor(s) down. The camera and the app keep running.</summary>
    public static void TurnMonitorOff(IntPtr anyWindowHandle)
    {
        PostMessage(anyWindowHandle, WM_SYSCOMMAND, (IntPtr)SC_MONITORPOWER, (IntPtr)MONITOR_OFF);
    }

    /// <summary>Wakes the monitor(s) by requesting the display and nudging the mouse by one pixel and back.</summary>
    public static void WakeMonitor()
    {
        SetThreadExecutionState(ES_DISPLAY_REQUIRED);
        var inputs = new[]
        {
            new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { dx = 1, dy = 0, dwFlags = MOUSEEVENTF_MOVE } },
            new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { dx = -1, dy = 0, dwFlags = MOUSEEVENTF_MOVE } }
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    /// <summary>Prevents the PC from going to sleep (the display may still turn off). Call from the UI thread.</summary>
    public static void KeepSystemAwake(bool keepAwake)
    {
        SetThreadExecutionState(keepAwake ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED : ES_CONTINUOUS);
    }

    /// <summary>Tick count (Environment.TickCount units) of the last keyboard/mouse input in this session.</summary>
    public static bool TryGetLastInputTick(out uint tick)
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        bool ok = GetLastInputInfo(ref info);
        tick = info.dwTime;
        return ok;
    }
}
