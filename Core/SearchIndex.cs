using System.Collections.Concurrent;
using System.Text;

namespace ClaudeSessions;

/// <summary>One indexed line of a transcript, positioned so the UI can scroll straight to it.</summary>
public sealed class IndexRecord
{
    public IndexRecord(int ordinal, ItemKind kind, DateTimeOffset? time, string text)
    {
        Ordinal = ordinal;
        Kind = kind;
        Time = time;
        Text = text;
    }

    /// <summary>Index into the session's full timeline — the same ordinal the transcript uses.</summary>
    public int Ordinal { get; }
    public ItemKind Kind { get; }
    public DateTimeOffset? Time { get; }
    public string Text { get; set; }
}

/// <summary>
/// A searchable projection of one session, kept in step with the file as it grows.
/// Uses the same tail reader and timeline builder as the transcript view, so record
/// ordinals line up exactly with the items the transcript renders.
/// </summary>
public sealed class SessionIndex
{
    private readonly SessionTail _tail;
    private readonly TimelineBuilder _builder;
    private readonly List<IndexRecord> _records = new();
    private readonly Dictionary<ToolItem, int> _pendingTools = new();

    public SessionIndex(string path, Agent agent)
    {
        _tail = new SessionTail(path, agent);
        _builder = new TimelineBuilder(agent);
        _builder.ToolCompleted += OnToolCompleted;
    }

    public IReadOnlyList<IndexRecord> Records => _records;
    public long Chars { get; private set; }
    public long Offset => _tail.Offset;

    /// <summary>Reads whatever has been appended since the last call. Cheap when nothing changed.</summary>
    public void Pump()
    {
        foreach (var entry in _tail.ReadNew())
            foreach (var item in _builder.Consume(entry))
            {
                var record = new IndexRecord(_records.Count, item.Kind, item.Time, TextOf(item));
                _records.Add(record);
                Chars += record.Text.Length;

                // Hold the tool briefly so its result can be folded in; dropping the reference
                // afterwards matters, because a completed tool may carry base64 screenshots.
                if (item is ToolItem { IsPending: true } tool) _pendingTools[tool] = record.Ordinal;
            }
    }

    private void OnToolCompleted(ToolItem tool)
    {
        if (!_pendingTools.TryGetValue(tool, out var ordinal)) return;
        _pendingTools.Remove(tool);

        var record = _records[ordinal];
        Chars -= record.Text.Length;
        record.Text = TextOf(tool);
        Chars += record.Text.Length;
    }

    private static string TextOf(TimelineItem item) => item switch
    {
        UserItem u => u.Text,
        AssistantItem a => a.Text,
        ThinkingItem t => t.Text,
        NoticeItem n => $"{n.Label} {n.Text}",
        ToolItem tool => $"{tool.Name} {tool.Preview}\n{tool.InputJson}\n{tool.Result}",
        _ => "",
    };
}

public sealed class SearchHit
{
    public required SessionVM Session { get; init; }
    public required int Ordinal { get; init; }
    public required ItemKind Kind { get; init; }
    public DateTimeOffset? Time { get; init; }

    // Split so the row can render the match inline without re-parsing anything.
    public required string Before { get; init; }
    public required string Match { get; init; }
    public required string After { get; init; }

    public string SessionTitle => Session.Title;
    public string ProjectName => Session.Project.Name;
    public string TimeText => Time is { } t ? t.ToLocalTime().ToString("d MMM HH:mm") : "";

    public string KindLabel => Kind switch
    {
        ItemKind.User => Session.IsSubagent ? "prompt" : "you",
        ItemKind.Assistant => Session.Agent.Speaker().ToLowerInvariant(),
        ItemKind.Thinking => "thinking",
        ItemKind.Tool => "tool",
        _ => "system",
    };
}

/// <summary>Which matches a search lists. All also covers the injected context no other group does.</summary>
public enum ResultGroup { All, You, Assistant, Tools }

/// <summary>
/// MatchedPaths covers every session containing a listed match, including ones whose hits fell
/// past the display cap — the session list uses it, so it must not be derived from Hits.
/// Counts holds the matches in every group, listed or not, indexed by <see cref="ResultGroup"/>.
/// </summary>
public sealed record SearchOutcome(
    List<SearchHit> Hits,
    int TotalMatches,
    HashSet<string> MatchedPaths,
    bool Truncated,
    int[] Counts)
{
    public int SessionsMatched => MatchedPaths.Count;
}

