using System.Text.Json;

namespace ClaudeSessions.Tests;

public class ToolInputTests
{
    private static ToolInput Read(string tool, string json) => ToolInput.Read(tool, JsonDocument.Parse(json).RootElement);

    [Theory]
    [InlineData("""{"command":"echo \"hi\"\nls"}""", "echo \"hi\"\nls")]
    [InlineData("""{"description":"List","command":"ls","timeout":5000}""", "ls\n\ndescription: List\ntimeout: 5000")]
    [InlineData("""{"title":"T","body":"one\ntwo","tags":["a","b"]}""", "title: T\nbody:\none\ntwo\ntags: [\"a\",\"b\"]")]
    [InlineData("""{"on":true}""", "on: true")]
    [InlineData("{}", "")]
    public void Reads_as_text(string json, string expected) => Assert.Equal(new ToolInput(expected), Read("Bash", json));

    [Fact]
    public void An_edit_is_a_diff_that_keeps_common_lines()
        => Assert.Equal(new ToolInput("a.cs\n one\n-two\n+2\n three\n+four", IsDiff: true),
                        Read("Edit", """{"file_path":"a.cs","old_string":"one\ntwo\nthree","new_string":"one\n2\nthree\nfour","replace_all":false}"""));

    [Fact]
    public void Replacing_everywhere_says_so()
        => Assert.StartsWith("a.cs  (every occurrence)\n", Read("Edit", """{"file_path":"a.cs","old_string":"x","new_string":"y","replace_all":true}""").Text);

    [Fact]
    public void Several_edits_are_shown_in_turn()
        => Assert.Equal("a\n-x\n+y\n\na\n-p",
                        Read("MultiEdit", """{"file_path":"a","edits":[{"old_string":"x","new_string":"y"},{"old_string":"p","new_string":""}]}""").Text);

    [Fact]
    public void A_written_file_is_all_additions()
        => Assert.Equal(new ToolInput("a.txt\n+one\n+two", IsDiff: true), Read("Write", """{"file_path":"a.txt","content":"one\ntwo"}"""));

    [Fact]
    public void Diffing_very_long_text_gives_up_on_common_lines()
    {
        var many = string.Join('\n', Enumerable.Range(0, 1100));
        Assert.Equal(2200, ToolInput.Diff(many, many).Split('\n').Length);
    }
}
