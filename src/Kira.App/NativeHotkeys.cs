using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Kira.App;

/// <summary>Dedicated emergency-stop hotkey thread and native window helpers.</summary>
internal static class NativeHotkeys
{
    private const int VK_CONTROL = 0x11, VK_MENU = 0x12, VK_END = 0x23, VK_F12 = 0x7B, VK_ESCAPE = 0x1B;

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);

    /// <summary>Ctrl+Alt+End, F12, or a double press of Esc within one second calls onEmergencyStop.</summary>
    public static void Watch(Action onEmergencyStop, CancellationToken ct)
    {
        var thread = new Thread(() =>
        {
            var escWasDown = false;
            var escPresses = 0;
            var sw = Stopwatch.StartNew();
            while (!ct.IsCancellationRequested)
            {
                var ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
                var alt = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
                var end = (GetAsyncKeyState(VK_END) & 0x8000) != 0;
                var f12 = (GetAsyncKeyState(VK_F12) & 0x8000) != 0;
                var esc = (GetAsyncKeyState(VK_ESCAPE) & 0x8000) != 0;

                var fire = (ctrl && alt && end) || f12;
                if (esc && !escWasDown)
                {
                    if (sw.ElapsedMilliseconds > 1000) escPresses = 0;
                    escPresses++;
                    sw.Restart();
                    if (escPresses >= 2) { fire = true; escPresses = 0; }
                }
                escWasDown = esc;

                if (fire)
                {
                    onEmergencyStop();
                    Thread.Sleep(600); // debounce held key
                    escPresses = 0;
                }
                Thread.Sleep(40);
            }
        }) { IsBackground = true, Name = "KIRA-EmergencyStop" };
        thread.Start();
    }

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    public static void SetClickThrough(IntPtr hwnd, bool transparent)
    {
        var style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        style = transparent ? style | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE
                            : style & ~(WS_EX_TRANSPARENT | WS_EX_NOACTIVATE);
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(style));
    }

    [DllImport("dwmapi.dll", PreserveSig = false)]
    private static extern void DwmEnableBlurBehindWindow(IntPtr hWnd, ref DwmBlurBehind blur);

    [StructLayout(LayoutKind.Sequential)]
    private struct DwmBlurBehind
    {
        public uint dwFlags;
        public bool fEnable;
        public IntPtr hRgnBlur;
        public bool fTransitionOnMaximized;
    }

    /// <summary>Enables real per-pixel DWM blur behind the glass bar; returns false if unavailable.</summary>
    public static bool TryEnableGlassBlur(IntPtr hwnd)
    {
        try
        {
            var b = new DwmBlurBehind { dwFlags = 1, fEnable = true };
            DwmEnableBlurBehindWindow(hwnd, ref b);
            return true;
        }
        catch { return false; }
    }
}
