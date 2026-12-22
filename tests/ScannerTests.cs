using System.IO;

namespace ClaudeSessions.Tests;

public sealed class ScannerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ccs-scan").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string path, string text)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    [Fact]
    public void Subagents_know_who_started_them()
    {
        Write("p/s1.jsonl", "{}\n");
        Write("p/s1/subagents/agent-a.jsonl", "{}\n");
        Write("p/s1/subagents/agent-a.meta.json", """{"description":"Review","toolUseId":"toolu_1"}""");
        Write("p/s1/subagents/agent-b.jsonl", "{}\n");
        Write("p/s1/subagents/agent-b.meta.json", """{"agentType":"Explore","toolUseId":"toolu_2","parentAgentId":"a"}""");
        Write("p/s1/subagents/agent-c.jsonl", "{}\n");

        var found = Scanner.Scan([_root]).Where(f => f.Root == _root)
                           .ToDictionary(f => f.SessionId, f => (f.ParentId, f.Title, f.SpawnKey));

        Assert.Equal((null, null, null), found["s1"]);
        Assert.Equal(("s1", "Review", "toolu_1"), found["agent-a"]);
        Assert.Equal(("agent-a", "Explore", "toolu_2"), found["agent-b"]);
        Assert.Equal(("s1", null, null), found["agent-c"]);
    }
}
