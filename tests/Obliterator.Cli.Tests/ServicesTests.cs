using Obliterator.Cli.Services;
using Obliterator.Cli.Terminal;
using Obliterator.Core.Settings;
using Xunit;

namespace Obliterator.Cli.Tests;

public class AgesTests
{
    [Theory]
    [InlineData("30m", 30, TimeUnitKind.Minutes)]
    [InlineData("12h", 12, TimeUnitKind.Hours)]
    [InlineData("7d", 7, TimeUnitKind.Days)]
    [InlineData("2w", 14, TimeUnitKind.Days)]
    [InlineData("7 days", 7, TimeUnitKind.Days)]
    [InlineData(" 1 Hour ", 1, TimeUnitKind.Hours)]
    [InlineData("10000d", 10000, TimeUnitKind.Days)]
    public void Parses(string text, int amount, TimeUnitKind unit)
    {
        Assert.True(Ages.TryParse(text, out int a, out var u, out string error), error);
        Assert.Equal(amount, a);
        Assert.Equal(unit, u);
    }

    [Theory]
    [InlineData("", "isn't an age")]
    [InlineData("d", "isn't an age")]
    [InlineData("-3d", "isn't an age")]
    [InlineData("7", "needs a unit")]
    [InlineData("3x", "Unknown unit")]
    [InlineData("0d", "out of range")]
    [InlineData("10001d", "out of range")]
    [InlineData("1500w", "out of range")]
    [InlineData("99999999999999999999d", "isn't an age")]
    [InlineData("٣d", "isn't an age")] // Arabic-Indic digit: only ASCII digits count
    public void Rejects(string text, string message)
    {
        Assert.False(Ages.TryParse(text, out _, out _, out string error));
        Assert.Contains(message, error);
    }

    [Fact]
    public void Compact_round_trips()
    {
        foreach (var unit in Enum.GetValues<TimeUnitKind>())
        {
            Assert.True(Ages.TryParse(Ages.Compact(5, unit), out int a, out var u, out _));
            Assert.Equal((5, unit), (a, u));
        }
        Assert.Equal("1 day", Ages.Format(1, TimeUnitKind.Days));
        Assert.Equal("1,500 minutes", Ages.Format(1500, TimeUnitKind.Minutes));
    }
}

public class LevelsTests
{
    [Theory]
    [InlineData("dod3", "dod3")]
    [InlineData("DOD3", "dod3")]
    [InlineData("4", "dod3")]
    [InlineData("strong", "dod3")]
    [InlineData("1", "zero")]
    [InlineData("Maximum", "gutmann")]
    [InlineData("5", "dod7")]
    [InlineData(" nist ", "nist")]
    public void Resolves(string text, string id)
    {
        Assert.Equal(id, Levels.Resolve(text)?.Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("7")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("dod")]
    [InlineData("gutman")]
    public void Never_guesses(string? text)
    {
        Assert.Null(Levels.Resolve(text));
    }

    [Fact]
    public void Duration_wording()
    {
        Assert.Equal("under a second", Levels.About(TimeSpan.FromMilliseconds(300)));
        Assert.StartsWith("about ", Levels.About(TimeSpan.FromMinutes(4)));
        Assert.Equal("more than 99 days", Levels.About(TimeSpan.FromDays(400)));
    }
}

public class PathArgsTests
{
    [Fact]
    public void Home_expands_only_for_bare_tilde_or_tilde_slash()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(home, PathArgs.ExpandHome("~"));
        Assert.Equal(Path.Join(home, "x"), PathArgs.ExpandHome("~/x"));
        Assert.Equal("~bob/x", PathArgs.ExpandHome("~bob/x"));
        Assert.Equal("a~", PathArgs.ExpandHome("a~"));
    }

    [Fact]
    public void Split_keeps_an_existing_path_with_spaces_whole()
    {
        using var dir = new TempDir();
        string f = dir.File("with space.txt");
        Assert.Equal([f], PathArgs.SplitInput(f));
        Assert.Equal([f], PathArgs.SplitInput("\"" + f + "\""));
        Assert.Equal([f], PathArgs.SplitInput("  '" + f + "'  "));
    }

