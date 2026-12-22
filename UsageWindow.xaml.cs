using System.Windows;

namespace ClaudeSessions;

/// <summary>Estimated spending across every session, added up when a period is chosen.</summary>
public partial class UsageWindow : Window
{
    private readonly Func<int?, UsageReport> _report;

    /// <param name="report">Builds the totals for the last so many days, or for all time.</param>
    public UsageWindow(Func<int?, UsageReport> report)
    {
        _report = report;
        InitializeComponent();
        DefaultPeriod.IsChecked = true;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ThemeManager.ApplyTitleBar(this);
    }

    private void OnPeriod(object sender, RoutedEventArgs e)
        => DataContext = _report(((FrameworkElement)sender).Tag is string days ? int.Parse(days) : null);
}
