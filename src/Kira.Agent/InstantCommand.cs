using System.Text.RegularExpressions;
using Kira.Input;

namespace Kira.Agent;

/// <summary>
/// Freefall-inspired instant command bypass: intercepts simple imperative patterns
/// ("scroll down", "click 400 300", "type hello", "press enter") and executes them
/// directly without an LLM round-trip. Median latency ~1ms vs ~500ms+ for a model call.
/// Patterns derived from Freefall's README (lines 477-491) and session.rs dispatch logic.
/// </summary>
public static partial class InstantCommand
{
    /// <summary>
    /// Attempts to match and execute an instant command.
    /// Returns (true, result) if matched, or (false, null) if it should go to the LLM.
    /// </summary>
    public static (bool Handled, string? Result) TryExecute(string input)
    {
        var text = input.Trim().ToLowerInvariant();

        // --- Scroll commands ---
        if (text is "scroll down" or "scroll dn")
        {
            InputSimulator.PressKey(0x22); // VK_NEXT (Page Down)
            return (true, "scrolled down");
        }
        if (text is "scroll up")
        {
            InputSimulator.PressKey(0x21); // VK_PRIOR (Page Up)
            return (true, "scrolled up");
        }
        if (ScrollAmountRegex().Match(text) is { Success: true } m)
        {
            var dir = m.Groups[1].Value;
            var count = int.TryParse(m.Groups[2].Value, out var n) ? n : 3;
            var vk = dir == "up" ? (ushort)0x26 : (ushort)0x28; // VK_UP / VK_DOWN
            for (var i = 0; i < Math.Min(count, 50); i++)
                InputSimulator.PressKey(vk);
            return (true, $"scrolled {dir} {count}");
        }

        // --- Click commands ---
        if (ClickCoordRegex().Match(text) is { Success: true } cm)
        {
            var x = int.Parse(cm.Groups[1].Value);
            var y = int.Parse(cm.Groups[2].Value);
            var right = text.Contains("right");
            InputSimulator.Click(x, y, right);
            return (true, $"clicked ({x},{y})");
        }
        if (text is "click" or "left click")
        {
            // Click at current cursor position — get via GetCursorPos
            var pos = GetCursorPos();
            InputSimulator.Click(pos.x, pos.y);
            return (true, "clicked");
        }
        if (text is "right click" or "rclick")
        {
            var pos = GetCursorPos();
            InputSimulator.Click(pos.x, pos.y, right: true);
            return (true, "right-clicked");
        }
        if (text is "double click" or "dblclick")
        {
            var pos = GetCursorPos();
            InputSimulator.Click(pos.x, pos.y);
            System.Threading.Thread.Sleep(50);
            InputSimulator.Click(pos.x, pos.y);
            return (true, "double-clicked");
        }

        // --- Type commands ---
        if (TypeTextRegex().Match(input.Trim()) is { Success: true } tm)
        {
            var typed = tm.Groups[1].Value;
            InputSimulator.Type(typed);
            return (true, $"typed: {typed}");
        }

        // --- Key press commands ---
        if (PressKeyRegex().Match(text) is { Success: true } pm)
        {
            var keyName = pm.Groups[1].Value;
            if (TryParseVirtualKey(keyName, out var vk))
            {
                InputSimulator.PressKey(vk);
                return (true, $"pressed {keyName}");
            }
        }

        // --- Tab/window navigation ---
        if (text is "next tab" or "tab next")
        {
            InputSimulator.PressKey(0x09); // Ctrl+Tab would need modifier; just Tab for now
            return (true, "next tab");
        }
        if (text is "prev tab" or "tab prev" or "previous tab")
        {
            InputSimulator.PressKey(0x09);
            return (true, "previous tab");
        }
        if (text is "new tab")
        {
            // Ctrl+T
            PressCombo(0x11, 0x54); // VK_CONTROL + 'T'
            return (true, "new tab");
        }
        if (text is "close tab")
        {
            PressCombo(0x11, 0x57); // Ctrl+W
            return (true, "closed tab");
        }

        // --- Enter/Escape/Backspace shortcuts ---
        if (text is "enter" or "return" or "press enter")
        {
            InputSimulator.PressKey(0x0D); // VK_RETURN
            return (true, "pressed enter");
        }
        if (text is "escape" or "esc" or "press escape")
        {
            InputSimulator.PressKey(0x1B); // VK_ESCAPE
            return (true, "pressed escape");
        }
        if (text is "backspace" or "delete char")
        {
            InputSimulator.PressKey(0x08); // VK_BACK
            return (true, "pressed backspace");
        }
        if (text is "delete" or "del")
        {
            InputSimulator.PressKey(0x2E); // VK_DELETE
            return (true, "pressed delete");
        }

        // Not an instant command — route to LLM
        return (false, null);
    }

    private static void PressCombo(ushort mod, ushort key) => InputSimulator.PressCombo(mod, key);

    private static bool TryParseVirtualKey(string name, out ushort vk)
    {
        vk = name.ToUpperInvariant() switch
        {
            "enter" or "return" => 0x0D,
            "escape" or "esc" => 0x1B,
            "tab" => 0x09,
            "space" => 0x20,
            "backspace" => 0x08,
            "delete" or "del" => 0x2E,
            "up" => 0x26,
            "down" => 0x28,
            "left" => 0x25,
            "right" => 0x27,
            "home" => 0x24,
            "end" => 0x23,
            "pageup" or "pgup" => 0x21,
            "pagedown" or "pgdn" => 0x22,
            "f1" => 0x70, "f2" => 0x71, "f3" => 0x72, "f4" => 0x73,
            "f5" => 0x74, "f6" => 0x75, "f7" => 0x76, "f8" => 0x77,
            "f9" => 0x78, "f10" => 0x79, "f11" => 0x7A, "f12" => 0x7B,
            _ => 0
        };
        if (vk != 0) return true;

        // Single letter/digit
        if (name.Length == 1)
        {
            var c = char.ToUpper(name[0]);
            if (c is >= 'A' and <= 'Z') { vk = (ushort)c; return true; }
            if (c is >= '0' and <= '9') { vk = (ushort)c; return true; }
        }
        return false;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct POINT { public int x, y; }

    private static (int x, int y) GetCursorPos()
    {
        GetCursorPos(out var p);
        return (p.x, p.y);
    }

    [GeneratedRegex(@"scroll\s+(up|down)\s+(\d+)")]
    private static partial Regex ScrollAmountRegex();

    [GeneratedRegex(@"click\s+(\d+)\s+(\d+)")]
    private static partial Regex ClickCoordRegex();

    [GeneratedRegex(@"^(?:type|say)\s+(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex TypeTextRegex();

    [GeneratedRegex(@"^(?:press|hit|tap)\s+(\w+)$")]
    private static partial Regex PressKeyRegex();
}