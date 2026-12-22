using System.IO;
using System.Text;
using ZstdSharp;

namespace ClaudeSessions;

/// <summary>
/// Incremental reader over an append-only .jsonl transcript. Keeps a byte offset and an
/// unterminated-line buffer so a partially flushed record is never handed out half-parsed.
/// Codex compresses old rollouts to .jsonl.zst; those never grow, so they are read whole.
/// </summary>
public sealed class SessionTail
{
    private long _offset;
    private byte[] _pending = [];

    private readonly Agent _agent;
    private ITranscriptParser _parser;

    public SessionTail(string path, Agent agent)
    {
        Path = path;
        _agent = agent;
        _parser = agent.NewParser();
    }

    public string Path { get; }
    public long Offset => _offset;

    public void Rewind()
    {
        _offset = 0;
        _pending = [];
        _parser = _agent.NewParser();
    }

    /// <summary>
    /// Everything appended since the last call, parsed as it is enumerated so that a large file's
    /// records are never all held at once. Enumerate it fully. Never throws on a locked file.
    /// </summary>
    public IEnumerable<Entry> ReadNew()
    {
        if (ReadAppended() is not { } chunk) yield break;

        var start = 0;
        for (int end; (end = Array.IndexOf(chunk, (byte)'\n', start)) >= 0; start = end + 1)
            if (end > start && _parser.Parse(Encoding.UTF8.GetString(chunk, start, end - start)) is { } entry)
                yield return entry;

        _pending = chunk[start..];
    }

    /// <summary>The unterminated line left over from last time, plus whatever the file has grown by.</summary>
    private byte[]? ReadAppended()
    {
        try
        {
            using var fs = new FileStream(Path, FileMode.Open, FileAccess.Read,
                                          FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < _offset) Rewind();      // file was replaced or truncated
            var available = (int)(fs.Length - _offset);
            if (available <= 0) return null;

            fs.Seek(_offset, SeekOrigin.Begin);
            var chunk = new byte[_pending.Length + available];
            _pending.CopyTo(chunk, 0);
            var got = fs.ReadAtLeast(chunk.AsSpan(_pending.Length), available, throwOnEndOfStream: false);
            if (got < available) Array.Resize(ref chunk, _pending.Length + got);

            if (Path.EndsWith(".zst", StringComparison.OrdinalIgnoreCase))
            {
                using var zstd = new Decompressor();
                chunk = zstd.Unwrap(chunk).ToArray();
            }
            _offset += got;
            return chunk;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ZstdException) { return null; }
    }
}

/// <summary>Rolling summary of a session, updated one entry at a time as the file grows.</summary>
public sealed class SessionDigest
{
    private readonly Dictionary<(DateOnly Day, string Model), Spend> _spends = new();
    private readonly HashSet<string> _countedMessages = new(StringComparer.Ordinal);

    public string? CustomTitle, AiTitle, StartCwd, Cwd, GitBranch, Version, Model, LastPrompt, FirstPrompt, Effort;
    public DateTimeOffset? FirstSeen, LastSeen;
    public int UserTurns, AssistantTurns, ToolCalls, Records, Errors;
    public Usage Usage { get; } = new();

    /// <summary>List-price estimate, or null once any request used a model with no known price.</summary>
    public double? CostUsd { get; private set; } = 0;
    public HashSet<string> Tools { get; } = new(StringComparer.Ordinal);

    public string DisplayTitle =>
        !string.IsNullOrWhiteSpace(CustomTitle) ? CustomTitle! :
        !string.IsNullOrWhiteSpace(AiTitle) ? AiTitle! :
        !string.IsNullOrWhiteSpace(FirstPrompt) ? Trim(FirstPrompt!, 90) :
        !string.IsNullOrWhiteSpace(LastPrompt) ? Trim(LastPrompt!, 90) :
        "(empty session)";

