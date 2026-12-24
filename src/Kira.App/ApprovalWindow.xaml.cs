using System.Windows;
using System.Windows.Threading;
using Kira.Guard;

namespace Kira.App;

/// <summary>Local action-scoped approval prompt. A 3 s countdown defaults to No.</summary>
public partial class ApprovalWindow : Window
{
    private readonly ApprovalRequest _request;
    private readonly Action<string, bool> _resolve;
    private readonly DispatcherTimer _timer;
    private int _remaining = 3;
    private bool _answered;

    public ApprovalWindow(ApprovalRequest request, Action<string, bool> resolve)
    {
        InitializeComponent();
        _request = request;
        _resolve = resolve;
        SummaryText.Text = request.Summary;
        TargetText.Text = $"{request.Capability} → {request.Target}";
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            _remaining--;
            CountdownText.Text = $"{Math.Max(0, _remaining)} s";
            if (_remaining <= 0) Finish(false);
        };
        Loaded += (_, _) => { CountdownText.Text = $"{_remaining} s"; _timer.Start(); };
    }

    private void OnYes(object sender, RoutedEventArgs e) => Finish(true);
    private void OnNo(object sender, RoutedEventArgs e) => Finish(false);

    private void Finish(bool yes)
    {
        if (_answered) return;
        _answered = true;
        _timer.Stop();
        _resolve(_request.Id, yes);
        DialogResult = yes;
        Close();
    }
}
