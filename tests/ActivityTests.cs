using System.IO;

namespace ClaudeSessions.Tests;

public sealed class ActivityTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("ccs-open").FullName;
    private static readonly SessionRegistry Unknown = SessionRegistry.Read([]);

    public void Dispose() => Directory.Delete(_home, recursive: true);

    private string Root => Path.Combine(_home, "projects");

    private SessionRegistry Registry(params string[] entries)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_home, "sessions")).FullName;
        for (var i = 0; i < entries.Length; i++) File.WriteAllText(Path.Combine(folder, $"{i}.json"), entries[i]);
        return SessionRegistry.Read([Root], owner => owner.Pid != 99);
    }

    private static readonly DateTimeOffset Start = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A session whose transcript has no records yet, so its file's write time counts.</summary>
    private SessionVM Session(DateTimeOffset written, string? parent = null) => new(
        new FileFact("missing.jsonl", "p", Root, 0, written.UtcDateTime, Agent.Claude, "s", parent),
        new ProjectVM("p", "root"));

    [Fact]
    public void A_session_goes_dormant_without_its_file_changing()
    {
        var session = Session(Start);
        var changed = new List<string?>();
        session.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        session.Tick(Start.AddSeconds(1), Unknown);
        Assert.Equal(SessionState.Recent, session.State);

        changed.Clear();
        session.Tick(Start.AddMinutes(3), Unknown);
        Assert.Equal(SessionState.Closed, session.State);
        Assert.Contains(nameof(SessionVM.State), changed);
        Assert.Contains(nameof(SessionVM.Ago), changed);
    }

    [Fact]
    public void A_running_subagent_makes_its_session_and_project_live()
    {
        var parent = Session(Start);
        var child = Session(Start.AddMinutes(10), "s");
        parent.Subagents.Add(child);
        var project = parent.Project;
        project.Sessions.Add(parent);

        parent.Tick(Start.AddMinutes(10), Unknown);

        Assert.Equal(SessionState.Recent, child.State);
        Assert.Equal(SessionState.Recent, parent.State);
        Assert.Equal(SessionState.Recent, project.State);
        Assert.Equal(child.LastActivity, project.Newest);
    }

    [Theory]
    [InlineData("busy", SessionState.Busy)]
    [InlineData("waiting", SessionState.Waiting)]
    [InlineData("shell", SessionState.Background)]
    [InlineData("idle", SessionState.Idle)]
    public void An_open_session_shows_its_status_however_long_it_has_been_quiet(string status, SessionState expected)
    {
        var session = Session(Start);

        session.Tick(Start.AddDays(1), Registry($$"""{"sessionId":"s","pid":1,"status":"{{status}}"}"""));

        Assert.Equal(expected, session.State);
    }

    [Fact]
    public void A_session_whose_process_has_gone_is_closed_however_recent()
    {
        var parent = Session(Start);
        var child = Session(Start, "s");
        parent.Subagents.Add(child);

        parent.Tick(Start, Registry("""{"sessionId":"s","pid":99,"status":"busy"}"""));

        Assert.Equal(SessionState.Closed, parent.State);
        Assert.Equal(SessionState.Closed, child.State);
    }

    [Fact]
    public void A_process_start_time_is_read_past_a_name_holding_spaces_and_brackets()
        => Assert.Equal("4242", SessionRegistry.StartOf(
            "7 (a) b) S 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18 4242 20"));
}