    [Fact]
    public void Split_breaks_words_and_honours_quotes()
    {
        Assert.Equal(["a", "b c", "d"], PathArgs.SplitInput("a \"b c\" d"));
        Assert.Equal(["x y", "z"], PathArgs.SplitInput("'x y' z"));
        Assert.Empty(PathArgs.SplitInput("   "));
    }

    [Fact]
    public void Split_accepts_file_uris()
    {
        using var dir = new TempDir();
        string f = dir.File("u.txt");
        Assert.Equal([f], PathArgs.SplitInput(new Uri(f).AbsoluteUri));
    }

    [Fact]
    public void Wildcards_expand_on_windows_only_in_the_last_part()
    {
        using var dir = new TempDir();
        dir.File("a1.log");
        dir.File("a2.log");
        dir.File("b.txt");
        var result = PathArgs.ExpandWildcards([Path.Combine(dir.Path, "a*.log"), Path.Combine(dir.Path, "*.none")], out var unmatched);
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(2, result.Count);
            Assert.All(result, r => Assert.EndsWith(".log", r));
            Assert.Single(unmatched);
        }
        else
        {
            // Shells expand wildcards on Unix; a '*' that reaches us is part of a real name.
            Assert.Equal(2, result.Count);
            Assert.Empty(unmatched);
        }
    }
}

public class PathQueueTests
{
    [Fact]
    public void Folder_covers_its_contents_both_ways()
    {
        using var dir = new TempDir();
        string folder = dir.Sub("f");
        string inner = dir.File("f/inner.txt");
        var q = new PathQueue();

        Assert.Equal(PathQueue.Result.Added, q.Add(inner, out _));
        Assert.Equal(PathQueue.Result.Added, q.Add(folder, out _));
        Assert.Equal([folder], q.Items);   // the folder replaced what it contains
        Assert.Equal(PathQueue.Result.Covered, q.Add(inner, out string? by));
        Assert.Equal(folder, by);
        Assert.Equal(PathQueue.Result.AlreadyQueued, q.Add(folder, out _));
    }

    [Fact]
    public void Protected_places_are_refused()
    {
        var q = new PathQueue();
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(PathQueue.Result.Refused, q.Add(home, out string? why));
        Assert.False(string.IsNullOrEmpty(why));
        Assert.Equal(PathQueue.Result.Refused, q.Add(Path.GetPathRoot(Path.GetTempPath())!, out _));
        Assert.Equal(0, q.Count);
    }

    [Fact]
    public void Prune_drops_what_is_gone()
    {
        using var dir = new TempDir();
        string a = dir.File("a.txt"), b = dir.File("b.txt");
        var q = new PathQueue();
        q.Add(a, out _);
        q.Add(b, out _);
        File.Delete(a);
        Assert.Equal(1, q.Prune());
        Assert.Equal([b], q.Items);
        Assert.True(q.Remove(b));
        Assert.False(q.Remove(b));
    }
}

public class ShredPlanTests
{
    [Fact]
    public void Measures_dedupes_and_drops_nested_targets()
    {
        using var dir = new TempDir();
        string folder = dir.Sub("tree");
        dir.File("tree/a.bin", new string('x', 1000));
        dir.File("tree/sub/b.bin", new string('y', 24));
        string single = dir.File("single.txt", "12345");

        var plan = ShredPlan.Build([folder, Path.Combine(folder, "a.bin"), single, single, Path.Combine(dir.Path, "missing")]);

        Assert.Equal(2, plan.Items.Count);
        var tree = plan.Items.Single(i => i.IsDirectory);
        Assert.Equal(1024, tree.Bytes);
        Assert.Equal(2, tree.Files);
        Assert.Equal(1029, plan.Bytes);
        Assert.Equal(3, plan.Files);
        Assert.Single(plan.Missing);
        Assert.Empty(plan.Refused);
    }

