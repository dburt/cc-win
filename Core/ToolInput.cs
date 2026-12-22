using System.Text.Json;
using static ClaudeSessions.Json;

namespace ClaudeSessions;

/// <summary>
/// A tool call's arguments as a person would write them: a command as the command, an edit as a
/// diff, anything else as "name: value" lines. In a diff every line starts with '+', '-' or ' ',
/// after a heading line naming the file.
/// </summary>
public readonly record struct ToolInput(string Text, bool IsDiff = false)
{
    public static ToolInput Read(string tool, JsonElement input)
    {
        if (input.ValueKind == JsonValueKind.Undefined) return new("");
        if (input.ValueKind != JsonValueKind.Object) return new(input.ToString());

        var path = Str(input, "file_path");
        if (path is not null && tool == "Write" && Str(input, "content") is { } content)
            return new($"{path}\n{Mark('+', content)}", IsDiff: true);
        if (path is not null && Str(input, "new_string") is not null)
            return new($"{path}{Scope(input)}\n{Edit(input)}", IsDiff: true);
        if (path is not null && tool == "MultiEdit")
            return new(string.Join("\n\n", Items(input, "edits").Select(e => $"{path}{Scope(e)}\n{Edit(e)}")), IsDiff: true);

        var properties = input.EnumerateObject().ToList();
        if (properties is [{ Value.ValueKind: JsonValueKind.String } only]) return new(only.Value.GetString()!);

        var command = Str(input, "command");
        var rest = string.Join("\n", properties.Where(p => command is null || p.Name != "command").Select(Line));
        return new(command is null ? rest : $"{command}\n\n{rest}");
    }

    private static string Line(JsonProperty p)
    {
        if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
        {
            var raw = p.Value.GetRawText();
            return raw.Length <= 80 && !raw.Contains('\n') ? $"{p.Name}: {raw}" : $"{p.Name}:\n{Pretty(p.Value)}";
        }
        var text = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText();
        return text.Contains('\n') ? $"{p.Name}:\n{text}" : $"{p.Name}: {text}";
    }

    private static string Scope(JsonElement edit) => Bool(edit, "replace_all") ? "  (every occurrence)" : "";

    private static string Edit(JsonElement edit)
        => Diff(Str(edit, "old_string") ?? "", Str(edit, "new_string") ?? "");

    /// <summary>Marks every line as added ('+') or removed ('-').</summary>
    public static string Mark(char sign, string text)
        => text.Length == 0 ? "" : string.Join('\n', Lines(text).Select(l => sign + l));

    private static string[] Lines(string text) => text.Length == 0 ? [] : text.ReplaceLineEndings("\n").Split('\n');

    /// <summary>A line diff that keeps the longest run of common lines as context.</summary>
    public static string Diff(string before, string after)
    {
        string[] a = Lines(before), b = Lines(after);

        // A table this size only arises from replacing one long passage with another.
        if ((long)a.Length * b.Length > 1_000_000) return $"{Mark('-', before)}\n{Mark('+', after)}";

        var common = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
            for (var j = b.Length - 1; j >= 0; j--)
                common[i, j] = a[i] == b[j] ? common[i + 1, j + 1] + 1 : Math.Max(common[i + 1, j], common[i, j + 1]);

        var lines = new List<string>();
        for (int i = 0, j = 0; i < a.Length || j < b.Length;)
            if (i < a.Length && j < b.Length && a[i] == b[j]) { lines.Add(" " + a[i]); i++; j++; }
            else if (j == b.Length || (i < a.Length && common[i + 1, j] >= common[i, j + 1])) lines.Add("-" + a[i++]);
            else lines.Add("+" + b[j++]);
        return string.Join('\n', lines);
    }
}
