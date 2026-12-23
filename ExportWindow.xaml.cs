using System.Windows;

namespace ClaudeSessions;

/// <summary>Chooses what to export from a session, and where to.</summary>
public partial class ExportWindow : Window
{
    private readonly ExportViewModel _export;

    public ExportWindow(ExportViewModel export)
    {
        _export = export;
        DataContext = export;
        InitializeComponent();
        Loaded += (_, _) => _ = export.FindSummariserAsync();
        Closed += (_, _) => export.Close();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ThemeManager.ApplyTitleBar(this);
    }

    private async void OnCopy(object sender, RoutedEventArgs e)
    {
        if (await _export.CopyAsync()) Close();
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        var (filter, extension) = _export.IsMarkdown ? ("Markdown|*.md", ".md") : ("JSON Lines|*.jsonl", ".jsonl");
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = filter + "|All files|*.*",
            FileName = _export.SuggestedName + extension,
        };
        if (dialog.ShowDialog(this) == true && await _export.SaveAsync(dialog.FileName)) Close();
    }
}
