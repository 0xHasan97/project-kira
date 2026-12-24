using System.Windows.Automation;

namespace Kira.Input;

/// <summary>One visible UI Automation element with its clickable centre point in screen pixels.</summary>
public readonly record struct UiaElement(int Index, string Label, string Kind, int X, int Y, int Width, int Height);

/// <summary>
/// Opensky-style element discovery: UI Automation first (by control name), so numbered badges
/// point at real controls instead of guessed coordinates.
/// </summary>
public static class UiaScanner
{
    public static IReadOnlyList<UiaElement> Enumerate(int max = 20)
    {
        var results = new List<UiaElement>();
        try
        {
            var root = AutomationElement.RootElement;
            var cond = new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
            var all = root.FindAll(TreeScope.Descendants, cond);
            var index = 0;
            for (var n = 0; n < all.Count && results.Count < max; n++)
            {
                try
                {
                    var el = all[n];
                    if (el.Current.IsOffscreen) continue;
                    var rect = el.Current.BoundingRectangle;
                    if (rect.IsEmpty || rect.Width < 2 || rect.Height < 2) continue;
                    var name = el.Current.Name;
                    var kind = el.Current.ControlType.ProgrammaticName.Replace("ControlType.", "");
                    var label = string.IsNullOrWhiteSpace(name) ? kind : name.Trim();
                    if (label.Length > 40) label = label[..40] + "…";
                    results.Add(new UiaElement(++index, label, kind,
                        (int)(rect.Left + rect.Width / 2), (int)(rect.Top + rect.Height / 2),
                        (int)rect.Width, (int)rect.Height));
                }
                catch { /* element vanished mid-walk */ }
            }
        }
        catch { /* UIA unavailable on this session */ }
        return results;
    }

    /// <summary>Finds the first element whose name contains the text (case-insensitive).</summary>
    public static UiaElement? FindByName(string text, int max = 80)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return Enumerate(max).Cast<UiaElement?>().FirstOrDefault(e =>
            e is { } el && el.Label.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>Maps between screen pixels and the normalised [0..1000] coordinate space.</summary>
public static class ScreenCoords
{
    public static (int X, int Y) FromNormalized(int nx, int ny, int screenWidth, int screenHeight) =>
        ((int)Math.Round(Math.Clamp(nx, 0, 1000) / 1000.0 * Math.Max(0, screenWidth - 1)),
         (int)Math.Round(Math.Clamp(ny, 0, 1000) / 1000.0 * Math.Max(0, screenHeight - 1)));

    public static (int Nx, int Ny) ToNormalized(int x, int y, int screenWidth, int screenHeight) =>
        (screenWidth <= 1 ? 0 : (int)Math.Round(Math.Clamp(x, 0, screenWidth - 1) / (double)(screenWidth - 1) * 1000),
         screenHeight <= 1 ? 0 : (int)Math.Round(Math.Clamp(y, 0, screenHeight - 1) / (double)(screenHeight - 1) * 1000));
}
