using Obliterator.Cli.Commands;
using Obliterator.Cli.Terminal;
using Xunit;

namespace Obliterator.Cli.Tests;

public class CommandLineTests
{
    private static ParsedArgs Parse(params string[] args) => CommandLine.Parse(Registry.All, args);

    [Fact]
    public void Longest_command_name_wins()
    {
        Assert.Equal("trash empty", Parse("trash", "empty").Command.Name);
        Assert.Equal("trash list", Parse("trash").Command.Name);
        Assert.Equal("trash list", Parse("trash", "list").Command.Name);
        Assert.Equal("levels", Parse("methods").Command.Name);
    }

    [Fact]
    public void Options_and_positionals_are_separated()
    {
        var p = Parse("shred", "-y", "a.txt", "--method", "dod3", "b.txt", "--rename-passes=5");
        Assert.Equal(["a.txt", "b.txt"], p.Positionals);
        Assert.True(p.Has("yes"));
        Assert.Equal("dod3", p.Value("method"));
        Assert.Equal(5, p.Int("rename-passes", 0, 35));
    }

    [Fact]
    public void Short_options_bundle_and_take_attached_values()
    {
        var p = Parse("shred", "-yqmgutmann", "x");
        Assert.True(p.Has("yes"));
        Assert.True(p.Has("quiet"));
        Assert.Equal("gutmann", p.Value("method"));
        Assert.Equal(["x"], p.Positionals);

        p = Parse("shred", "-m", "3", "x");
        Assert.Equal("3", p.Value("method"));
    }

    [Fact]
    public void Double_dash_ends_options_so_paths_can_start_with_a_dash()
    {
        var p = Parse("shred", "-y", "--", "-weird-name", "--yes");
        Assert.Equal(["-weird-name", "--yes"], p.Positionals);
    }

    [Fact]
    public void Single_dash_is_a_positional()
    {
        Assert.Equal(["-"], Parse("shred", "-").Positionals);
    }

    [Fact]
    public void Last_of_a_switch_and_its_no_twin_wins()
    {
        Assert.False(Parse("shred", "--verify", "--no-verify", "x").Switch("verify", true));
        Assert.True(Parse("shred", "--no-verify", "--verify", "x").Switch("verify", false));
        Assert.True(Parse("shred", "x").Switch("verify", true));
        Assert.False(Parse("shred", "x").Switch("verify", false));
        Assert.False(Parse("shred", "--no-verify", "x").Switch("verify", true));
    }

