using Obliterator.Cli.Commands;
using Obliterator.Cli.Terminal;
using Xunit;

namespace Obliterator.Cli.Tests;

/// <summary>The interactive menu, driven by keys on a virtual screen.</summary>
public class ShellTests
{
    [Fact]
    public void Starts_with_the_banner_and_quits_with_escape()
    {
        using var env = new TestEnv(interactive: true, width: 100, height: 40);
        env.Term.Press(ConsoleKey.Escape);
        Assert.Equal(ExitCodes.Ok, env.Run());
        string screen = env.Term.Screen.Text;
        Assert.Contains("obliterator-cli", screen);
        Assert.Contains("Level", screen);
        Assert.False(env.Term.Screen.MovedAboveScreen);
        Assert.True(env.Term.CursorVisible);
    }

    [Fact]
    public void Ctrl_c_in_a_menu_leaves_cleanly()
    {
        using var env = new TestEnv(interactive: true);
        env.Term.Type("1").Enqueue(KeyPress.Interrupted);
        Assert.Equal(ExitCodes.Ok, env.Run());
        Assert.True(env.Term.CursorVisible);
        Assert.DoesNotContain("Shred files and folders", env.Term.Screen.Lines().LastOrDefault() ?? "");
    }

    [Fact]
    public void Closed_input_ends_the_session()
    {
        using var env = new TestEnv(interactive: true);
        Assert.Equal(ExitCodes.Ok, env.Run());
    }

    [Fact]
    public void Security_level_is_saved()
    {
        using var env = new TestEnv(interactive: true);
        // Main menu item 5, then the 4th level (Strong), then quit.
        env.Term.Type("5").Type("4").Press(ConsoleKey.Escape);
        Assert.Equal(ExitCodes.Ok, env.Run());
        Assert.Equal("dod3", env.FreshStore().Settings.MethodId);
    }

    [Fact]
    public void Typed_paths_are_queued_confirmed_and_shredded()
    {
        using var env = new TestEnv(interactive: true, width: 120, height: 40);
        string f = env.Dir.File("secret.txt", "secret");
        env.Term
            .Type("1")                          // Shred files and folders
            .Type("2").Type(f).Press(ConsoleKey.Enter)   // Type or paste paths
            .Press(ConsoleKey.Enter)            // "Shred 1 item now" is selected
            .Type("y")                          // confirm
            .Type("7")                          // Back
            .Press(ConsoleKey.Escape);          // quit
        Assert.Equal(ExitCodes.Ok, env.Run());
        Assert.False(File.Exists(f));
        Assert.Equal(1, env.FreshStore().Activity.TotalRuns);
        Assert.Contains("Shredded", env.Term.Screen.Text);
    }

    [Fact]
    public void Declining_the_confirmation_keeps_the_files()
    {
        using var env = new TestEnv(interactive: true, width: 120, height: 40);
        string f = env.Dir.File("keep.txt", "keep");
        env.Term.Type("1").Type("2").Type(f).Press(ConsoleKey.Enter).Press(ConsoleKey.Enter).Type("n").Type("7").Press(ConsoleKey.Escape);
        Assert.Equal(ExitCodes.Ok, env.Run());
        Assert.True(File.Exists(f));
        Assert.Equal(0, env.FreshStore().Activity.TotalRuns);
    }

    [Fact]
    public void Browsing_marks_and_shreds()
    {
        using var env = new TestEnv(interactive: true, width: 120, height: 40);
        string folder = env.Dir.Sub("pick");
        string f = env.Dir.File("pick/file.txt", "x");
        env.Term
            .Type("1").Type("1")                // Shred → Browse
            .Type(":").Ctrl(ConsoleKey.U).Type(folder).Press(ConsoleKey.Enter)  // go to the folder
            .Type(" ").Type("d")                // mark the file, done
            .Press(ConsoleKey.Enter).Type("y")  // shred, confirm
            .Type("7").Press(ConsoleKey.Escape);
        Assert.Equal(ExitCodes.Ok, env.Run());
        Assert.False(File.Exists(f));
        Assert.True(Directory.Exists(folder));
    }

