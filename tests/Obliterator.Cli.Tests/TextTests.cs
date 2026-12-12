using Obliterator.Cli.Terminal;
using Xunit;

namespace Obliterator.Cli.Tests;

public class TextTests
{
    [Theory]
    [InlineData("abc", 3)]
    [InlineData("", 0)]
    [InlineData("日本", 4)]
    [InlineData("é", 1)]      // e + combining acute
    [InlineData("👍", 2)]
    [InlineData("\x1b[1mbold\x1b[22m", 4)]
    [InlineData("\x1b[38;2;1;2;3mx\x1b[0m", 1)]
    [InlineData("\x1b]8;;https://x\x1b\\link\x1b]8;;\x1b\\", 4)]
    public void Width_counts_columns_not_chars(string s, int expected)
    {
        Assert.Equal(expected, Text.Width(s));
    }

    [Theory]
    [InlineData("plain name.txt", "plain name.txt")]
    [InlineData("evil\x1b[2Jname", "evil\\e[2Jname")]
    [InlineData("tab\there", "tab\\there")]
    [InlineData("line\nbreak", "line\\nbreak")]
    [InlineData("bell\x07", "bell\\x07")]
    [InlineData("c1\u009b31m", "c1\\x9B31m")]
    [InlineData("gnp.‮exe", "gnp.\\u202Eexe")]
    [InlineData("zero​width", "zero\\u200Bwidth")]
    public void Safe_neutralises_terminal_control(string input, string expected)
    {
        Assert.Equal(expected, Text.Safe(input));
    }

    [Fact]
    public void Safe_keeps_unicode_and_survives_lone_surrogates()
    {
        Assert.Equal("Résumé 日本 👍", Text.Safe("Résumé 日本 👍"));
        string broken = "a\uD800b";
        string safe = Text.Safe(broken);
        Assert.DoesNotContain('\uD800', safe);
        Assert.StartsWith("a", safe);
        Assert.EndsWith("b", safe);
        Assert.Equal("", Text.Safe(null));
    }

    [Theory]
    [InlineData("hello world", 5, "hell…")]
    [InlineData("hello", 5, "hello")]
    [InlineData("hello", 0, "")]
    [InlineData("日本語テキスト", 5, "日本…")]
    public void Truncate_fits_width(string s, int width, string expected)
    {
        string t = Text.Truncate(s, width);
        Assert.Equal(expected, t);
        Assert.True(Text.Width(t) <= width);
    }

    [Fact]
    public void Truncate_keeps_escapes_and_resets_style_after_a_cut()
    {
        string t = Text.Truncate("\x1b[1mbold text here\x1b[22m", 6);
        Assert.Equal(6, Text.Width(t));
        Assert.StartsWith("\x1b[1m", t);
        Assert.EndsWith(Ansi.Reset, t);
    }

    [Fact]
    public void TruncateMiddle_keeps_both_ends_of_a_path()
    {
        string path = "/home/someone/projects/very/deep/folder/structure/file-name.txt";
        string t = Text.TruncateMiddle(path, 30);
        Assert.Equal(30, Text.Width(t));
        Assert.StartsWith("/home", t);
        Assert.EndsWith("file-name.txt", t);
        Assert.Contains("…", t);
        Assert.Equal("short", Text.TruncateMiddle("short", 30));
    }

    [Fact]
    public void Wrap_breaks_on_words_and_splits_long_ones()
    {
        Assert.Equal(["one two", "three"], Text.Wrap("one two three", 8));
        var lines = Text.Wrap("abcdefghijklmnop", 5);
        Assert.All(lines, l => Assert.True(Text.Width(l) <= 5));
        Assert.Equal("abcdefghijklmnop", string.Concat(lines));
        Assert.Equal(["a", "", "b"], Text.Wrap("a\n\nb", 10));
    }

    [Fact]
    public void Pad_and_fit_use_display_width()
    {
        Assert.Equal("日本  ", Text.PadRight("日本", 6));
        Assert.Equal("  日本", Text.PadLeft("日本", 6));
        Assert.Equal(4, Text.Width(Text.Fit("abcdefgh", 4)));
        Assert.Equal(4, Text.Width(Text.Fit("ab", 4)));
    }

    [Fact]
    public void Strip_removes_escape_sequences()
    {
        Assert.Equal("bold", Text.Strip("\x1b[1mbold\x1b[22m"));
    }
}
