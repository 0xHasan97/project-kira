using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Forms;
using Kira.Core;
using Application = System.Windows.Application;

namespace Kira.App;

/// <summary>System tray host with Show, Run Log, and Quit.</summary>
internal sealed class TrayHost : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly Action _show;
    private readonly Action _openLog;

    public TrayHost(Action show, Action openLog)
    {
        _show = show;
        _openLog = openLog;
        Icon? icon = null;
        try
        {
            // The icon is a WPF resource; write its bytes to a temp file for NotifyIcon.
            var res = Application.GetResourceStream(new Uri("pack://application:,,,/kira-icon.ico"));
            if (res is not null)
            {
                var path = Path.Combine(Path.GetTempPath(), "kira-tray-icon.ico");
                using (var fs = File.Create(path)) res.Stream.CopyTo(fs);
                icon = new Icon(path);
            }
        }
        catch { icon = null; }

        _icon = new NotifyIcon
        {
            Icon = icon ?? SystemIcons.Application,
            Text = "KIRA — " + VersionInfo.Current,
            Visible = true
        };
        _icon.DoubleClick += (_, _) => _show();
        _icon.ContextMenuStrip = new ContextMenuStrip();
        _icon.ContextMenuStrip.Items.Add("Show KIRA", null, (_, _) => _show());
        _icon.ContextMenuStrip.Items.Add("Run Log", null, (_, _) => _openLog());
        _icon.ContextMenuStrip.Items.Add("Quit", null, (_, _) => System.Windows.Application.Current.Shutdown());
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