    [Fact]
    public void Escape_from_the_browser_undoes_its_marks()
    {
        using var env = new TestEnv(interactive: true, width: 120, height: 40);
        string folder = env.Dir.Sub("pick");
        env.Dir.File("pick/file.txt", "x");
        env.Term
            .Type("1").Type("1")
            .Type(":").Ctrl(ConsoleKey.U).Type(folder).Press(ConsoleKey.Enter)
            .Type(" ").Press(ConsoleKey.Escape)  // mark, then cancel
            .Type("3")                           // "Shred now" is disabled with nothing queued: no effect
            .Type("7").Press(ConsoleKey.Escape);
        Assert.Equal(ExitCodes.Ok, env.Run());
        Assert.True(File.Exists(Path.Combine(folder, "file.txt")));
    }

    [Fact]
    public void Escape_during_a_shred_stops_it()
    {
        using var env = new TestEnv(interactive: true, width: 120, height: 40);
        // Enough data at the slowest level that the stop arrives while it runs.
        var folder = env.Dir.Sub("big");
        var block = new byte[4 << 20];
        Random.Shared.NextBytes(block);
        for (int i = 0; i < 24; i++) File.WriteAllBytes(Path.Combine(folder, $"f{i}.bin"), block);
        env.FreshStore().Update(s => s.MethodId = "gutmann");
        env.Term
            .Type("1").Type("2").Type(folder).Press(ConsoleKey.Enter)
            .Press(ConsoleKey.Enter).Type("y")
            .DuringOperation(KeyPress.Of(ConsoleKey.Escape))
            .Type("7").Press(ConsoleKey.Escape);
        Assert.Equal(ExitCodes.Ok, env.Run());
        Assert.Contains("Stopped", env.Term.Screen.Text);
        Assert.True(Directory.EnumerateFiles(folder).Any(), "some files should be left after stopping");
    }

    [Fact]
    public void Preferences_toggle_with_space()
    {
        using var env = new TestEnv(interactive: true);
        bool verify = env.FreshStore().Settings.Verify;
        env.Term.Type("6").Type(" ").Press(ConsoleKey.Escape).Press(ConsoleKey.Escape);
        Assert.Equal(ExitCodes.Ok, env.Run());
        Assert.Equal(!verify, env.FreshStore().Settings.Verify);
    }

    [Fact]
    public void Bin_screen_shreds_everything_after_confirming()
    {
        using var env = new TestEnv(interactive: true, width: 120, height: 40);
        string a = env.Trash("a.txt", TimeSpan.FromDays(2));
        string b = env.Trash("b.txt", TimeSpan.FromDays(3));
        env.Term.Type("2").Press(ConsoleKey.Enter).Type("y").Press(ConsoleKey.Escape).Press(ConsoleKey.Escape);
        Assert.Equal(ExitCodes.Ok, env.Run());
        Assert.False(File.Exists(a));
        Assert.False(File.Exists(b));
    }

    [Fact]
    public void Help_screen_opens_and_closes()
    {
        using var env = new TestEnv(interactive: true);
        env.Term.Type("?").Type("x").Press(ConsoleKey.Escape);
        Assert.Equal(ExitCodes.Ok, env.Run());
        Assert.Contains("esc", env.Term.Screen.Text);
    }

    [Fact]
    public void Tiny_window_still_works()
    {
        using var env = new TestEnv(interactive: true, width: 30, height: 8);
        env.Term.Type("5").Press(ConsoleKey.Escape).Press(ConsoleKey.Escape);
        Assert.Equal(ExitCodes.Ok, env.Run());
        Assert.False(env.Term.Screen.Wrapped);
        Assert.False(env.Term.Screen.MovedAboveScreen);
    }

    [Fact]
    public void Shred_command_asks_on_a_terminal()
    {
        using var env = new TestEnv(interactive: true);
        string f = env.Dir.File("a.txt");
        env.Term.Type("n");
        Assert.Equal(ExitCodes.NotConfirmed, env.Run("shred", f));
        Assert.True(File.Exists(f));

        env.Term.Type("y");
        Assert.Equal(ExitCodes.Ok, env.Run("shred", f));
        Assert.False(File.Exists(f));
    }
}