/// <summary>
/// Content search across every discovered session. Indexes lazily on first search and then
/// only reads the bytes each file has grown by, so repeat searches stay cheap.
/// </summary>
public sealed class SearchEngine
{
    private readonly ConcurrentDictionary<string, SessionIndex> _indexes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _searching = new();

    /// <summary>Rough ceiling on transcript text retained between searches.</summary>
    private const long CharBudget = 256_000_000;

    public const int MinQueryLength = 2;

    /// <summary>One search runs at a time: a cancelled one finishes the files it is on before the next starts.</summary>
    public SearchOutcome Search(string query, IReadOnlyList<SessionVM> sessions, int max, CancellationToken ct,
                                ResultGroup group = ResultGroup.All)
    {
        var needle = query.Trim();
        var found = new (List<SearchHit> Hits, int[] Counts)[sessions.Count];

        if (needle.Length >= MinQueryLength)
            lock (_searching)
                // Indexing is mostly waiting on the \\wsl.localhost share, so files are read in parallel.
                Parallel.For(0, sessions.Count, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
                             i => found[i] = SearchOne(sessions[i], needle, max, group));

        var counts = Enum.GetValues<ResultGroup>().Select(g => found.Sum(f => f.Counts?[(int)g] ?? 0)).ToArray();
        var total = counts[(int)group];
        return new SearchOutcome(
            found.SelectMany(f => f.Hits ?? []).Take(max).ToList(),
            total,
            sessions.Where((_, i) => found[i].Hits is { Count: > 0 }).Select(s => s.Path).ToHashSet(StringComparer.OrdinalIgnoreCase),
            total > max,
            counts);
    }

    private static ResultGroup GroupOf(ItemKind kind, bool inSubagent) => kind switch
    {
        ItemKind.User => inSubagent ? ResultGroup.Assistant : ResultGroup.You, // a subagent is prompted by its parent
        ItemKind.Assistant or ItemKind.Thinking => ResultGroup.Assistant,
        ItemKind.Tool => ResultGroup.Tools,
        _ => ResultGroup.All,
    };

    private (List<SearchHit> Hits, int[] Counts) SearchOne(SessionVM session, string needle, int max, ResultGroup listed)
    {
        var index = _indexes.GetOrAdd(session.Path, path => new SessionIndex(path, session.Agent));
        // The poll already knows each file's size; opening them all to ask again takes seconds.
        if (index.Offset != session.Length) index.Pump();

        var hits = new List<SearchHit>();
        var counts = new int[Enum.GetValues<ResultGroup>().Length];
        foreach (var record in index.Records)
        {
            var at = record.Text.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
            if (at < 0) continue;
            var group = GroupOf(record.Kind, session.IsSubagent);
            counts[(int)ResultGroup.All]++;
            if (group != ResultGroup.All) counts[(int)group]++;
            if (hits.Count < max && (listed == ResultGroup.All || listed == group)) hits.Add(Build(session, record, at, needle.Length));
        }

        // Every search visits every session, so evicting the least recently used would always
        // drop the ones wanted next. Keep the first that fit; re-read the rest.
        if (_indexes.Values.Sum(i => i.Chars) > CharBudget) Forget(session.Path);
        return (hits, counts);
    }

    /// <summary>Drops a session's index; a later search rebuilds it if the file is still there.</summary>
    public void Forget(string path) => _indexes.TryRemove(path, out _);

    private static SearchHit Build(SessionVM session, IndexRecord record, int at, int length)
    {
        const int lead = 40;
        const int trail = 86;

        var text = record.Text;
        var from = Math.Max(0, at - lead);
        var to = Math.Min(text.Length, at + length + trail);

        var before = Flatten(text[from..at]);
        var match = text.Substring(at, length);
        var after = Flatten(text[(at + length)..to]);

        return new SearchHit
        {
            Session = session,
            Ordinal = record.Ordinal,
            Kind = record.Kind,
            Time = record.Time,
            Before = (from > 0 ? "…" : "") + before,
            Match = match,
            After = after + (to < text.Length ? "…" : ""),
        };
    }

    private static string Flatten(string s)
    {
        var sb = new StringBuilder(s.Length);
        var space = false;
        foreach (var c in s)
        {
            if (char.IsWhiteSpace(c))
            {
                if (!space && sb.Length > 0) sb.Append(' ');
                space = true;
            }
            else
            {
                sb.Append(c);
                space = false;
            }
        }
        return sb.ToString();
    }
}