    [Theory]
    [InlineData(new[] { "shred" }, "needs <path>...")]
    [InlineData(new[] { "shred", "--bogus", "x" }, "Unknown option '--bogus'")]
    [InlineData(new[] { "shred", "--verfy", "x" }, "Did you mean '--verify'?")]
    [InlineData(new[] { "shred", "-Z", "x" }, "Unknown option '-Z'")]
    [InlineData(new[] { "shred", "--method" }, "--method needs a value")]
    [InlineData(new[] { "shred", "--yes=1", "x" }, "doesn't take a value")]
    [InlineData(new[] { "levels", "extra" }, "takes no arguments")]
    [InlineData(new[] { "config", "get", "a", "b" }, "Too many arguments")]
    [InlineData(new[] { "shredd", "x" }, "Did you mean 'shred'?")]
    [InlineData(new[] { "trash", "emtpy" }, "Did you mean 'trash empty'?")]
    [InlineData(new[] { "autopilot", "stauts" }, "Did you mean 'autopilot status'?")]
    [InlineData(new[] { "--yes" }, "Options go after the command")]
    public void Usage_errors_explain_themselves(string[] args, string expected)
    {
        var ex = Assert.Throws<UsageException>(() => Parse(args));
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void Int_option_out_of_range_is_a_usage_error()
    {
        var p = Parse("shred", "--rename-passes", "99", "x");
        var ex = Assert.Throws<UsageException>(() => p.Int("rename-passes", 0, 35));
        Assert.Contains("0 to 35", ex.Message);
        Assert.Throws<UsageException>(() => Parse("shred", "--rename-passes", "-1", "x").Int("rename-passes", 0, 35));
        Assert.Throws<UsageException>(() => Parse("shred", "--rename-passes", "1e3", "x").Int("rename-passes", 0, 35));
    }

    [Fact]
    public void Unknown_command_names_are_sanitised_in_messages()
    {
        var ex = Assert.Throws<UsageException>(() => Parse("\x1b]0;pwned\x07"));
        Assert.DoesNotContain('\x1b', ex.Message);
        Assert.DoesNotContain('\x07', ex.Message);
    }

    [Fact]
    public void Globals_are_extracted_anywhere_before_double_dash()
    {
        var args = new List<string> { "shred", "--no-color", "x", "--ascii", "--", "--help" };
        var g = CommandLine.ExtractGlobals(args);
        Assert.Equal(ColorChoice.Never, g.Color);
        Assert.True(g.Ascii);
        Assert.False(g.Help);
        Assert.Equal(["shred", "x", "--", "--help"], args);
    }

    [Fact]
    public void Color_choice_parses()
    {
        Assert.Equal(ColorChoice.Always, CommandLine.ExtractGlobals(["--color=always"]).Color);
        Assert.Equal(ColorChoice.Never, CommandLine.ExtractGlobals(["--colour=never"]).Color);
        Assert.Equal(ColorChoice.Auto, CommandLine.ExtractGlobals(["--color=AUTO"]).Color);
    }

    [Fact]
    public void Color_with_separate_value_consumes_it()
    {
        var args = new List<string> { "--color", "always", "levels" };
        Assert.Equal(ColorChoice.Always, CommandLine.ExtractGlobals(args).Color);
        Assert.Equal(["levels"], args);
    }

    [Fact]
    public void Bad_color_values_are_rejected()
    {
        Assert.Throws<UsageException>(() => CommandLine.ExtractGlobals(["--color=sometimes"]));
        Assert.Throws<UsageException>(() => CommandLine.ExtractGlobals(["--color"]));
    }

    [Theory]
    [InlineData("-h")]
    [InlineData("--help")]
    [InlineData("-?")]
    public void Help_flags(string flag)
    {
        Assert.True(CommandLine.ExtractGlobals([flag]).Help);
    }

    [Fact]
    public void Suggest_tolerates_small_typos_only()
    {
        Assert.Equal("shred", CommandLine.Suggest("shrde", ["shred", "levels"]));
        Assert.Equal("doctor", CommandLine.Suggest("doc", ["shred", "doctor"]));
        Assert.Null(CommandLine.Suggest("xyz", ["shred", "levels"]));
        Assert.Equal(1, CommandLine.Distance("ab", "ba"));
        Assert.Equal(int.MaxValue, CommandLine.Distance(new string('a', 100), "a"));
    }

    [Fact]
    public void Every_command_has_help_and_unique_names()
    {
        var names = Registry.All.SelectMany(c => c.Aliases.Prepend(c.Name)).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        foreach (var c in Registry.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(c.Summary), c.Name);
            Assert.True(c.MaxArgs >= c.MinArgs, c.Name);
            var shorts = c.Options.Where(o => o.Short is not null).Select(o => o.Short).ToList();
            Assert.Equal(shorts.Count, shorts.Distinct().Count());
            Assert.NotEmpty(Registry.ForCommand(c, 80));
        }
    }

    [Fact]
    public void Help_fits_narrow_terminals()
    {
        // Command lines (usage, examples) are left whole so they can be copied; everything else fits.
        static bool IsCommand(string line) => line.TrimStart().StartsWith(Product.Command + " ", StringComparison.Ordinal);
        foreach (int width in new[] { 40, 60, 80, 120 })
        {
            foreach (var line in Registry.Overview(width).Where(l => !IsCommand(l)))
                Assert.True(Text.Width(line) <= width, $"{width}: '{line}'");
            foreach (var c in Registry.All)
                foreach (var line in Registry.ForCommand(c, width).Where(l => !IsCommand(l)))
                    Assert.True(Text.Width(line) <= width, $"{c.Name} at {width}: '{line}'");
        }
    }
}
