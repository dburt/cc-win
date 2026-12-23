using System.IO;
using System.Text;

namespace ClaudeSessions;

/// <summary>What to export from one session, as it was when the dialog opened.</summary>
public sealed class ExportViewModel : Observable
{
    private readonly SessionVM _session;
    private readonly IReadOnlyList<TimelineItem> _items;
    private readonly List<Turn> _turns;
    private readonly CancellationTokenSource _closed = new();
    private ExportOptions _options = AppSettings.Current.Export;
    private Summariser? _summariser;
    private Dictionary<AssistantItem, string>? _summaries;
    private bool _searched, _busy;
    private string _error = "";

    public ExportViewModel(SessionVM session, IReadOnlyList<TimelineItem> items)
    {
        _session = session;
        _items = items;
        _turns = SessionExport.Turns(items);
    }

    public string Title => _session.Title;
    public ExportFormat Format { get => _options.Format; set => Choose(_options with { Format = value }); }
    public ResponseDetail Responses { get => _options.Responses; set => Choose(_options with { Responses = value }); }
    public ToolDetail Tools { get => _options.Tools; set => Choose(_options with { Tools = value }); }
    public bool Thinking { get => _options.Thinking; set => Choose(_options with { Thinking = value }); }

    public bool IsMarkdown => Format == ExportFormat.Markdown;
    private bool IsSummarised => IsMarkdown && Responses == ResponseDetail.Summarised;
    public bool CanSummarise => _summariser is not null;
    public bool CanSave => !IsBusy && (!IsSummarised || CanSummarise);
    public bool CanCopy => CanSave && IsMarkdown;

    public bool IsBusy { get => _busy; private set { if (Set(ref _busy, value)) RaiseState(); } }
    public string Error { get => _error; private set => Set(ref _error, value); }
    /// <summary>What was exported, once something has been.</summary>
    public string? Outcome { get; private set; }

    public string SummariserNote =>
        _summariser is { } s ? $"AI summaries send your prompts and the responses to {s.Label}, on {(s.Distro is null ? "Windows" : "WSL: " + s.Distro)}."
        : _searched ? "AI summaries need claude or llm, on Windows or in WSL."
        : "Looking for claude or llm, for AI summaries…";

    public string Summary
    {
        get
        {
            if (IsBusy && IsSummarised) return $"Summarising {Count(_turns.Count(Summariser.NeedsSummary), "response")}…";
            if (!IsMarkdown) return $"The transcript as recorded, {_session.SizeText}, without subagents' own transcripts";
            var prompts = Count(_items.OfType<UserItem>().Count(), "prompt");
            if (IsSummarised && _summaries is null)
                return $"{prompts} · {Count(_turns.Count(Summariser.NeedsSummary), "response")} to summarise";
            return $"{prompts} · {ClaudeSessions.Format.Bytes(Encoding.UTF8.GetByteCount(Markdown()))}";
        }
    }

    public string SuggestedName
    {
        get
        {
            var name = _session.Title;
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '-');
            return name.Length > 60 ? name[..60].TrimEnd() : name;
        }
    }

    public async Task FindSummariserAsync()
    {
        _summariser = await Task.Run(() => Summariser.FindAsync(_session.Path));
        _searched = true;
        if (_summariser is null && Responses == ResponseDetail.Summarised) _options = _options with { Responses = ResponseDetail.Final };
        RaiseState();
    }

    public Task<bool> CopyAsync() => ExportAsync("Copied to the clipboard",
        async () => System.Windows.Clipboard.SetText(await RenderAsync()));

    public Task<bool> SaveAsync(string path) => ExportAsync("Exported to " + path, async () =>
    {
        if (IsMarkdown) await File.WriteAllTextAsync(path, await RenderAsync(), new UTF8Encoding(false));
        else await Task.Run(() => SessionExport.CopyTranscriptAsync(_session.Path, path));
    });

    /// <summary>Stops any summarising still under way.</summary>
    public void Close() => _closed.Cancel();

    private async Task<bool> ExportAsync(string outcome, Func<Task> export)
    {
        Error = "";
        IsBusy = true;
        try
        {
            await export();
            var missed = IsSummarised ? _turns.Count(t => Summariser.NeedsSummary(t) && !_summaries!.ContainsKey(t.Responses[^1])) : 0;
            Outcome = missed == 0 ? outcome : $"{outcome}. {Count(missed, "response")} not summarised, so given as the final message";
            AppSettings.Current.Export = _options;
            AppSettings.Current.Save();
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception e)
        {
            Error = e.Message;
            return false;
        }
        finally { IsBusy = false; }
    }

    private async Task<string> RenderAsync()
    {
        if (IsSummarised) _summaries ??= await _summariser!.SummariseAsync(_turns, _closed.Token);
        return Markdown();
    }

    private string Markdown() => SessionExport.Header(_session) + SessionExport.Markdown(_items, _options, _summaries);

    private void Choose(ExportOptions options)
    {
        if (options == _options) return;
        _options = options;
        Error = "";
        RaiseState();
    }

    private void RaiseState() => Raise("");

    private static string Count(int n, string noun) => $"{n:N0} {noun}{(n == 1 ? "" : "s")}";
}
