namespace ClaudeSessions;

/// <summary>
/// Hardcoded USD-per-million-token list prices, keyed by model-id prefix (snapshot dates and
/// dateless aliases share the prefix; the longest match wins). Cache prices are multiples of the
/// input price. Some models charge every token in a request more once its prompt passes a
/// threshold, so cost must be worked out per request, not from session totals.
/// Sources: platform.claude.com/docs/en/about-claude/pricing and
/// developers.openai.com/api/docs/pricing (standard tier), December 2026.
/// Update this table when new models ship.
/// </summary>
public static class ModelPricing
{
    private const double ShortCacheWrite = 1.25, LongCacheWrite = 2, FastMode = 2;

    /// <summary>Static USD→AUD rate — not live, update occasionally.</summary>
    public const double UsdToAud = 1.55;

    private sealed record Rate(
        string Prefix, double Input, double Output, double CacheRead = 0.1,
        long LongPromptOver = long.MaxValue, double LongInput = 1, double LongOutput = 1);

    private static Rate Gpt(string prefix, double input, double output, double cacheRead = 0.05)
        => new(prefix, input, output, cacheRead, LongPromptOver: 272_000, LongInput: 2, LongOutput: 1.5);

    private static readonly Rate[] Rates = new Rate[]
    {
        new("claude-fable-5-2", 8, 40, CacheRead: 0.025),
        new("claude-mythos-5-2", 8, 40, CacheRead: 0.025),
        new("claude-fable-5-1", 10, 50, CacheRead: 0.025),
        new("claude-mythos-5-1", 10, 50, CacheRead: 0.025),
        new("claude-fable-5", 10, 50),
        new("claude-mythos-5", 10, 50),
        new("claude-mythos-preview", 10, 50),
        new("claude-opus-5-6", 4, 20, CacheRead: 0.05),
        new("claude-opus-5-5", 4, 20, CacheRead: 0.05),
        new("claude-opus-5", 5, 25),
        new("claude-opus-4-8", 5, 25),
        new("claude-opus-4-7", 5, 25),
        new("claude-opus-4-6", 5, 25),
        new("claude-opus-4-5", 5, 25),
        new("claude-opus-4-", 15, 75),      // Opus 4.1 and dated Opus 4 snapshots
        new("claude-3-opus", 15, 75),
        new("claude-sonnet-5-6", 2, 10, CacheRead: 0.05),
        new("claude-sonnet-5-5", 2, 10, CacheRead: 0.05),
        new("claude-sonnet-5", 2, 10),
        new("claude-sonnet-4-", 3, 15),
        new("claude-3-7-sonnet", 3, 15),
        new("claude-3-5-sonnet", 3, 15),
        new("claude-3-sonnet", 3, 15),
        new("claude-haiku-5-5", 0.1, 0.5, LongPromptOver: 100_000, LongInput: 5, LongOutput: 5),
        new("claude-haiku-4-5", 1, 5),
        new("claude-3-5-haiku", 0.8, 4),
        new("claude-3-haiku", 0.25, 1.25),

        Gpt("gpt-6.3-astra", 8, 40),
        Gpt("gpt-6.2-astra", 8, 40),
        Gpt("gpt-6.2-sol", 2, 10),
        Gpt("gpt-6.1-sol", 2, 10),
        Gpt("gpt-6.1-terra", 1, 5),
        Gpt("gpt-6-luna", 0.1, 0.5, cacheRead: 0.1),
        Gpt("gpt-5.6-terra", 2, 12, cacheRead: 0.1),
        Gpt("gpt-5.6-luna", 0.2, 1.2, cacheRead: 0.1),
    }.OrderByDescending(r => r.Prefix.Length).ToArray();

    /// <summary>Cost of a single request. Null when the model isn't in the table — never guess a rate.</summary>
    public static double? CostUsd(string? model, Usage u)
    {
        if (string.IsNullOrEmpty(model)) return null;
        var rate = Rates.FirstOrDefault(r => model.StartsWith(r.Prefix, StringComparison.OrdinalIgnoreCase));
        if (rate is null) return null;

        var isLong = u.Input + u.CacheCreate + u.CacheRead > rate.LongPromptOver;
        var input = rate.Input * (isLong ? rate.LongInput : 1);
        var output = rate.Output * (isLong ? rate.LongOutput : 1);

        var usd = (u.Input * input
                   + (u.CacheCreate - u.CacheCreate1h) * input * ShortCacheWrite
                   + u.CacheCreate1h * input * LongCacheWrite
                   + u.CacheRead * input * rate.CacheRead
                   + u.Output * output) / 1_000_000;
        return u.IsFast ? usd * FastMode : usd;
    }
}
