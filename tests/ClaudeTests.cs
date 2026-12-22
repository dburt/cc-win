namespace ClaudeSessions.Tests;

public class ClaudeTests
{
    private static Entry Parse(string json) => EntryParser.Parse(json)!;

    private static SessionDigest Digest(params string[] lines)
    {
        var digest = new SessionDigest();
        foreach (var line in lines) digest.Apply(Parse(line));
        return digest;
    }

    private static List<TimelineItem> Render(params string[] lines)
    {
        var builder = new TimelineBuilder();
        return lines.SelectMany(l => builder.Consume(Parse(l))).Where(i => i is not DayItem).ToList();
    }

    private static string User(string text, string extra = "")
        => $$$"""{"type":"user",{{{extra}}}"message":{"role":"user","content":"{{{text}}}"}}""";

    private static string Assistant(string id, string block, string model = "claude-opus-5-6") => $$$$"""
        {"type":"assistant","message":{"id":"{{{{id}}}}","role":"assistant","model":"{{{{model}}}}","content":[{{{{block}}}}],
         "usage":{"input_tokens":1000,"output_tokens":2000,"cache_read_input_tokens":100000,"cache_creation_input_tokens":30000,
                  "cache_creation":{"ephemeral_5m_input_tokens":10000,"ephemeral_1h_input_tokens":20000} } } }
        """;

    [Fact]
    public void A_response_split_over_records_is_counted_once()
    {
        var d = Digest(
            Assistant("m1", """{"type":"text","text":"hi"}"""),
            Assistant("m1", """{"type":"tool_use","id":"t1","name":"Bash","input":{"command":"ls"}}"""),
            Assistant("m2", """{"type":"text","text":"done"}"""));

        Assert.Equal(2, d.AssistantTurns);
        Assert.Equal(4000, d.Usage.Output);
        Assert.Equal(1, d.ToolCalls);
        // per response: 1000×$4 + 10000×$5 + 20000×$8 + 100000×$0.20 + 2000×$20, per million
        Assert.Equal(2 * 0.274, d.CostUsd!.Value, 6);
    }

    [Fact]
    public void Cost_is_unknown_once_any_request_has_no_known_price()
        => Assert.Null(Digest(Assistant("m1", ""), Assistant("m2", "", "claude-next-9")).CostUsd);

    [Theory]
    [InlineData("claude-opus-5-5", 4)]
    [InlineData("claude-opus-5", 5)]
    [InlineData("claude-opus-4-1-20250805", 15)]
    [InlineData("claude-fable-5-2", 8)]
    [InlineData("claude-haiku-5-5", 0.5)] // over 100k prompt tokens, so the long-prompt price
    public void Longest_matching_prefix_sets_the_price(string model, double usdPerMillion)
        => Assert.Equal(usdPerMillion, ModelPricing.CostUsd(model, new Usage { Input = 1_000_000 })!.Value, 6);

    [Fact]
    public void Message_queued_mid_turn_is_shown_as_the_users()
    {
        var line = """{"type":"attachment","attachment":{"type":"queued_command","prompt":"also do X","origin":{"kind":"human"}}}""";
        Assert.Equal("also do X", Assert.IsType<UserItem>(Assert.Single(Render(line))).Text);
        Assert.Equal(1, Digest(line).UserTurns);
    }

    [Theory]
    [InlineData("\"origin\":{\"kind\":\"peer\"},", "peer")]
    [InlineData("\"origin\":{\"kind\":\"task-notification\"},", "task-notification")]
    [InlineData("\"isCompactSummary\":true,", "compact summary")]
    [InlineData("\"isMeta\":true,", "context")]
    public void Text_the_user_did_not_write_is_a_notice(string extra, string label)
    {
        var line = User("some text", extra);
        Assert.Equal(label, Assert.IsType<NoticeItem>(Assert.Single(Render(line))).Label);
        Assert.Equal(0, Digest(line).UserTurns);
    }

    [Theory]
    [InlineData("<command-name>/clear</command-name> <command-args></command-args>", "/clear")]
    [InlineData("<command-message>loop</command-message><command-name>/loop</command-name><command-args>5m go</command-args>", "/loop 5m go")]
    [InlineData("<bash-input> git push</bash-input>", "! git push")]
    public void Commands_read_as_they_were_typed(string stored, string typed)
        => Assert.Equal(typed, Assert.IsType<UserItem>(Assert.Single(Render(User(stored)))).Text);

    [Fact]
    public void Custom_title_beats_a_later_generated_one()
        => Assert.Equal("Mine", Digest("""{"type":"custom-title","customTitle":"Mine"}""",
                                       """{"type":"ai-title","aiTitle":"Generated"}""").DisplayTitle);

    [Fact]
    public void Tool_result_in_a_later_record_completes_its_call()
    {
        var tool = Assert.IsType<ToolItem>(Assert.Single(Render(
            Assistant("m1", """{"type":"tool_use","id":"t1","name":"ToolSearch","input":{"query":"x"}}"""),
            """{"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"t1","content":[{"type":"tool_reference","tool_name":"Monitor"}]}]}}""")));
        Assert.False(tool.IsPending);
        Assert.Contains("Monitor", tool.Result);
    }

    [Fact]
    public void Project_folder_encoding_matches_claude_code()
    {
        Assert.Equal("-home-me-my-app", Discovery.EncodeProjectFolder("/home/me/my.app"));
        Assert.Equal("C--Users-me", Discovery.EncodeProjectFolder(@"C:\Users\me"));
    }
}
