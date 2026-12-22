using System.Text.Json;
using System.Text.Json.Nodes;
using static ClaudeSessions.Json;

namespace ClaudeSessions;

/// <summary>
/// Translates one Codex rollout into the same entries a Claude transcript produces, so everything
/// downstream is shared. A rollout tells the story twice: "response_item" is the raw model traffic,
/// and "item_completed" is what Codex itself displays, with each command and its output together.
/// This reads the second, and takes from the first only what the second lacks.
/// Stateful, so use one per file, fed in order.
/// </summary>
public sealed class CodexParser : ITranscriptParser
{
    private bool _started;
    private long _ownHistoryFrom;
    private string? _model;
    private int _itemsSeen;
    private readonly Dictionary<string, (string Input, int ItemsBefore)> _scripts = new(StringComparer.Ordinal);

    public Entry? Parse(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (Obj(root, "payload") is not { } payload) return null;

            // A subagent's file can open with a copy of its parent's history; that is the parent's to show.
            if (_started && root.TryGetProperty("ordinal", out _) && Num(root, "ordinal") < _ownHistoryFrom) return null;

            var entry = Read(Str(root, "type"), payload);
            if (entry is not null && DateTimeOffset.TryParse(Str(root, "timestamp"), out var when)) entry.Timestamp = when;
            return entry;
        }
        catch (JsonException) { return null; }
    }

    private Entry? Read(string? type, JsonElement p)
    {
        switch (type)
        {
            case "session_meta":
                if (_started) return null;
                _started = true;
                _ownHistoryFrom = Num(p, "subagent_history_start_ordinal");
                return new Entry
                {
                    Type = "session-meta",
                    SessionId = Str(p, "id"),
                    Cwd = Str(p, "cwd"),
                    Version = Str(p, "cli_version"),
                    GitBranch = Obj(p, "git") is { } git ? Str(git, "branch") : null,
                };

            case "turn_context":
                _model = Str(p, "model") ?? _model;
                return new Entry { Type = "turn-context", Cwd = Str(p, "cwd"), Model = _model, Effort = Str(p, "effort") };

            case "token_usage_record":
                return Obj(p, "usage") is { } u
                    ? new Entry { Type = "assistant", Model = Str(p, "model") ?? _model, Usage = ReadUsage(u) }
                    : null;

            case "event_msg": return ReadEvent(p);
            case "response_item": return ReadResponseItem(p);
            default: return null;
        }
    }

    /// <summary>OpenAI's input_tokens includes the cached ones; Anthropic's, and this app's, does not.</summary>
    private static Usage ReadUsage(JsonElement u)
    {
        long read = Num(u, "cached_input_tokens"), write = Num(u, "cache_write_input_tokens");
        return new Usage
        {
            Input = Math.Max(0, Num(u, "input_tokens") - read - write),
            CacheRead = read,
            CacheCreate = write,
            Output = Num(u, "output_tokens"),
        };
    }

    private Entry? ReadEvent(JsonElement p) => Str(p, "type") switch
    {
        "item_completed" when Obj(p, "item") is { } item => ReadItem(item),
        "turn_aborted" => Notice("interrupted", $"Turn {Str(p, "reason") ?? "aborted"}"),
        "task_complete" when Obj(p, "error") is { } error => new Entry
        {
            Type = "assistant",
            IsApiError = true,
            Blocks = { new ContentBlock { Kind = "text", Text = Str(error, "message") ?? Pretty(error) } },
        },
        _ => null,
    };

    private Entry? ReadItem(JsonElement i)
    {
        switch (Str(i, "type"))
        {
            case "UserMessage":
                return new Entry { Type = "user", Blocks = { Text(Items(i, "content")) } };

            case "AgentMessage":
                return new Entry { Type = "assistant", Model = _model, Blocks = { Text(Items(i, "content")) } };

            case "Reasoning":
                var summary = string.Join("\n\n", Items(i, "summary_text").Select(s => s.ToString()));
                return summary.Length == 0 ? null
                    : new Entry { Type = "assistant", Blocks = { new ContentBlock { Kind = "thinking", Text = summary } } };

            case "ContextCompaction":
                return Notice("compacted", "Conversation compacted");

            case "CommandExecution":
                var argv = Items(i, "command").Select(a => a.ToString()).ToList();
                // ["/bin/bash", "-lc", "<what the model wrote>"]
                var command = argv is [_, "-lc" or "-c" or "-Command", var script] ? script : string.Join(' ', argv);
                var exit = i.TryGetProperty("exit_code", out var code) && code.TryGetInt32(out var n) && n != 0
                    ? $"\n[exit code {n}]" : "";
                return Tool(i, "Shell", Single(command), command, Str(i, "aggregated_output") + exit);

            case "FileChange":
                var files = Obj(i, "changes")?.EnumerateObject().ToList() ?? [];
                return Tool(i, "Edit", Single(string.Join(", ", files.Select(f => f.Name))),
                            string.Join("\n\n", files.Select(f => $"{Str(f.Value, "type")} {f.Name}\n{ChangeOf(f.Value)}")),
                            Str(i, "stdout") + Str(i, "stderr"), isDiff: true);

            case "McpToolCall":
                var result = Obj(i, "result");
                var images = new List<string>();
                var output = result is { } r && r.TryGetProperty("content", out var content)
                    ? EntryParser.FlattenResult(content, images)
                    : Str(i, "error") ?? (Obj(i, "error") is { } e ? Pretty(e) : "");
                i.TryGetProperty("arguments", out var args);
                return Tool(i, Str(i, "tool") ?? "mcp", EntryParser.PreviewOf(args), ToolInput.Read("", args).Text, output, images,
                            failed: result is { } res && Bool(res, "isError"));

            case "Extension" when Str(i, "kind") == "web.search":
                return Tool(i, "WebSearch", Single(Str(i, "query") ?? ""), Obj(i, "action") is { } a ? Pretty(a) : "",
                            string.Join("\n\n", Items(i, "results").Select(
                                x => $"{Str(x, "title")}\n{Str(x, "url")}\n{Str(x, "snippet")}".Trim())));

            case "ImageView":
                return Tool(i, "ViewImage", Str(i, "path") ?? "", Str(i, "path") ?? "", "");

            default:
                return null; // the rest repeat a function_call
        }
    }

    private Entry? ReadResponseItem(JsonElement p)
    {
        switch (Str(p, "type"))
        {
            case "message" when Str(p, "role") is "developer" or "user":
                var text = Text(Items(p, "content"));
                // The person's own words arrive as a UserMessage item. This is the context around them.
                return Str(p, "role") == "developer" || IsInjected(text.Text)
                    ? new Entry { Type = "user", IsMeta = true, Blocks = { text } } : null;

            case "agent_message":
                return Notice($"{Str(p, "author")} → {Str(p, "recipient")}", Text(Items(p, "content")).Text ?? "");

            case "custom_tool_call" when Str(p, "call_id") is { } id:
                _scripts[id] = (Str(p, "input") ?? "", _itemsSeen);
                return null;

            case "custom_tool_call_output" when Str(p, "call_id") is { } id && _scripts.Remove(id, out var script):
                return ReadScript(id, script.Input, script.ItemsBefore, p);

            // "wait" only polls a command that is reported in full as its own item.
            case "function_call" when Str(p, "name") is { } name && name != "wait":
                var args = Arguments(Str(p, "arguments"));
                var call = Call(Str(p, "call_id"), name, args.Preview, args.Text);
                if (name == "spawn_agent") call.SpawnKey = args.TaskName;
                return new Entry { Type = "assistant", Blocks = { call } };

            case "function_call_output" when Str(p, "call_id") is { } id:
                var images = new List<string>();
                return new Entry { Type = "user", Blocks = { Result(id, Output(p, images), images, false) } };

            default:
                return null;
        }
    }

    /// <summary>
    /// Codex runs tools from inside a script, and each one is reported as an item of its own. The
    /// script is worth a row only when that left something out: it called no tool, or it returned a picture.
    /// </summary>
    private Entry? ReadScript(string id, string input, int itemsBefore, JsonElement p)
    {
        var images = new List<string>();
        var output = Output(p, images);
        var covered = _itemsSeen > itemsBefore || input.Contains("tools.") || output.StartsWith("Script running");
        if (covered && images.Count == 0) return null;
        return new Entry
        {
            Type = "assistant",
            Blocks = { Call(id, "Script", Single(input), input), Result(id, output, images, false) },
        };
    }

    /// <summary>A changed file comes with its diff; an added or deleted one with its whole content.</summary>
    private static string? ChangeOf(JsonElement change)
        => Str(change, "unified_diff") ?? ToolInput.Mark(Str(change, "type") == "delete" ? '-' : '+', Str(change, "content") ?? "");

    private static string Output(JsonElement p, List<string> images)
        => p.TryGetProperty("output", out var o) ? EntryParser.FlattenResult(o, images) : "";

    private static bool IsInjected(string? text)
        => text is not null && (text.StartsWith("<environment_context>") || text.StartsWith("<user_instructions>")
                                || text.StartsWith("# AGENTS.md instructions"));

    /// <summary>Messages between agents are encrypted on disk; say so instead of showing the ciphertext.</summary>
    private static (string Preview, string Text, string? TaskName) Arguments(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return ("", "", null);
        try
        {
            if (JsonNode.Parse(raw) is not JsonObject o) return (Single(raw), raw, null);
            foreach (var key in o.Select(kv => kv.Key).ToList())
                if (o[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.StartsWith("gAAAA")) o[key] = "[encrypted]";
            using var doc = JsonDocument.Parse(o.ToJsonString());
            return (EntryParser.PreviewOf(doc.RootElement), ToolInput.Read("", doc.RootElement).Text, Str(doc.RootElement, "task_name"));
        }
        catch (JsonException) { return (Single(raw), raw, null); }
    }

    private Entry Tool(JsonElement item, string name, string preview, string input, string output,
                       List<string>? images = null, bool failed = false, bool isDiff = false)
    {
        _itemsSeen++;
        var id = Str(item, "id") ?? $"item-{_itemsSeen}";
        failed |= Str(item, "status") is "failed" or "declined";
        if (Str(item, "status") == "declined") output += "[declined]";
        return new Entry { Type = "assistant", Blocks = { Call(id, name, preview, input, isDiff), Result(id, output, images ?? [], failed) } };
    }

    private static ContentBlock Call(string? id, string name, string preview, string input, bool isDiff = false)
        => new() { Kind = "tool_use", ToolUseId = id, ToolName = name, InputPreview = preview, Input = new(input, isDiff) };

    private static ContentBlock Result(string id, string output, List<string> images, bool failed)
        => new() { Kind = "tool_result", ToolUseId = id, Text = output, Images = images, IsError = failed };

    private static Entry Notice(string label, string text)
        => new() { Type = "system", Subtype = label, Blocks = { new ContentBlock { Kind = "text", Text = text } } };

    private static ContentBlock Text(IEnumerable<JsonElement> parts)
        => new()
        {
            Kind = "text",
            Text = string.Join("\n", parts.Select(
                x => Str(x, "type") == "encrypted_content" ? "[encrypted]" : Str(x, "text") ?? $"[{Str(x, "type")}]")),
        };
}
