using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace ClaudeSessions;

/// <summary>
/// What a session is up to, least pressing first, so that the greatest of several is the one to show.
/// Recent stands for "active lately, but there is no telling whether it is still open".
/// </summary>
public enum SessionState { Closed, Idle, Recent, Background, Busy, Waiting }

/// <summary>
/// The sessions Claude Code has open, from the file each running process keeps in ~/.claude/sessions.
/// The format is Claude Code's own and undocumented. Codex keeps nothing like it that we read.
/// </summary>
public sealed class SessionRegistry
{
    /// <summary>A process as its file names it: enough to tell whether it is still the one running.</summary>
    public sealed record Owner(string Root, int Pid, string? ProcStart, DateTimeOffset StartedAt);

    private readonly Dictionary<string, Dictionary<string, SessionState>> _roots = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Null when this history keeps no registry, so whether a session is open cannot be known.</summary>
    public SessionState? StateOf(string root, string sessionId)
        => _roots.TryGetValue(root, out var open) ? open.GetValueOrDefault(sessionId) : null;

    public static SessionRegistry Read(IEnumerable<string> roots, Func<Owner, bool>? isRunning = null)
    {
        var registry = new SessionRegistry();
        foreach (var root in roots)
        {
            var trimmed = root.TrimEnd('/', '\\');
            if (Path.GetFileName(trimmed) != "projects") continue;
            var folder = Path.Combine(Path.GetDirectoryName(trimmed)!, "sessions");
            try
            {
                if (!Directory.Exists(folder)) continue;
                var open = new Dictionary<string, SessionState>();
                foreach (var file in Directory.GetFiles(folder, "*.json"))
                    if (Entry(root, file) is var (id, state, owner) && (isRunning ?? IsRunning)(owner)
                        && state > open.GetValueOrDefault(id))
                        open[id] = state;
                registry._roots[root] = open;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return registry;
    }

    private static (string Id, SessionState State, Owner Owner)? Entry(string root, string file)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
            var entry = doc.RootElement;
            if (Json.Str(entry, "sessionId") is not { } id || !entry.TryGetProperty("pid", out var pid)) return null;

            var state = Json.Str(entry, "status") switch
            {
                "busy" => SessionState.Busy,
                "waiting" => SessionState.Waiting,
                "shell" => SessionState.Background,
                _ => SessionState.Idle, // older versions record no status
            };
            var started = entry.TryGetProperty("startedAt", out var at) ? at.GetInt64() : 0;
            return (id, state, new Owner(root, pid.GetInt32(), Json.Str(entry, "procStart"),
                                         DateTimeOffset.FromUnixTimeMilliseconds(started)));
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or FormatException)
        {
            return null; // half-written or gone; the next poll reads it again
        }
    }

    /// <summary>A process that died leaves its file behind, and its pid may since have been reused.</summary>
    private static bool IsRunning(Owner owner)
    {
        try
        {
            if (Discovery.DistroOf(owner.Root) is { } distro)
            {
                var stat = $@"\\wsl.localhost\{distro}\proc\{owner.Pid}\stat";
                return File.Exists(stat)
                    && (owner.ProcStart is null || StartOf(File.ReadAllText(stat)) == owner.ProcStart);
            }

            // Whoever wrote the file had started by then; a later user of the pid had not.
            using var process = Process.GetProcessById(owner.Pid);
            return process.StartTime.ToUniversalTime() <= owner.StartedAt.UtcDateTime.AddSeconds(5);
        }
        catch { return false; }
    }

    /// <summary>The start time in a Linux /proc/&lt;pid&gt;/stat line: its 22nd field, counted past the bracketed name.</summary>
    public static string? StartOf(string stat)
        => stat[(stat.LastIndexOf(')') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(19);
}
