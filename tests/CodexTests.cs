namespace ClaudeSessions.Tests;

public class CodexTests
{
    private static readonly string Meta = Line("session_meta", """{"id":"s1","cwd":"/home/me/app","cli_version":"0.179.0","git":{"branch":"main"}}""");

    private static string Line(string type, string payload, int ordinal = 0)
        => $$"""{"timestamp":"2026-12-01T00:00:00Z","ordinal":{{ordinal}},"type":"{{type}}","payload":{{payload}}}""";

    private static string Item(string item) => Line("event_msg", $$"""{"type":"item_completed","item":{{item}}}""");

    private static string Script(string id, string input) => Line("response_item",
        $$"""{"type":"custom_tool_call","call_id":"{{id}}","name":"exec","input":"{{input}}"}""");

    private static string ScriptOutput(string id, string parts) => Line("response_item",
        $$"""{"type":"custom_tool_call_output","call_id":"{{id}}","output":[{{parts}}]}""");

    private const string Command = """
        {"type":"CommandExecution","id":"e1","command":["/bin/bash","-lc","ls -la"],"status":"failed","exit_code":2,"aggregated_output":"nope"}
        """;

    private static List<Entry> Parse(params string[] lines)
    {
        var parser = new CodexParser();
        return lines.Select(parser.Parse).OfType<Entry>().ToList();
    }

    private static List<TimelineItem> Render(params string[] lines)
    {
        var builder = new TimelineBuilder(Agent.Codex);
        return Parse(lines).SelectMany(builder.Consume).Where(i => i is not DayItem).ToList();
    }

    private static SessionDigest Digest(params string[] lines)
    {
        var digest = new SessionDigest();
        foreach (var e in Parse(lines)) digest.Apply(e);
        return digest;
    }

    [Fact]
    public void Messages_come_from_items_and_injected_context_is_a_notice()
    {
        var items = Render(Meta,
            Line("response_item", """{"type":"message","role":"user","content":[{"type":"input_text","text":"<environment_context>x"}]}"""),
            Line("response_item", """{"type":"message","role":"user","content":[{"type":"input_text","text":"fix it"}]}"""),
            Item("""{"type":"UserMessage","content":[{"type":"text","text":"fix it"}]}"""),
            Item("""{"type":"AgentMessage","content":[{"type":"Text","text":"done"}]}"""),
            Line("response_item", """{"type":"message","role":"assistant","content":[{"type":"output_text","text":"done"}]}"""));

        Assert.Equal([ItemKind.Notice, ItemKind.User, ItemKind.Assistant], items.Select(i => i.Kind));
        Assert.Equal("Codex", ((AssistantItem)items[2]).Speaker);
    }

    [Fact]
    public void Command_is_one_finished_tool_and_its_wrapping_script_is_hidden()
    {
        var tool = Assert.IsType<ToolItem>(Assert.Single(Render(Meta,
            Script("c1", "await run('ls')"), Item(Command), ScriptOutput("c1", """{"type":"input_text","text":"nope"}"""))));

        Assert.Equal(("Shell", "ls -la"), (tool.Name, tool.Preview));
        Assert.True(tool.IsError);
        Assert.False(tool.IsPending);
        Assert.Contains("[exit code 2]", tool.Result);
    }

    [Fact]
    public void Script_is_shown_when_nothing_else_reports_what_it_did()
    {
        var tool = Assert.IsType<ToolItem>(Assert.Single(Render(Meta,
            Script("c1", "text(1+1)"), ScriptOutput("c1", """{"type":"input_text","text":"2"}"""))));
        Assert.Equal(("Script", "2"), (tool.Name, tool.Result));
    }

    [Fact]
    public void Script_is_shown_for_the_picture_it_returned()
        => Assert.Equal(["QUJD"], Assert.IsType<ToolItem>(Render(Meta, Script("c1", "tools.view_image()"),
            ScriptOutput("c1", """{"type":"input_image","image_url":"data:image/png;base64,QUJD"}"""))[0]).Images);

    [Fact]
    public void Function_call_pairs_with_its_output_and_hides_ciphertext()
    {
        var tool = Assert.IsType<ToolItem>(Assert.Single(Render(Meta,
            Line("response_item", """{"type":"function_call","call_id":"f1","name":"spawn_agent","arguments":"{\"task_name\":\"review\",\"message\":\"gAAAAABrSecret\"}"}"""),
            Line("response_item", """{"type":"function_call_output","call_id":"f1","output":"ok"}"""))));
        Assert.DoesNotContain("gAAAA", tool.Input + tool.Preview);
        Assert.Equal("ok", tool.Result);
        Assert.Equal("review", tool.SpawnKey);
    }

    [Fact]
    public void Subagent_skips_the_history_copied_from_its_parent()
    {
        var items = Render(
            Line("session_meta", """{"id":"child","cwd":"/a","subagent_history_start_ordinal":3}"""),
            Line("session_meta", """{"id":"parent","cwd":"/b"}""", 1),
            Line("event_msg", """{"type":"item_completed","item":{"type":"AgentMessage","content":[{"type":"Text","text":"parent's"}]}}""", 2),
            Line("event_msg", """{"type":"item_completed","item":{"type":"AgentMessage","content":[{"type":"Text","text":"own"}]}}""", 3));
        Assert.Equal("own", Assert.IsType<AssistantItem>(Assert.Single(items)).Text);
    }

    [Fact]
    public void Usage_separates_cached_input_and_is_priced_per_request()
    {
        var d = Digest(Meta, Line("turn_context", """{"cwd":"/home/me/app/sub","model":"gpt-6.2-sol","effort":"high"}"""),
            Line("token_usage_record", """{"usage":{"input_tokens":300000,"cached_input_tokens":200000,"cache_write_input_tokens":0,"output_tokens":1000}}"""));

        Assert.Equal((100_000, 200_000, 1000), (d.Usage.Input, d.Usage.CacheRead, d.Usage.Output));
        // over 272k, so long-context rates: 100000×$4 + 200000×$0.20 + 1000×$15, per million
        Assert.Equal(0.455, d.CostUsd!.Value, 6);
        Assert.Equal(("/home/me/app", "gpt-6.2-sol", "0.179.0", "main"), (d.StartCwd, d.Model, d.Version, d.GitBranch));
        Assert.Equal(0, d.AssistantTurns);
    }

    [Fact]
    public void Failed_turn_is_an_error()
    {
        var error = Line("event_msg", """{"type":"task_complete","error":{"message":"model not supported"}}""");
        Assert.True(Assert.IsType<NoticeItem>(Assert.Single(Render(Meta, error))).IsError);
        Assert.Equal(1, Digest(Meta, error).Errors);
    }
}
