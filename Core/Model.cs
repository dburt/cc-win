using System.Text;
using System.Text.Json;
using static ClaudeSessions.Json;

namespace ClaudeSessions;

/// <summary>One content block inside a message (text / thinking / tool_use / tool_result).</summary>
public sealed class ContentBlock
{
    public string Kind = "";
    public string? Text;
    public string? ToolName;
    public string? ToolUseId;
    public ToolInput Input;

    /// <summary>Identifies the subagent this call starts, if it starts one.</summary>
    public string? SpawnKey;

    /// <summary>Kept only for a tool that is parsed into a rendering of its own.</summary>
    public string? InputJson;
    public string? InputPreview;
    public bool IsError;
    public List<string> Images = new();
}

public sealed class Usage
{
    /// <summary>CacheCreate1h is the part of CacheCreate written with the dearer one-hour lifetime.</summary>
    public long Input, Output, CacheCreate, CacheCreate1h, CacheRead;
    public bool IsFast;
    public long Total => Input + Output + CacheCreate + CacheRead;

    public void Add(Usage o)
    {
        Input += o.Input; Output += o.Output;
        CacheCreate += o.CacheCreate; CacheCreate1h += o.CacheCreate1h; CacheRead += o.CacheRead;
    }
}

/// <summary>A single parsed line of a session .jsonl transcript.</summary>
public sealed class Entry
{
    public string Type = "";
    public string? Uuid, ParentUuid, SessionId, Cwd, GitBranch, Version;
    public string? Model, Role, Subtype, Effort, Slug, Title, LastPrompt, ErrorCode;

    /// <summary>Id of the API response this came from. One response is split over several records.</summary>
    public string? MessageId;

    /// <summary>Who a user-role record is really from: "human", "peer", "task-notification"…</summary>
    public string? Origin;
    public DateTimeOffset? Timestamp;
    public bool IsSidechain, IsMeta, IsApiError, IsCompactSummary;
    public int? DurationMs;
    public Usage? Usage;
    public List<ContentBlock> Blocks = new();

    public bool IsConversational => Type is "user" or "assistant";
}

