using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ClaudeSessions;

/// <summary>A folder of transcripts, and which tool's they are.</summary>
public sealed record HistoryRoot(string Path, Agent Agent);

/// <summary>
/// Locates ~/.claude/projects and ~/.codex/sessions roots — on Windows itself and inside every installed WSL
/// distribution (reachable from Windows over the \\wsl.localhost share).
/// </summary>
public static class Discovery
{
    // Infrastructure distros that shouldn't be woken up just to look for transcripts.
    private static readonly string[] SkipDistros = { "docker-desktop", "docker-desktop-data", "rancher-desktop-data" };

    public static List<HistoryRoot> FindRoots(IEnumerable<string>? extraRoots = null)
    {
        var roots = new List<HistoryRoot>();

        void TryAdd(string path, Agent agent)
        {
            try
            {
                if (Directory.Exists(path) && !roots.Any(r => r.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
                    roots.Add(new HistoryRoot(path, agent));
            }
            catch { /* unreachable share, permission denied — just skip */ }
        }

        void TryHome(string home)
        {
            TryAdd(Path.Combine(home, ".claude", "projects"), Agent.Claude);
            TryAdd(Path.Combine(home, ".codex", "sessions"), Agent.Codex);
        }

        TryHome(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

        foreach (var distro in ListDistros())
        {
            var unc = $@"\\wsl.localhost\{distro}";
            TryHome(Path.Combine(unc, "root"));
            try
            {
                foreach (var home in Directory.EnumerateDirectories(Path.Combine(unc, "home")))
                    TryHome(home);
            }
            catch { }
        }

        foreach (var extra in extraRoots ?? Array.Empty<string>())
            TryAdd(extra, Path.GetFileName(extra.TrimEnd('/', '\\')) is "sessions" or "archived_sessions"
                              ? Agent.Codex : Agent.Claude);

        return roots;
    }

    /// <summary>Read distro names from the registry rather than shelling out to wsl.exe.</summary>
    public static List<string> ListDistros()
    {
        var names = new List<string>();
        try
        {
            using var lxss = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
            if (lxss is null) return names;

            foreach (var sub in lxss.GetSubKeyNames())
            {
                using var key = lxss.OpenSubKey(sub);
                if (key?.GetValue("DistributionName") is string name
                    && !SkipDistros.Contains(name, StringComparer.OrdinalIgnoreCase))
                    names.Add(name);
            }
        }
        catch { }
        return names;
    }

    /// <summary>
    /// Claude Code names each project folder after its working directory with separators
    /// replaced by dashes. That mapping is lossy, so it is only a fallback — the authoritative
    /// cwd is read out of the transcript itself.
    /// </summary>
    public static string DecodeProjectFolder(string folderName)
    {
        var s = folderName.Replace('-', '/');
        if (s.StartsWith("//")) s = s[1..];          // "-mnt-c-..." -> "/mnt/c/..."
        return s;
    }

    /// <summary>The folder name Claude Code would use for a working directory.</summary>
    public static string EncodeProjectFolder(string cwd) => Regex.Replace(cwd, "[^A-Za-z0-9]", "-");

    public static string PrettyPath(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(home) && path.StartsWith(home, StringComparison.OrdinalIgnoreCase))
            return "~" + path[home.Length..];

        // /home/<user>/x -> ~/x for WSL-side paths
        if (path.StartsWith("/home/", StringComparison.Ordinal))
        {
            var rest = path[6..];
            var slash = rest.IndexOf('/');
            if (slash > 0) return "~" + rest[slash..];
        }
        return path;
    }

    /// <summary>Label a root so the UI can say where a session came from.</summary>
    public static string DescribeRoot(string root)
        => DistroOf(root) is { } distro ? $"WSL: {distro}" : "Windows";

    /// <summary>
    /// The WSL distro a path lives in, or null when it is a plain Windows path — which side of
    /// the machine a session has to be resumed on.
    /// </summary>
    public static string? DistroOf(string path)
    {
        const string prefix = @"\\wsl.localhost\";
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var rest = path[prefix.Length..];
        var slash = rest.IndexOf('\\');
        return slash > 0 ? rest[..slash] : null;
    }
}