    public void Apply(Entry e)
    {
        Records++;

        if (e.Timestamp is { } t)
        {
            FirstSeen ??= t;
            if (LastSeen is null || t > LastSeen) LastSeen = t;
        }

        if (!string.IsNullOrEmpty(e.Cwd))
        {
            StartCwd ??= e.Cwd;
            Cwd = e.Cwd;
        }
        if (!string.IsNullOrEmpty(e.GitBranch)) GitBranch = e.GitBranch;
        if (!string.IsNullOrEmpty(e.Version)) Version = e.Version;
        if (!string.IsNullOrEmpty(e.Effort)) Effort = e.Effort;

        switch (e.Type)
        {
            case "ai-title":
                if (!string.IsNullOrWhiteSpace(e.Title)) AiTitle = e.Title;
                return;

            case "custom-title":
                if (!string.IsNullOrWhiteSpace(e.Title)) CustomTitle = e.Title;
                return;

            case "last-prompt":
                if (!string.IsNullOrWhiteSpace(e.LastPrompt)) LastPrompt = e.LastPrompt;
                return;

            case "turn-context":
                Model = e.Model;
                return;

            case "user":
                if (!TranscriptRules.IsNoise(e))
                {
                    UserTurns++;
                    if (FirstPrompt is null)
                    {
                        var text = e.Blocks.FirstOrDefault(b => b.Kind == "text")?.Text;
                        if (!string.IsNullOrWhiteSpace(text)) FirstPrompt = text;
                    }
                }
                return;

            case "assistant":
                if (e.IsApiError) Errors++;
                if (!string.IsNullOrEmpty(e.Model) && e.Model != "<synthetic>") Model = e.Model;

                // One response is written as a record per content block, each repeating its usage.
                if (e.MessageId is null || _countedMessages.Add(e.MessageId))
                {
                    if (e.MessageId is not null || e.Blocks.Any(b => b.Kind == "text")) AssistantTurns++;
                    if (e.Usage is { Total: > 0 } u)
                    {
                        Usage.Add(u);
                        var cost = ModelPricing.CostUsd(e.Model, u);
                        CostUsd += cost;
                        AddSpend(e, u.Total, cost);
                    }
                }

                foreach (var b in e.Blocks)
                    if (b.Kind == "tool_use")
                    {
                        ToolCalls++;
                        if (b.ToolName is { } n) Tools.Add(n);
                    }
                return;
        }
    }

    private void AddSpend(Entry e, long tokens, double? cost)
    {
        var day = DateOnly.FromDateTime((e.Timestamp ?? LastSeen ?? default).LocalDateTime);
        var model = e.Model ?? "unknown";
        lock (_spends)
        {
            var sofar = _spends.GetValueOrDefault((day, model)) ?? new Spend(day, model, 0, 0);
            _spends[(day, model)] = sofar with { Tokens = sofar.Tokens + tokens, CostUsd = sofar.CostUsd + cost };
        }
    }

    /// <summary>A copy, because records are applied on another thread.</summary>
    public List<Spend> Spends()
    {
        lock (_spends) return _spends.Values.ToList();
    }

    private static string Trim(string s, int max)
    {
        s = s.Replace('\n', ' ').Replace('\r', ' ').Trim();
        while (s.Contains("  ")) s = s.Replace("  ", " ");
        return s.Length <= max ? s : s[..max] + "…";
    }
}

public static class TranscriptRules
{
    /// <summary>
    /// User records that are plumbing rather than something the person typed: tool results,
    /// injected reminders, and the harness's own meta turns.
    /// </summary>
    public static bool IsNoise(Entry e)
    {
        if (e.IsMeta || e.IsCompactSummary) return true;
        if (e.Origin is not (null or "human")) return true;
        if (e.Blocks.Count == 0) return true;
        if (e.Blocks.All(b => b.Kind == "tool_result")) return true;

        var text = e.Blocks.FirstOrDefault(b => b.Kind == "text")?.Text?.TrimStart();
        if (text is null) return false;

        return NoisePrefixes.Any(p => text.StartsWith(p, StringComparison.Ordinal));
    }

    private static readonly string[] NoisePrefixes =
    {
        "<system-reminder>", "Caveat:", "<local-command-", "<task-notification>",
        "<bash-stdout>", "<bash-stderr>", "<artifact-content-auth", "[Request interrupted",
    };
}
