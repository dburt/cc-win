using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;

namespace ClaudeSessions;

/// <summary>
/// One transcript file as the last scan saw it. ParentId is set only for a subagent's, and SpawnKey
/// then matches the <see cref="ToolItem.SpawnKey"/> of the call that started it.
/// </summary>
public sealed record FileFact(
    string Path, string ProjectDir, string Root, long Length, DateTime LastWriteUtc,
    Agent Agent, string SessionId, string? ParentId = null, string? Title = null, string? SpawnKey = null);

/// <summary>
/// Lists every transcript under the history roots. Runs once a second, and nearly all its time is
/// spent waiting on the \\wsl.localhost share, so folders are read in parallel.
/// </summary>
public static class Scanner
{
    private static readonly EnumerationOptions Recursive = new() { RecurseSubdirectories = true };

    public static List<FileFact> Scan(IEnumerable<string> extraRoots)
        => InParallel(Discovery.FindRoots(extraRoots),
                      root => root.Agent == Agent.Codex ? ScanCodex(root.Path) : ScanClaude(root.Path));

    private static List<FileFact> InParallel<T>(IEnumerable<T> sources, Func<T, IEnumerable<FileFact>> scan)
        => sources.AsParallel().AsOrdered().WithDegreeOfParallelism(8)
                  .WithExecutionMode(ParallelExecutionMode.ForceParallelism)
                  .SelectMany(scan).ToList();

    private static List<FileFact> ScanClaude(string root)
    {
        try { return InParallel(Directory.GetDirectories(root), dir => ScanProject(dir, root)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static List<FileFact> ScanProject(string dir, string root)
    {
        var facts = new List<FileFact>();
        try
        {
            var entries = new DirectoryInfo(dir).GetFileSystemInfos();
            foreach (var file in entries.OfType<FileInfo>())
                if (file is { Extension: ".jsonl", Length: > 0 })
                    facts.Add(new FileFact(file.FullName, dir, root, file.Length, file.LastWriteTimeUtc,
                                           Agent.Claude, System.IO.Path.GetFileNameWithoutExtension(file.Name)));
            facts.AddRange(InParallel(entries.OfType<DirectoryInfo>(), session => ScanSubagents(session, dir, root)));
        }
        catch { /* a distro may be shutting down mid-scan */ }
        return facts;
    }

    /// <summary>Claude Code writes each subagent to its own file: &lt;session id&gt;/subagents/agent-*.jsonl.</summary>
    private static List<FileFact> ScanSubagents(DirectoryInfo session, string projectDir, string root)
    {
        var facts = new List<FileFact>();
        var folder = new DirectoryInfo(System.IO.Path.Combine(session.FullName, "subagents"));
        if (!folder.Exists) return facts;

        foreach (var file in folder.EnumerateFiles("*.jsonl", Recursive))
            if (file.Length > 0)
            {
                var meta = MetaOf(file.FullName);
                facts.Add(new FileFact(file.FullName, projectDir, root, file.Length, file.LastWriteTimeUtc,
                                       Agent.Claude, System.IO.Path.GetFileNameWithoutExtension(file.Name),
                                       meta?.ParentAgentId is { } agent ? $"agent-{agent}" : session.Name,
                                       meta?.Title, meta?.ToolUseId));
            }
        return facts;
    }

    /// <summary>What the .meta.json beside a subagent's transcript says. ParentAgentId is set when another subagent started it.</summary>
    private sealed record SubagentMeta(string? Title, string? ToolUseId, string? ParentAgentId);

    private static readonly ConcurrentDictionary<string, SubagentMeta> SubagentMetas = new();

    private static SubagentMeta? MetaOf(string path)
    {
        if (SubagentMetas.TryGetValue(path, out var known)) return known;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(System.IO.Path.ChangeExtension(path, ".meta.json")));
            var meta = doc.RootElement;
            return SubagentMetas[path] = new SubagentMeta(Json.Str(meta, "description") ?? Json.Str(meta, "agentType"),
                                                          Json.Str(meta, "toolUseId"), Json.Str(meta, "parentAgentId"));
        }
        catch { return null; }
    }

    // ---------- Codex ----------

    /// <summary>What a rollout's first line says about it. Never changes, so it is read once per file.</summary>
    private sealed record RolloutHead(string Id, string Cwd, string? ParentId, string? AgentName);

    private static readonly ConcurrentDictionary<string, RolloutHead> RolloutHeads = new();

    /// <summary>
    /// Codex files sessions by date: sessions/yyyy/MM/dd/rollout-*.jsonl, later compressed to .zst.
    /// They are grouped with Claude's by giving them the project folder Claude Code would use.
    /// </summary>
    private static List<FileFact> ScanCodex(string root)
    {
        var codexHome = System.IO.Path.GetDirectoryName(root)!;
        var projects = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(codexHome) ?? codexHome, ".claude", "projects");
        var titles = ThreadTitles(codexHome);

        IEnumerable<FileFact> Describe(FileInfo file)
        {
            if (file.Length == 0 || !(file.Name.EndsWith(".jsonl") || file.Name.EndsWith(".jsonl.zst"))) yield break;
            if (HeadOf(file.FullName) is not { } head) yield break;
            yield return new FileFact(
                file.FullName, System.IO.Path.Combine(projects, Discovery.EncodeProjectFolder(head.Cwd)), root,
                file.Length, file.LastWriteTimeUtc, Agent.Codex, head.Id, head.ParentId,
                titles.GetValueOrDefault(head.Id) ?? head.AgentName, head.AgentName);
        }

        try { return InParallel(new DirectoryInfo(root).GetFiles("rollout-*", Recursive), Describe); }
        catch { return []; /* a distro may be shutting down mid-scan */ }
    }

