namespace ClaudeSessions.Tests;

public class UsageTests
{
    private static readonly DateOnly Today = new(2026, 12, 10);

    private static SessionSpend Session(string project, Agent agent, params Spend[] spends) => new(project, agent, false, spends);

    private static readonly SessionSpend[] Sessions =
    [
        Session("a", Agent.Claude, new Spend(Today, "opus", 100, 4), new Spend(Today.AddDays(-2), "haiku", 10, 1)),
        Session("a", Agent.Claude, new Spend(Today, "opus", 100, 3)) with { IsSubagent = true },
        Session("b", Agent.Codex, new Spend(Today.AddDays(-9), "gpt", 50, 2), new Spend(Today, "mystery", 7, null)),
    ];

    private static string Text(IEnumerable<UsageRow> rows) => string.Join("; ", rows.Select(r => $"{r.Label} {r.CostUsd} {r.Tokens}"));

    [Fact]
    public void Adds_up_every_way()
    {
        var report = new UsageReport(Sessions, null, Today);

        Assert.Equal((10, 267, 7, 2), (report.CostUsd, report.Tokens, report.UnpricedTokens, report.Sessions));
        Assert.Equal("a 8 210; b 2 57", Text(report.ByProject));
        Assert.Equal("opus 7 200; gpt 2 50; haiku 1 10; mystery 0 7", Text(report.ByModel));
        Assert.Equal("Claude Code 8 210; Codex 2 57", Text(report.ByTool));
        Assert.Equal(10, report.ByDay.Count);
        Assert.Equal([2, 0, 0, 0, 0, 0, 0, 1, 0, 7], report.ByDay.Select(d => d.CostUsd));
        Assert.Equal(1, report.ByDay[^1].Fraction);
    }

    [Fact]
    public void A_model_without_a_price_shows_no_cost()
        => Assert.Equal(["A$10.85", "A$3.10", "A$1.55", "—"], new UsageReport(Sessions, null, Today).ByModel.Select(r => r.CostText));

    [Fact]
    public void Leaves_out_what_was_spent_before_the_period()
    {
        var report = new UsageReport(Sessions, Today.AddDays(-6), Today);

        Assert.Equal(8, report.CostUsd);
        Assert.Equal(7, report.ByDay.Count);
        Assert.DoesNotContain(report.ByModel, r => r.Label == "gpt");
    }

    [Fact]
    public void Folds_a_long_tail_without_losing_any_of_it()
    {
        var report = new UsageReport(Enumerable.Range(1, 20).Select(n => Session($"p{n}", Agent.Claude, new Spend(Today, "opus", 1, n))), null, Today);

        Assert.Equal(12, report.ByProject.Count);
        Assert.Equal("9 others", report.ByProject[^1].Label);
        Assert.Equal(210, report.ByProject.Sum(r => r.CostUsd));
    }

    [Fact]
    public void Nothing_spent_is_not_an_error()
    {
        var report = new UsageReport([], null, Today);
        Assert.Equal((0, 1, ""), (report.CostUsd, report.ByDay.Count, report.BusiestText));
    }

    [Fact]
    public void A_session_splits_its_spending_by_day_and_model()
    {
        static Entry Response(string id, int day, string model) => new()
        {
            Type = "assistant", MessageId = id, Model = model, Usage = new Usage { Output = 1_000_000 },
            Timestamp = new DateTimeOffset(new DateTime(2026, 12, day, 12, 0, 0, DateTimeKind.Local)),
        };
        var digest = new SessionDigest();
        foreach (var e in new[] { Response("1", 1, "claude-opus-5-6"), Response("1", 1, "claude-opus-5-6"), Response("2", 1, "claude-opus-5-6"), Response("3", 2, "claude-haiku-4-5"), Response("4", 2, "who") })
            digest.Apply(e);

        Assert.Equal([new Spend(new(2026, 12, 1), "claude-opus-5-6", 2_000_000, 40), new Spend(new(2026, 12, 2), "claude-haiku-4-5", 1_000_000, 5), new Spend(new(2026, 12, 2), "who", 1_000_000, null)],
                     digest.Spends().OrderBy(s => s.Day).ThenBy(s => s.Model));
    }
}
