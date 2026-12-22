using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace ClaudeSessions;

/// <summary>Selectable, read-only text whose '+' and '-' lines are tinted as additions and removals.</summary>
public sealed class DiffView : RichTextBox
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(DiffView),
            new PropertyMetadata(null, (d, _) => ((DiffView)d).Rebuild()));

    public string? Text
    {
        get => (string?)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    private string? _shown;

    public DiffView()
    {
        IsReadOnly = true;
        BorderThickness = new Thickness(0);
        Background = Brushes.Transparent;
        Padding = new Thickness(0);
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        IsVisibleChanged += (_, _) => Rebuild();
    }

    /// <summary>Rows start collapsed and most stay that way, so nothing is laid out until it is shown.</summary>
    private void Rebuild()
    {
        if (!IsVisible || Text == _shown) return;
        _shown = Text;

        var document = new FlowDocument { PagePadding = new Thickness(0), TextAlignment = TextAlignment.Left };
        foreach (var line in (Text ?? "").Split('\n'))
        {
            var paragraph = new Paragraph(new Run(line)) { Margin = new Thickness(0) };
            if (line.StartsWith('+')) paragraph.SetResourceReference(TextElement.BackgroundProperty, "AddedBgBrush");
            if (line.StartsWith('-')) paragraph.SetResourceReference(TextElement.BackgroundProperty, "RemovedBgBrush");
            document.Blocks.Add(paragraph);
        }
        Document = document;
    }
}
