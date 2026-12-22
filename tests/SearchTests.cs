using System.IO;

namespace ClaudeSessions.Tests;

public sealed class SearchTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ccs-search").FullName;
    private readonly SearchEngine _engine = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Line(string text)
        => $$$"""{"type":"user","timestamp":"2026-12-01T00:00:00Z","message":{"role":"user","content":"{{{text}}}"}}""" + "\n";

    private FileFact Write(string name, params string[] messages)
    {
        var path = Path.Combine(_dir, name + ".jsonl");
        File.AppendAllText(path, string.Concat(messages.Select(Line)));
        var info = new FileInfo(path);
        return new FileFact(path, _dir, _dir, info.Length, info.LastWriteTimeUtc, Agent.Claude, name);
    }

    private SessionVM Session(FileFact fact) => new(fact, new ProjectVM(_dir, _dir));

    private SearchOutcome Search(string query, params SessionVM[] sessions) => _engine.Search(query, sessions, 3, default);

    [Fact]
    public void Ignores_case_and_keeps_the_sessions_in_order()
    {
        var outcome = Search("needle", Session(Write("b", "a NEEDLE here")), Session(Write("c", "nothing")), Session(Write("a", "Needle")));

        Assert.Equal(["b", "a"], outcome.Hits.Select(h => h.Session.SessionId));
        Assert.Equal("NEEDLE", outcome.Hits[0].Match);
        Assert.Equal(2, outcome.SessionsMatched);
        Assert.False(outcome.Truncated);
    }

    [Fact]
    public void Counts_matches_past_the_cap()
    {
        var outcome = Search("needle", Session(Write("a", "needle", "needle")), Session(Write("b", "needle", "needle")), Session(Write("c", "needle")));

        Assert.Equal(3, outcome.Hits.Count);
        Assert.Equal(5, outcome.TotalMatches);
        Assert.Equal(3, outcome.SessionsMatched);
        Assert.True(outcome.Truncated);
    }

    [Fact]
    public void Finds_what_a_file_has_gained_since_the_last_search()
    {
        var session = Session(Write("a", "one"));
        Assert.Equal(0, Search("needle", session).TotalMatches);

        session.Pump(Write("a", "needle"));
        Assert.Equal(1, Search("needle", session).TotalMatches);
        Assert.Equal(1, Search("needle", session).TotalMatches);
    }

    [Fact]
    public void Finds_punctuation_and_accents_in_tool_input()
    {
        var fact = Write("a");
        var pastThePreview = new string('x', 300);
        File.WriteAllText(fact.Path, $$$"""{"type":"assistant","message":{"id":"m","role":"assistant","content":[{"type":"tool_use","id":"t","name":"Bash","input":{"command":"{{{pastThePreview}}} say \"it's <b>café</b>\"\nnext"} }]} }""" + "\n");
        var session = Session(fact with { Length = new FileInfo(fact.Path).Length });

        Assert.Equal(1, Search("say \"it's <b>café</b>\"\nnext", session).TotalMatches);
    }

    [Fact]
    public void Lists_one_group_but_counts_them_all()
    {
        var fact = Write("a", "needle", "needle");
        File.AppendAllText(fact.Path, """{"type":"assistant","message":{"id":"m","role":"assistant","content":[{"type":"text","text":"needle"},{"type":"tool_use","id":"t","name":"Bash","input":{"command":"needle"}}]}}""" + "\n");
        var sessions = new[] { Session(fact with { Length = new FileInfo(fact.Path).Length }), Session(Write("b", "needle")) };

        var outcome = _engine.Search("needle", sessions, 300, default, ResultGroup.Tools);

        Assert.Equal(ItemKind.Tool, Assert.Single(outcome.Hits).Kind);
        Assert.Equal([5, 3, 1, 1], outcome.Counts);
        Assert.Equal(1, outcome.SessionsMatched);
    }

    [Fact]
    public void A_subagents_prompt_is_not_yours()
    {
        var outcome = Search("needle", Session(Write("agent-1", "needle") with { ParentId = "a" }));
        Assert.Equal([1, 0, 1, 0], outcome.Counts);
    }

    [Fact]
    public void A_cancelled_search_does_not_spoil_the_next()
    {
        var session = Session(Write("a", "needle"));
        Assert.ThrowsAny<OperationCanceledException>(() => _engine.Search("needle", [session], 3, new CancellationToken(true)));
        Assert.Equal(1, Search("needle", session).TotalMatches);
    }
}
