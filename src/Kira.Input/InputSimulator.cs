using System.Runtime.InteropServices;

namespace Kira.Input;

/// <summary>
/// Synthetic mouse/keyboard via SendInput. Tracks held keys and buttons so an emergency stop
/// can release them. Unicode text uses KEYEVENTF_UNICODE so it is layout independent.
/// </summary>
public static class InputSimulator
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    private const uint MouseLeftDown = 0x0002, MouseLeftUp = 0x0004,
                       MouseRightDown = 0x0008, MouseRightUp = 0x0010,
                       InputMouse = 0, InputKeyboard = 1,
                       KeyUpFlag = 0x0002, Unicode = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion u; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    private static readonly object HoldLock = new();
    private static readonly HashSet<ushort> HeldKeys = new();
    private static bool _leftDown, _rightDown;

    public static void MoveTo(int x, int y)
    {
        lock (HoldLock) SetCursorPos(x, y);
    }

    public static void Click(int x, int y, bool right = false)
    {
        MoveTo(x, y);
        var down = right ? MouseRightDown : MouseLeftDown;
        var up = right ? MouseRightUp : MouseLeftUp;
        lock (HoldLock)
        {
            if (right) _rightDown = true; else _leftDown = true;
            SendInput(1, [Mouse(down)], Size);
            if (right) _rightDown = false; else _leftDown = false;
            SendInput(1, [Mouse(up)], Size);
        }
    }

    public static void Type(string text)
    {
        foreach (var c in text)
        {
            // KEYEVENTF_UNICODE: scan code carries the UTF-16 code unit; layout independent.
            var down = new INPUT { type = InputKeyboard, u = { ki = { wVk = 0, wScan = c, dwFlags = Unicode } } };
            var up = new INPUT { type = InputKeyboard, u = { ki = { wVk = 0, wScan = c, dwFlags = Unicode | KeyUpFlag } } };
            SendInput(1, [down], Size);
            SendInput(1, [up], Size);
        }
    }

    public static void KeyDown(ushort vk)
    {
        lock (HoldLock)
        {
            HeldKeys.Add(vk);
            SendInput(1, [new INPUT { type = InputKeyboard, u = { ki = { wVk = vk } } }], Size);
        }
    }

    public static void KeyUp(ushort vk)
    {
        lock (HoldLock)
        {
            HeldKeys.Remove(vk);
            SendInput(1, [new INPUT { type = InputKeyboard, u = { ki = { wVk = vk, dwFlags = KeyUpFlag } } }], Size);
        }
    }

    public static void PressKey(ushort vk)
    {
        KeyDown(vk);
        KeyUp(vk);
    }

    /// <summary>Modifier held across one key press (for example Ctrl+T).</summary>
    public static void PressCombo(ushort modifier, ushort key)
    {
        KeyDown(modifier);
        PressKey(key);
        KeyUp(modifier);
    }

    /// <summary>Releases every key and mouse button that this process is holding.</summary>
    public static void ReleaseAll()
    {
        ushort[] keys;
        bool left, right;
        lock (HoldLock)
        {
            keys = HeldKeys.ToArray();
            HeldKeys.Clear();
            left = _leftDown; right = _rightDown;
            _leftDown = false; _rightDown = false;
        }
        foreach (var k in keys)
            SendInput(1, [new INPUT { type = InputKeyboard, u = { ki = { wVk = k, dwFlags = KeyUpFlag } } }], Size);
        var ups = new List<INPUT>();
        if (left) ups.Add(Mouse(MouseLeftUp));
        if (right) ups.Add(Mouse(MouseRightUp));
        if (ups.Count > 0) SendInput((uint)ups.Count, ups.ToArray(), Size);
    }

    /// <summary>Returns false instead of throwing when the desktop is unavailable.</summary>
    public static bool ReleaseAllSafe()
    {
        try { ReleaseAll(); return true; } catch { return false; }
    }

    private static INPUT Mouse(uint flags) => new()
    {
        type = InputMouse,
        u = { mi = { dx = 0, dy = 0, dwFlags = flags } }
    };

    private static int Size => Marshal.SizeOf<INPUT>();
}
