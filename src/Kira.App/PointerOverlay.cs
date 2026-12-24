using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace Kira.App;

/// <summary>KIRA's own visual cursor: a ring that marks where an action will land.</summary>
internal sealed class PointerOverlay : Window
{
    private readonly Ellipse _ring;
    private readonly System.Windows.Threading.DispatcherTimer _hide;

    public PointerOverlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        IsHitTestVisible = false;
        ResizeMode = ResizeMode.NoResize;
        Width = 30;
        Height = 30;
        _ring = new Ellipse
        {
            Width = 26,
            Height = 26,
            Stroke = new SolidColorBrush(Color.FromArgb(0xEE, 0x7C, 0x6B, 0xF0)),
            StrokeThickness = 2.5,
            Fill = new SolidColorBrush(Color.FromArgb(0x33, 0x7C, 0x6B, 0xF0))
        };
        Content = _ring;
        _hide = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _hide.Tick += (_, _) => { _hide.Stop(); Hide(); };
    }

    public void Flash(int screenX, int screenY)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        Left = screenX / dpi.DpiScaleX - Width / 2;
        Top = screenY / dpi.DpiScaleY - Height / 2;
        if (!IsVisible) Show();
        _hide.Stop();
        _hide.Start();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        NativeHotkeys.SetClickThrough(hwnd, true);
    }
}