public static class EntryParser
{
    /// <summary>
    /// The record types the app uses. Everything else is Claude Code's own bookkeeping, some of it
    /// (api-request-blob) a second copy of the conversation, so its content is never built.
    /// </summary>
    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        "user", "assistant", "system", "ai-title", "custom-title", "last-prompt",
    };

    public static Entry? Parse(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            return FromRoot(doc.RootElement);
        }
        catch (JsonException)
        {
            return null; // torn / partial line — the tailer will re-read it once complete
        }
    }

    private static Entry FromRoot(JsonElement r)
    {
        var type = Str(r, "type") ?? "";
        var queued = type == "attachment" ? QueuedMessage(r) : null;
        if (queued is null && !Known.Contains(type)) return new Entry { Type = type };

        var e = new Entry
        {
            Type = queued is null ? type : "user",
            Uuid = Str(r, "uuid"),
            ParentUuid = Str(r, "parentUuid"),
            SessionId = Str(r, "sessionId") ?? Str(r, "session_id"),
            Cwd = Str(r, "cwd"),
            GitBranch = Str(r, "gitBranch"),
            Version = Str(r, "version"),
            Subtype = Str(r, "subtype"),
            Effort = Str(r, "effort"),
            Slug = Str(r, "slug"),
            Title = Str(r, "customTitle") ?? Str(r, "aiTitle"),
            LastPrompt = Str(r, "lastPrompt"),
            ErrorCode = Str(r, "error"),
            IsSidechain = Bool(r, "isSidechain"),
            IsMeta = Bool(r, "isMeta"),
            IsApiError = Bool(r, "isApiErrorMessage"),
            IsCompactSummary = Bool(r, "isCompactSummary"),
            Origin = OriginOf(r),
        };

        if (r.TryGetProperty("timestamp", out var ts) && ts.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(ts.GetString(), out var when))
            e.Timestamp = when;

        if (r.TryGetProperty("durationMs", out var dm) && dm.TryGetInt32(out var ms))
            e.DurationMs = ms;

        // system-level notices carry their text at the top level
        if (r.TryGetProperty("content", out var topContent) && topContent.ValueKind == JsonValueKind.String)
            e.Blocks.Add(new ContentBlock { Kind = "text", Text = topContent.GetString() });

        if (queued is { } q)
        {
            e.IsMeta = Bool(q, "isMeta");
            e.Origin = OriginOf(q);
            if (q.TryGetProperty("prompt", out var prompt)) ReadContent(prompt, e.Blocks);
        }

        if (r.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.Object)
        {
            e.MessageId = Str(m, "id");
            e.Role = Str(m, "role");
            e.Model = Str(m, "model");
            if (m.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object)
                e.Usage = ReadUsage(u);

            if (m.TryGetProperty("content", out var c)) ReadContent(c, e.Blocks);
        }

        if (e.Type == "user")
            foreach (var b in e.Blocks)
                if (b.Kind == "text") b.Text = AsTyped(b.Text);

        return e;
    }

    /// <summary>
    /// A message sent while Claude was mid-turn is never written as a user record — only as a
    /// queued_command attachment. Returns that attachment, or null for any other kind.
    /// </summary>
    private static JsonElement? QueuedMessage(JsonElement r)
        => Obj(r, "attachment") is { } a && Str(a, "type") == "queued_command" ? a : null;

    private static string? OriginOf(JsonElement o)
        => Obj(o, "origin") is { } origin ? Str(origin, "kind") : null;

    private static void ReadContent(JsonElement c, List<ContentBlock> into)
    {
        if (c.ValueKind == JsonValueKind.String)
            into.Add(new ContentBlock { Kind = "text", Text = c.GetString() });
        else if (c.ValueKind == JsonValueKind.Array)
            foreach (var p in c.EnumerateArray())
                if (ReadBlock(p) is { } b) into.Add(b);
    }

    /// <summary>Slash commands and "!" shell lines are stored as markup; turn them back into what was typed.</summary>
    private static string? AsTyped(string? text)
    {
        if (text is null) return null;
        var t = text.AsSpan().TrimStart();
        if (t.StartsWith("<command-name>") || t.StartsWith("<command-message>"))
            return $"{Tag(text, "command-name")} {Tag(text, "command-args")}".Trim();
        if (t.StartsWith("<bash-input>"))
            return "! " + Tag(text, "bash-input");
        return text;
    }

    private static string Tag(string text, string name)
    {
        var from = text.IndexOf($"<{name}>", StringComparison.Ordinal);
        if (from < 0) return "";
        from += name.Length + 2;
        var to = text.IndexOf($"</{name}>", from, StringComparison.Ordinal);
        return (to < 0 ? text[from..] : text[from..to]).Trim();
    }

    private static Usage ReadUsage(JsonElement u) => new()
    {
        Input = Num(u, "input_tokens"),
        Output = Num(u, "output_tokens"),
        CacheCreate = Num(u, "cache_creation_input_tokens"),
        CacheCreate1h = Obj(u, "cache_creation") is { } c ? Num(c, "ephemeral_1h_input_tokens") : 0,
        CacheRead = Num(u, "cache_read_input_tokens"),
        IsFast = Str(u, "speed") == "fast",
    };

    private static ContentBlock? ReadBlock(JsonElement p)
    {
        if (p.ValueKind != JsonValueKind.Object) return null;
        var kind = Str(p, "type") ?? "";

        switch (kind)
        {
            case "text":
                return new ContentBlock { Kind = "text", Text = Str(p, "text") };

            case "thinking":
                var think = Str(p, "thinking");
                return string.IsNullOrWhiteSpace(think) ? null : new ContentBlock { Kind = "thinking", Text = think };

            case "tool_use":
                var blk = new ContentBlock
                {
                    Kind = "tool_use",
                    ToolName = Str(p, "name") ?? "tool",
                    ToolUseId = Str(p, "id"),
                    SpawnKey = Str(p, "id"),
                };
                if (p.TryGetProperty("input", out var input))
                {
                    blk.Input = ToolInput.Read(blk.ToolName, input);
                    if (blk.ToolName == FindingsReport.ToolName) blk.InputJson = Pretty(input);
                    blk.InputPreview = PreviewOf(input);
                }
                return blk;

            case "tool_result":
                var res = new ContentBlock
                {
                    Kind = "tool_result",
                    ToolUseId = Str(p, "tool_use_id"),
                    IsError = Bool(p, "is_error"),
                };
                if (p.TryGetProperty("content", out var rc))
                    res.Text = FlattenResult(rc, res.Images);
                return res;

            case "image":
                var img = new ContentBlock { Kind = "image" };
                if (TryImage(p, out var data)) img.Images.Add(data);
                return img;

            default:
                return new ContentBlock { Kind = kind, Text = Pretty(p) };
        }
    }

    /// <summary>tool_result content is either a plain string or an array of typed parts.</summary>
    internal static string FlattenResult(JsonElement rc, List<string> images)
    {
        if (rc.ValueKind == JsonValueKind.String) return rc.GetString() ?? "";
        if (rc.ValueKind != JsonValueKind.Array) return Pretty(rc);

        var sb = new StringBuilder();
        foreach (var part in rc.EnumerateArray())
        {
            if (part.ValueKind != JsonValueKind.Object) { sb.AppendLine(part.ToString()); continue; }
            switch (Str(part, "type"))
            {
                case "text" or "input_text":
                    sb.AppendLine(Str(part, "text"));
                    break;
                case "input_image" when Str(part, "image_url") is { } url && url.StartsWith("data:"):
                    images.Add(url[(url.IndexOf(',') + 1)..]);
                    break;
                case "image":
                    if (TryImage(part, out var data)) images.Add(data);
                    else sb.AppendLine("[image]");
                    break;
                case "tool_reference":
                    sb.AppendLine($"[tool reference: {Str(part, "tool_name") ?? Str(part, "name") ?? "?"}]");
                    break;
                default:
                    sb.AppendLine(Pretty(part));
                    break;
            }
        }
        return sb.ToString().TrimEnd();
    }

    private static bool TryImage(JsonElement p, out string base64)
    {
        base64 = "";
        if (!p.TryGetProperty("source", out var s) || s.ValueKind != JsonValueKind.Object) return false;
        if (Str(s, "type") != "base64") return false;
        var d = Str(s, "data");
        if (string.IsNullOrEmpty(d)) return false;
        base64 = d;
        return true;
    }

    /// <summary>A one-line gist of a tool call, so the collapsed row is still informative.</summary>
    internal static string PreviewOf(JsonElement input)
    {
        if (input.ValueKind == JsonValueKind.Undefined) return "";
        if (input.ValueKind != JsonValueKind.Object) return Single(input.ToString());

        foreach (var key in new[] { "command", "file_path", "pattern", "path", "url", "query", "prompt", "description", "skill" })
            if (input.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
            {
                var text = v.GetString() ?? "";
                if (text.Length > 0) return Single(text);
            }

        var parts = new List<string>();
        foreach (var prop in input.EnumerateObject())
        {
            parts.Add($"{prop.Name}={Single(prop.Value.ToString())}");
            if (parts.Count == 3) break;
        }
        return string.Join("  ", parts);
    }
}
