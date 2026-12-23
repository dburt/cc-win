using System.IO;
using System.Text;
using ZstdSharp;

namespace ClaudeSessions.Tests;

public sealed class ExportTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ccs-export").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static ToolItem Tool(string input, string result)
    {
        var tool = new ToolItem { Name = "Bash", Preview = "run", FullInput = input };
        tool.Complete(new ContentBlock { Kind = "tool_result", Text = result });
        return tool;
    }

    private static readonly AssistantItem Last = new() { FullText = "final one" };

    private static readonly List<TimelineItem> Session =
    [
        new UserItem { FullText = "first prompt" },
        new ThinkingItem { FullText = "a thought" },
        new AssistantItem { FullText = "working on it" },
        Tool("the call", "the output"),
        Last,
        new UserItem { FullText = "second prompt" },
        new AssistantItem { FullText = "final two" },
    ];

    private static readonly string[] Parts =
        ["first prompt", "a thought", "working on it", "the call", "the output", "final one", "second prompt", "final two"];

    private static string[] Exported(ExportOptions options)
    {
        var markdown = SessionExport.Markdown(Session, options);
        return Parts.Where(markdown.Contains).ToArray();
    }

    [Fact]
    public void By_default_gives_prompts_final_responses_and_tool_calls()
        => Assert.Equal(["first prompt", "the call", "final one", "second prompt", "final two"], Exported(new()));

    [Fact]
    public void Can_give_prompts_alone()
        => Assert.Equal(["first prompt", "second prompt"],
                        Exported(new() { Responses = ResponseDetail.None, Tools = ToolDetail.None }));

    [Fact]
    public void Can_give_everything()
        => Assert.Equal(Parts, Exported(new() { Responses = ResponseDetail.All, Tools = ToolDetail.CallsAndOutput, Thinking = true }));

    [Fact]
    public void A_turn_without_a_summary_gets_its_final_response()
    {
        var markdown = SessionExport.Markdown(Session, new() { Responses = ResponseDetail.Summarised },
                                              new Dictionary<AssistantItem, string> { [Last] = "in short" });

        Assert.Contains("## Claude (AI summary)", markdown);
        Assert.Contains("in short", markdown);
        Assert.DoesNotContain("final one", markdown);
        Assert.Contains("final two", markdown);
    }

    [Fact]
    public void Long_text_is_shortened_on_screen_but_not_when_copied_or_exported()
    {
        var tool = Tool(new string('i', 30_000), new string('o', 30_000) + "END");
        var markdown = SessionExport.Markdown([tool], new() { Tools = ToolDetail.CallsAndOutput });

        Assert.Contains("truncated for display", tool.Result);
        Assert.Contains("END", tool.CopyText);
        Assert.Contains("END", markdown);
        Assert.DoesNotContain("truncated for display", markdown + tool.CopyText);
    }

    [Fact]
    public void Code_containing_a_fence_gets_a_longer_one()
        => Assert.Contains("````", SessionExport.Markdown([Tool("```\nx\n```", "")], new()));

    [Fact]
    public async Task Jsonl_is_copied_exactly_and_unpacked()
    {
        var bytes = Encoding.UTF8.GetBytes("{\"a\":1}\n{\"b\":\"é\"}\n");
        var (plain, packed, copy) = (Path.Combine(_dir, "a.jsonl"), Path.Combine(_dir, "b.jsonl.zst"), Path.Combine(_dir, "copy.jsonl"));
        using var zstd = new Compressor();
        File.WriteAllBytes(plain, bytes);
        File.WriteAllBytes(packed, zstd.Wrap(bytes).ToArray());

        foreach (var source in new[] { plain, packed })
        {
            await SessionExport.CopyTranscriptAsync(source, copy);
            Assert.Equal(bytes, File.ReadAllBytes(copy));
        }
        await SessionExport.CopyTranscriptAsync(plain, plain);
        Assert.Equal(bytes, File.ReadAllBytes(plain));
        Assert.Equal(3, Directory.GetFiles(_dir).Length);
    }

    private static Turn TurnOf(int chars) => new("why?", [new AssistantItem { FullText = new string('x', chars) }]);

    [Fact]
    public void Summaries_are_requested_in_batches_that_keep_every_turn()
    {
        Assert.Equal([20, 5], Summariser.Batches(Enumerable.Repeat(TurnOf(400), 25)).Select(b => b.Count));
        Assert.Equal([1, 2], Summariser.Batches([TurnOf(500_000), TurnOf(400), TurnOf(400)]).Select(b => b.Count));
        Assert.InRange(Summariser.Prompt([TurnOf(500_000)]).Length, 60_000, 70_000);
    }

    [Fact]
    public void Only_numbered_lines_of_a_reply_are_summaries()
        => Assert.Equal([(1, "Fixed it."), (2, "Asked [which] one.")],
                        Summariser.ParseReply("Welcome to bash\r\n[1] Fixed it.\r\n\r\n [2]  Asked [which] one.\r\n[3]\r\n"));
}