    private static RolloutHead? HeadOf(string path)
    {
        if (RolloutHeads.TryGetValue(path, out var known)) return known;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using Stream stream = path.EndsWith(".zst") ? new ZstdSharp.DecompressionStream(file) : file;
            using var reader = new StreamReader(stream);
            using var doc = JsonDocument.Parse(reader.ReadLine() ?? "");
            if (Json.Obj(doc.RootElement, "payload") is not { } meta
                || Json.Str(meta, "id") is not { } id || Json.Str(meta, "cwd") is not { } cwd) return null;

            // "/root/reviewer" was started by a named task; others only say what kind they are.
            var name = Json.Str(meta, "agent_path")?.Split('/')[^1]
                       ?? (Json.Obj(meta, "source") is { } source && Json.Obj(source, "subagent") is { } sub ? Json.Str(sub, "other") : null);
            return RolloutHeads[path] = new RolloutHead(id, cwd, Json.Str(meta, "parent_thread_id"), name);
        }
        catch { return null; } // half-written; the next scan tries again
    }

    private static readonly ConcurrentDictionary<string, (DateTime Written, Dictionary<string, string> Titles)> TitleIndexes = new();

    /// <summary>Thread names, which Codex keeps in session_index.jsonl rather than in the rollout.</summary>
    private static Dictionary<string, string> ThreadTitles(string codexHome)
    {
        var path = System.IO.Path.Combine(codexHome, "session_index.jsonl");
        try
        {
            var written = File.GetLastWriteTimeUtc(path);
            if (TitleIndexes.TryGetValue(path, out var known) && known.Written == written) return known.Titles;

            var titles = new Dictionary<string, string>();
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file);
            while (reader.ReadLine() is { } line)
            {
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    if (Json.Str(doc.RootElement, "id") is { } id && Json.Str(doc.RootElement, "thread_name") is { Length: > 0 } name)
                        titles[id] = name; // a rename is appended, so the last one stands
                }
                catch (JsonException) { }
            }
            TitleIndexes[path] = (written, titles);
            return titles;
        }
        catch { return new(); }
    }
}