    [Fact]
    public void Refuses_protected_targets()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var plan = ShredPlan.Build([home]);
        Assert.Empty(plan.Items);
        Assert.Single(plan.Refused);
    }

    [Fact]
    public void Links_are_counted_but_never_followed()
    {
        using var dir = new TempDir();
        string target = dir.Sub("target");
        dir.File("target/big.bin", new string('z', 5000));
        string link = Path.Combine(dir.Path, "link");
        try { Directory.CreateSymbolicLink(link, target); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; } // no symlink privilege
        var plan = ShredPlan.Build([link]);
        var item = Assert.Single(plan.Items);
        Assert.True(item.IsLink);
        Assert.Equal(0, item.Bytes);
    }

    [Fact]
    public void Measuring_can_be_cancelled()
    {
        using var dir = new TempDir();
        string folder = dir.Sub("tree");
        dir.File("tree/a.bin");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => ShredPlan.Build([folder], cts.Token));
    }
}

public class TerminalCapsTests
{
    private static TerminalCaps Detect(bool tty, string? term, ColorChoice choice = ColorChoice.Auto, bool windows = false, bool vt = true,
        Dictionary<string, string>? env = null, bool ascii = false)
    {
        var vars = env ?? new Dictionary<string, string>();
        if (term is not null) vars["TERM"] = term;
        var facts = new TerminalFacts(windows, tty, tty, tty, vt, k => vars.TryGetValue(k, out var v) ? v : null);
        return TerminalCaps.Detect(facts, choice, ascii);
    }

    [Fact]
    public void Redirected_output_is_plain()
    {
        var caps = Detect(tty: false, "xterm-256color");
        Assert.Equal(ColorLevel.None, caps.Colors);
        Assert.False(caps.Styles);
        Assert.False(caps.CursorControl);
    }

    [Fact]
    public void Dumb_terminal_gets_no_escapes()
    {
        var caps = Detect(tty: true, "dumb");
        Assert.False(caps.CursorControl);
        Assert.False(caps.Styles);
    }

    [Fact]
    public void No_color_turns_colour_off_but_keeps_cursor_control()
    {
        var caps = Detect(tty: true, "xterm-256color", env: new() { ["NO_COLOR"] = "1" });
        Assert.Equal(ColorLevel.None, caps.Colors);
        Assert.True(caps.CursorControl);
    }

    [Fact]
    public void Color_depth_is_detected()
    {
        Assert.Equal(ColorLevel.TrueColor, Detect(true, "xterm-256color", env: new() { ["COLORTERM"] = "truecolor" }).Colors);
        Assert.Equal(ColorLevel.Ansi256, Detect(true, "xterm-256color").Colors);
        Assert.Equal(ColorLevel.TrueColor, Detect(true, null, windows: true).Colors);
    }

    [Fact]
    public void Windows_without_virtual_terminal_draws_plainly()
    {
        var caps = Detect(tty: true, null, windows: true, vt: false);
        Assert.False(caps.CursorControl);
        Assert.Equal(ColorLevel.None, caps.Colors);
    }

    [Fact]
    public void Always_forces_colour_into_pipes_and_never_removes_it()
    {
        Assert.NotEqual(ColorLevel.None, Detect(false, null, ColorChoice.Always).Colors);
        Assert.Equal(ColorLevel.None, Detect(true, "xterm-256color", ColorChoice.Never).Colors);
    }

    [Fact]
    public void Ascii_can_be_forced()
    {
        Assert.Same(Glyphs.Ascii, Detect(true, "xterm-256color", ascii: true).Glyphs);
        Assert.Same(Glyphs.Ascii, Detect(true, "xterm-256color", env: new() { ["OBLITERATOR_ASCII"] = "1" }).Glyphs);
        Assert.Same(Glyphs.Ascii, Detect(true, "dumb").Glyphs);
    }
}
