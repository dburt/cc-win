namespace ClaudeSessions;

/// <summary>Which tool wrote a transcript.</summary>
public enum Agent { Claude, Codex }

public interface ITranscriptParser
{
    /// <summary>One line of a transcript, or null when it holds nothing the app uses.</summary>
    Entry? Parse(string line);
}

public static class AgentInfo
{
    public static string Speaker(this Agent agent) => agent == Agent.Codex ? "Codex" : "Claude";
    public static string Product(this Agent agent) => agent == Agent.Codex ? "Codex" : "Claude Code";
    public static string ResumeCommand(this Agent agent) => agent == Agent.Codex ? "codex resume" : "claude --resume";
    public static ITranscriptParser NewParser(this Agent agent) => agent == Agent.Codex ? new CodexParser() : new ClaudeParser();

    private sealed class ClaudeParser : ITranscriptParser
    {
        public Entry? Parse(string line) => EntryParser.Parse(line);
    }
}
