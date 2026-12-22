using System.Text.Encodings.Web;
using System.Text.Json;

namespace ClaudeSessions;

/// <summary>Tolerant reads: a missing or differently typed property is just absent.</summary>
internal static class Json
{
    /// <summary>The default encoder writes ', &lt; and é as \u escapes, which are unreadable and unsearchable.</summary>
    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string? Str(JsonElement o, string name)
        => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static bool Bool(JsonElement o, string name)
        => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    public static long Num(JsonElement o, string name)
        => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;

    public static JsonElement? Obj(JsonElement o, string name)
        => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    public static IEnumerable<JsonElement> Items(JsonElement o, string name)
        => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];

    public static string Pretty(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Undefined) return "";
        try { return JsonSerializer.Serialize(e, Indented); }
        catch { return e.ToString(); }
    }

    /// <summary>Collapses whitespace onto one line and caps the length, for collapsed rows.</summary>
    public static string Single(string s)
    {
        s = string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return s.Length > 200 ? s[..200] + "…" : s;
    }
}
