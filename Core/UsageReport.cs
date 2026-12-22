namespace ClaudeSessions;

/// <summary>Tokens spent on one model in one day. CostUsd is null when the model has no known price.</summary>
public sealed record Spend(DateOnly Day, string Model, long Tokens, double? CostUsd);

/// <summary>What one session, or one subagent, contributes to the totals.</summary>
public sealed record SessionSpend(string Project, Agent Agent, bool IsSubagent, IReadOnlyList<Spend> Spends);

/// <summary>One line of a breakdown. Fraction is its cost against the largest in the same list, for the bar.</summary>
public sealed record UsageRow(string Label, long Tokens, double CostUsd, double Fraction)
{
    public string CostText => CostUsd == 0 && Tokens > 0 ? "—" : Format.AudCost(CostUsd);
    public string TokensText => Format.Tokens(Tokens);
    public string Tooltip => $"{Label}\n{CostText} · {TokensText} tokens";
}

/// <summary>Estimated spending over a period, added up in several ways. Subagents are included throughout.</summary>
public sealed class UsageReport
{
    private const int MaxRows = 12;

    /// <summary>With no start day, covers everything from the first day anything was spent.</summary>
    public UsageReport(IEnumerable<SessionSpend> sessions, DateOnly? from, DateOnly today)
    {
        var used = sessions.Select(s => s with { Spends = s.Spends.Where(x => from is null || x.Day >= from).ToList() })
                           .Where(s => s.Spends.Count > 0).ToList();
        var all = used.SelectMany(s => s.Spends.Select(x => (Session: s, Spend: x))).ToList();

        Sessions = used.Count(s => !s.IsSubagent);
        Tokens = all.Sum(x => x.Spend.Tokens);
        CostUsd = all.Sum(x => x.Spend.CostUsd ?? 0);
        UnpricedTokens = all.Where(x => x.Spend.CostUsd is null).Sum(x => x.Spend.Tokens);

        ByProject = Rows(all.GroupBy(x => x.Session.Project, x => x.Spend));
        ByModel = Rows(all.GroupBy(x => x.Spend.Model, x => x.Spend));
        ByTool = Rows(all.GroupBy(x => x.Session.Agent.Product(), x => x.Spend));

        // Every day in the period gets a column, so a gap in the work looks like one.
        var days = all.Select(x => x.Spend).ToLookup(x => x.Day);
        var first = from ?? (all.Count == 0 ? today : all.Min(x => x.Spend.Day));
        ByDay = Scale(Enumerable.Range(0, Math.Max(0, today.DayNumber - first.DayNumber) + 1)
                                .Select(n => first.AddDays(n))
                                .Select(d => Row(d.ToString("ddd d MMM yyyy"), days[d])).ToList());
    }

    public int Sessions { get; }
    public long Tokens { get; }
    public double CostUsd { get; }
    public long UnpricedTokens { get; }
    public List<UsageRow> ByDay { get; }
    public List<UsageRow> ByProject { get; }
    public List<UsageRow> ByModel { get; }
    public List<UsageRow> ByTool { get; }

    public string SessionsText => Sessions.ToString("N0");
    public string TokensText => Format.Tokens(Tokens);
    public string CostText => Format.AudCost(CostUsd);
    public string BusiestText => ByDay.MaxBy(d => d.CostUsd) is { CostUsd: > 0 } d ? $"Highest day: {d.CostText}, {d.Label}" : "";
    public string FirstDay => ByDay[0].Label;
    public string LastDay => ByDay[^1].Label;
    public string Note => "Estimated at list prices, including subagents. Subscriptions are not taken into account."
        + (UnpricedTokens > 0 ? $" {Format.Tokens(UnpricedTokens)} tokens on models without a known price are not in the cost." : "");

    private static UsageRow Row(string label, IEnumerable<Spend> spends)
    {
        var list = spends.ToList();
        return new UsageRow(label, list.Sum(s => s.Tokens), list.Sum(s => s.CostUsd ?? 0), 0);
    }

    private static List<UsageRow> Rows(IEnumerable<IGrouping<string, Spend>> groups)
    {
        var rows = groups.Select(g => Row(g.Key, g)).OrderByDescending(r => r.CostUsd).ThenByDescending(r => r.Tokens).ToList();
        if (rows.Count > MaxRows)
        {
            var rest = rows.Skip(MaxRows - 1).ToList();
            rows = [.. rows.Take(MaxRows - 1), new UsageRow($"{rest.Count} others", rest.Sum(r => r.Tokens), rest.Sum(r => r.CostUsd), 0)];
        }
        return Scale(rows);
    }

    private static List<UsageRow> Scale(List<UsageRow> rows)
    {
        var most = rows.Select(r => r.CostUsd).DefaultIfEmpty().Max();
        return rows.Select(r => r with { Fraction = most > 0 ? r.CostUsd / most : 0 }).ToList();
    }
}
