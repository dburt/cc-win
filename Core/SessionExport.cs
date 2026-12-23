using System.IO;
using System.Text;
using ZstdSharp;

namespace ClaudeSessions;

public enum ExportFormat { Markdown, Jsonl }
public enum ResponseDetail { None, Final, Summarised, All }
public enum ToolDetail { None, Calls, CallsAndOutput }

public sealed record ExportOptions
{
    public ExportFormat Format { get; init; } = ExportFormat.Markdown;
    public ResponseDetail Responses { get; init; } = ResponseDetail.Final;
    public ToolDetail Tools { get; init; } = ToolDetail.Calls;
    public bool Thinking { get; init; }
}

/// <summary>A prompt and everything the agent said before the next one.</summary>
public sealed record Turn(string Prompt, List<AssistantItem> Responses)
{
    public string ResponseText => string.Join("\n\n", Responses.Select(r => r.FullText));
}

public static class SessionExport
{
    /// <summary>The turns that got a response.</summary>
    public static List<Turn> Turns(IEnumerable<TimelineItem> items)
    {
        var turns = new List<Turn> { new("", []) };
        foreach (var item in items)
            if (item is UserItem u) turns.Add(new(u.FullText, []));
            else if (item is AssistantItem a) turns[^1].Responses.Add(a);
        return turns.Where(t => t.Responses.Count > 0).ToList();
    }

    public static string Header(SessionVM session)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {session.Title}").AppendLine();
        sb.AppendLine($"- Session: `{session.SessionId}`");
        sb.AppendLine($"- Directory: `{session.CwdText}`");
        if (session.Digest.Model is { } m) sb.AppendLine($"- Model: `{m}`");
        sb.AppendLine($"- Started: {session.Digest.FirstSeen?.ToLocalTime():f}").AppendLine();
        return sb.ToString();
    }

    /// <param name="summaries">
    /// Keyed by the last response of each summarised turn. A turn without one gets its final response.
    /// </param>
    public static string Markdown(IReadOnlyList<TimelineItem> items, ExportOptions options,
                                  IReadOnlyDictionary<AssistantItem, string>? summaries = null)
    {
        var finals = Turns(items).Select(t => t.Responses[^1]).ToHashSet();
        var sb = new StringBuilder();
        foreach (var item in items)
        {
            switch (item)
            {
                case UserItem u:
                    sb.AppendLine("## User").AppendLine();
                    if (u.FullText.Length > 0) sb.AppendLine(u.FullText).AppendLine();
                    if (u.HasImages) sb.AppendLine($"_[{u.Images.Count} image{(u.Images.Count == 1 ? "" : "s")}]_").AppendLine();
                    break;

                case AssistantItem a when options.Responses == ResponseDetail.All
                                       || options.Responses != ResponseDetail.None && finals.Contains(a):
                    var summary = options.Responses == ResponseDetail.Summarised ? summaries?.GetValueOrDefault(a) : null;
                    sb.AppendLine(summary is null ? $"## {a.Speaker}" : $"## {a.Speaker} (AI summary)").AppendLine()
                      .AppendLine(summary ?? a.FullText).AppendLine();
                    break;

                case ThinkingItem t when options.Thinking:
                    sb.AppendLine("<details><summary>Thinking</summary>").AppendLine()
                      .AppendLine(t.FullText).AppendLine().AppendLine("</details>").AppendLine();
                    break;

                case ToolItem tool when options.Tools != ToolDetail.None:
                    sb.AppendLine($"### {tool.Name} — {tool.Preview}").AppendLine();
                    AppendCode(sb, tool.FullInput, tool.IsDiff ? "diff" : "");
                    if (options.Tools == ToolDetail.CallsAndOutput) AppendCode(sb, tool.FullResult);
                    break;
            }
        }
        return sb.ToString();
    }

    /// <summary>Fenced with more backticks than the code itself has in a row.</summary>
    private static void AppendCode(StringBuilder sb, string code, string language = "")
    {
        if (string.IsNullOrWhiteSpace(code)) return;
        var fence = "```";
        while (code.Contains(fence)) fence += "`";
        sb.AppendLine(fence + language).AppendLine(code).AppendLine(fence).AppendLine();
    }

    /// <summary>
    /// Writes the transcript exactly as recorded, decompressing an old Codex one. It goes through a
    /// second file so that choosing the transcript itself as the destination cannot empty it.
    /// </summary>
    public static async Task CopyTranscriptAsync(string source, string destination)
    {
        var partial = destination + ".part";
        try
        {
            await using (var file = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            await using (var output = File.Create(partial))
            {
                await using Stream input = source.EndsWith(".zst", StringComparison.OrdinalIgnoreCase)
                    ? new DecompressionStream(file) : file;
                await input.CopyToAsync(output);
            }
            File.Move(partial, destination, overwrite: true);
        }
        finally { File.Delete(partial); }
    }
}
