using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Kira.Input;

public readonly record struct WindowInfo(IntPtr Handle, string Title, string ProcessName, int X, int Y, int Width, int Height);

/// <summary>Tells KIRA which window is in front, so actions can be fenced and audited against it.</summary>
public static class WindowFence
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    public static WindowInfo Foreground()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return new WindowInfo(IntPtr.Zero, "", "", 0, 0, 0, 0);
        var sb = new StringBuilder(256);
        GetWindowText(hwnd, sb, sb.Capacity);
        var process = "";
        try
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != 0) process = Process.GetProcessById((int)pid).ProcessName;
        }
        catch { }
        var rect = new RECT();
        GetWindowRect(hwnd, out rect);
        return new WindowInfo(hwnd, sb.ToString(), process,
            rect.Left, rect.Top, Math.Max(0, rect.Right - rect.Left), Math.Max(0, rect.Bottom - rect.Top));
    }

    public static bool IsOwnBar(WindowInfo window) =>
        window.ProcessName.Equals("KIRA", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Window-targeted input for Background mode: posts messages without moving the user's mouse.</summary>
public static class BackgroundInput
{
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private const uint WmChar = 0x0102, WmLButtonDown = 0x0201, WmLButtonUp = 0x0202,
                       WmRButtonDown = 0x0204, WmRButtonUp = 0x0205;

    public static IntPtr WindowAt(int x, int y) => WindowFromPoint(new POINT { X = x, Y = y });

    public static bool ClickAt(int x, int y, bool right = false)
    {
        var hwnd = WindowAt(x, y);
        if (hwnd == IntPtr.Zero) return false;
        var lParam = (IntPtr)((y << 16) | (x & 0xFFFF));
        var down = right ? WmRButtonDown : WmLButtonDown;
        var up = right ? WmRButtonUp : WmLButtonUp;
        return PostMessage(hwnd, down, (IntPtr)1, lParam) && PostMessage(hwnd, up, IntPtr.Zero, lParam);
    }

    public static int TypeText(IntPtr hwnd, string text)
    {
        if (hwnd == IntPtr.Zero) return 0;
        var sent = 0;
        foreach (var c in text)
            if (PostMessage(hwnd, WmChar, (IntPtr)c, (IntPtr)1)) sent++;
        return sent;
    }
}

/// <summary>Detects that the owner moved the pointer away from the intended target (user takeover).</summary>
public static class PointerGuard
{
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);

    public static (int X, int Y) Cursor() => GetCursorPos(out var p) ? (p.X, p.Y) : (0, 0);

    public static bool UserMoved(int expectedX, int expectedY, int tolerance = 12)
    {
        var (x, y) = Cursor();
        return Math.Abs(x - expectedX) > tolerance || Math.Abs(y - expectedY) > tolerance;
    }
}
