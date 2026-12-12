using Obliterator.Cli.Services;
using Obliterator.Cli.Terminal;
using Obliterator.Cli.UI;
using Xunit;

namespace Obliterator.Cli.Tests;

public class LiveRegionTests
{
    [Fact]
    public void Redraw_replaces_the_previous_frame_below_earlier_output()
    {
        var term = new ScriptedTerminal(interactive: true, width: 40, height: 10);
        term.Out.WriteLine("before");
        var region = new LiveRegion(term, term.Out);
        region.Render(["one", "two", "three"]);
        region.Render(["four"]);
        Assert.Equal(["before", "four"], term.Screen.Lines());
        region.Clear();
        Assert.Equal(["before"], term.Screen.Lines());
        Assert.False(term.Screen.MovedAboveScreen);
    }

    [Fact]
    public void Commit_keeps_the_frame_and_starts_a_new_one_below()
    {
        var term = new ScriptedTerminal(interactive: true, width: 40, height: 10);
        var region = new LiveRegion(term, term.Out);
        region.Render(["kept 1", "kept 2"], cursor: (0, 2));
        region.Commit();
        region.Render(["live"]);
        Assert.Equal(["kept 1", "kept 2", "live"], term.Screen.Lines());
    }

    [Fact]
    public void Long_lines_are_cut_so_they_never_wrap()
    {
        var term = new ScriptedTerminal(interactive: true, width: 20, height: 10);
        var region = new LiveRegion(term, term.Out);
        region.Render([new string('x', 50), "日本語日本語日本語日本語日本語"]);
        region.Render(["short"]);
        Assert.False(term.Screen.Wrapped);
        Assert.Equal(["short"], term.Screen.Lines());
    }

    [Fact]
    public void Frames_taller_than_the_window_keep_their_end_and_stay_reachable()
    {
        var term = new ScriptedTerminal(interactive: true, width: 40, height: 6);
        var region = new LiveRegion(term, term.Out);
        var tall = Enumerable.Range(1, 20).Select(i => "line " + i).ToList();
        region.Render(tall);
        region.Render(tall);
        region.Render(["done"]);
        Assert.False(term.Screen.MovedAboveScreen);
        Assert.Equal(["done"], term.Screen.Lines());
    }

    [Fact]
    public void Shrinking_window_still_erases_the_old_frame()
    {
        var term = new ScriptedTerminal(interactive: true, width: 60, height: 20);
        var region = new LiveRegion(term, term.Out);
        region.Render(["a".PadRight(55, 'a'), "b".PadRight(55, 'b')]);
        // The terminal reflows: each old line now takes two rows.
        term.Width = 30;
        region.Render(["after"]);
        Assert.DoesNotContain(term.Screen.Lines(), l => l.Contains("bbbb"));
    }
}

public class MenuTests
{
    private static Menu<int> Make(int count = 3, int disabled = -1) => new()
    {
        Header = ["Pick"],
        Items = Enumerable.Range(0, count).Select(i => new MenuItem<int>("Item " + i, i, enabled: i != disabled)).ToList(),
    };

    [Fact]
    public void Arrows_move_and_enter_picks()
    {
        var term = new ScriptedTerminal(true).Press(ConsoleKey.DownArrow, ConsoleKey.DownArrow, ConsoleKey.UpArrow, ConsoleKey.Enter);
        Assert.Equal(1, Make().Run(new Ui(term))?.Value);
    }

    [Fact]
    public void Movement_skips_disabled_items_and_stops_at_the_ends()
    {
        var term = new ScriptedTerminal(true).Press(ConsoleKey.DownArrow, ConsoleKey.DownArrow, ConsoleKey.DownArrow, ConsoleKey.Enter);
        Assert.Equal(2, Make(disabled: 1).Run(new Ui(term))?.Value);
        term = new ScriptedTerminal(true).Press(ConsoleKey.UpArrow, ConsoleKey.Enter);
        Assert.Equal(0, Make().Run(new Ui(term))?.Value);
    }

    [Fact]
    public void Digits_pick_directly_and_vim_keys_move()
    {
        Assert.Equal(2, Make().Run(new Ui(new ScriptedTerminal(true).Type("3")))?.Value);
        Assert.Equal(1, Make().Run(new Ui(new ScriptedTerminal(true).Type("j").Press(ConsoleKey.Enter)))?.Value);
        Assert.Equal(2, Make().Run(new Ui(new ScriptedTerminal(true).Type("G").Press(ConsoleKey.Enter)))?.Value);
    }

    [Fact]
    public void Digits_are_off_for_long_lists()
    {
        var term = new ScriptedTerminal(true).Type("3").Press(ConsoleKey.Enter);
        Assert.Equal(0, Make(count: 12).Run(new Ui(term))?.Value);
    }

    [Fact]
    public void Escape_goes_back()
    {
        Assert.Null(Make().Run(new Ui(new ScriptedTerminal(true).Press(ConsoleKey.Escape))));
    }

    [Fact]
    public void Ctrl_c_and_closed_input_unwind_and_tidy_the_screen()
    {
        var term = new ScriptedTerminal(true).Enqueue(KeyPress.Interrupted);
        Assert.Throws<UserQuitException>(() => Make().Run(new Ui(term)));
        Assert.Empty(term.Screen.Lines());
        Assert.Throws<UserQuitException>(() => Make().Run(new Ui(new ScriptedTerminal(true))));
    }

    [Fact]
    public void Long_lists_scroll_to_keep_the_selection_visible()
    {
        var term = new ScriptedTerminal(true, width: 60, height: 10);
        for (int i = 0; i < 40; i++) term.Press(ConsoleKey.DownArrow);
        term.Press(ConsoleKey.Escape);
        var menu = Make(count: 50);
        var ui = new Ui(term);
        // Draw the last state before Esc, then check it shows the selection.
        Assert.Null(menu.Run(ui));
        Assert.Equal(40, menu.Selected);
        ui.Draw(MenuLines(menu, ui));
        Assert.Contains(term.Screen.Visible(), l => l.Contains("Item 40"));
        Assert.All(term.Screen.Visible(), l => Assert.True(Text.Width(l) < 60));
    }

    [Fact]
    public void Status_lines_wrap_under_the_text_not_the_mark()
    {
        var lines = Ui.Status("!", "Stopped after 2 s. 1 file shredded; the rest was left in place (the file in progress may be partly overwritten).", 40);
        Assert.True(lines.Count > 1);
        Assert.StartsWith("  ! Stopped", lines[0]);
        Assert.All(lines, l => Assert.True(Text.Width(l) <= 39, l));
        Assert.All(lines.Skip(1), l => Assert.StartsWith("    ", l));
        Assert.Single(Ui.Status("!", new string('a', 300), int.MaxValue)); // a pipe or file gets one line
    }

    [Fact]
    public void Details_give_way_so_the_selection_stays_visible_in_small_windows()
    {
        var menu = new Menu<int>
        {
            Header = ["Title", "a note"],
            Items = Enumerable.Range(0, 7).Select(i => new MenuItem<int>("Level " + i, i)).ToList(),
            Selected = 3,
            Details = _ => Enumerable.Range(0, 12).Select(i => "detail " + i).ToList(),
        };
        foreach (int height in new[] { 8, 12, 15, 20, 40 })
        {
            var term = new ScriptedTerminal(true, width: 40, height: height);
            var ui = new Ui(term);
            ui.Draw(menu.Lines(ui));
            Assert.Contains(term.Screen.Visible(), l => l.Contains("Level 3"));
            Assert.Contains(term.Screen.Visible(), l => l.Contains("enter select"));
            if (height >= 12) Assert.Contains(term.Screen.Visible(), l => l.Contains("Title"));
        }
    }

    private static IReadOnlyList<string> MenuLines(Menu<int> menu, Ui ui) =>
        menu.Lines(ui);
}

public class LineEditorTests
{
    private static LineEditor Edit(string initial = "") => new() { Initial = initial };

    private static string? Run(ScriptedTerminal term, LineEditor? editor = null) => (editor ?? Edit()).Run(new Ui(term));

    [Fact]
    public void Typing_and_editing_keys()
    {
        var term = new ScriptedTerminal(true).Type("helo").Press(ConsoleKey.LeftArrow).Type("l").Press(ConsoleKey.End).Type("!").Press(ConsoleKey.Enter);
        Assert.Equal("hello!", Run(term));

        term = new ScriptedTerminal(true).Type("abc").Press(ConsoleKey.Backspace, ConsoleKey.Home, ConsoleKey.Delete, ConsoleKey.Enter);
        Assert.Equal("b", Run(term));
    }

    [Fact]
    public void Readline_shortcuts()
    {
        var term = new ScriptedTerminal(true).Type("one two three").Ctrl(ConsoleKey.W).Press(ConsoleKey.Enter);
        Assert.Equal("one two ", Run(term));

        term = new ScriptedTerminal(true).Type("one two").Ctrl(ConsoleKey.A).Ctrl(ConsoleKey.K).Type("x").Press(ConsoleKey.Enter);
        Assert.Equal("x", Run(term));

        term = new ScriptedTerminal(true).Type("one two").Ctrl(ConsoleKey.LeftArrow).Ctrl(ConsoleKey.U).Press(ConsoleKey.Enter);
        Assert.Equal("two", Run(term));
    }

    [Fact]
    public void Escape_cancels_and_initial_text_is_editable()
    {
        Assert.Null(Run(new ScriptedTerminal(true).Type("abc").Press(ConsoleKey.Escape)));
        Assert.Equal("start-more", Run(new ScriptedTerminal(true).Type("-more").Press(ConsoleKey.Enter), Edit("start")));
    }

    [Fact]
    public void Validation_keeps_the_editor_open_until_it_passes()
    {
        var editor = new LineEditor { Validate = s => s.Length < 3 ? "Too short" : null };
        var term = new ScriptedTerminal(true).Type("ab").Press(ConsoleKey.Enter).Type("c").Press(ConsoleKey.Enter);
        Assert.Equal("abc", Run(term, editor));
    }

    [Fact]
    public void History_recalls_previous_entries_and_the_draft()
    {
        var history = new List<string> { "first", "second" };
        var editor = new LineEditor { History = history };
        var term = new ScriptedTerminal(true).Type("draft").Press(ConsoleKey.UpArrow, ConsoleKey.UpArrow, ConsoleKey.DownArrow, ConsoleKey.DownArrow, ConsoleKey.Enter);
        Assert.Equal("draft", Run(term, editor));
        Assert.Equal(["first", "second", "draft"], history);
    }

    [Fact]
    public void Combining_marks_and_wide_characters_move_as_one()
    {
        var editor = Edit();
        foreach (char c in "éx") editor.Handle(KeyPress.Of(c));
        editor.Handle(KeyPress.Of(ConsoleKey.LeftArrow));
        editor.Handle(KeyPress.Of(ConsoleKey.LeftArrow));
        Assert.Equal(0, editor.Cursor);
        editor.Handle(KeyPress.Of(ConsoleKey.Delete));
        Assert.Equal("x", editor.Text);
    }

    [Fact]
    public void Pasted_text_is_capped()
    {
        var editor = Edit();
        for (int i = 0; i < 10_000; i++) editor.Handle(KeyPress.Of('a'));
        Assert.Equal(4096, editor.Text.Length);
    }

    [Fact]
    public void Control_characters_are_never_drawn_raw()
    {
        // A folder name offered for editing can contain them on Linux; they're kept but shown as '?'.
        var term = new ScriptedTerminal(true).Press(ConsoleKey.Enter);
        Assert.Equal("a\x1b[2Jb", Run(term, Edit("a\x1b[2Jb")));
        Assert.Contains("a?[2Jb", term.Screen.Text);
    }
}

public class PathCompletionTests
{
    [Fact]
    public void Single_match_completes_with_a_separator_for_folders()
    {
        using var dir = new TempDir();
        dir.Sub("documents");
        dir.File("notes.txt");
        string sep = Path.DirectorySeparatorChar.ToString();
        var r = PathCompletion.Complete(Path.Combine(dir.Path, "doc"));
        Assert.Equal(Path.Combine(dir.Path, "documents") + sep, r.Completed);
        r = PathCompletion.Complete(Path.Combine(dir.Path, "no"));
        Assert.Equal(Path.Combine(dir.Path, "notes.txt"), r.Completed);
    }

    [Fact]
    public void Several_matches_complete_the_common_prefix_and_list_candidates()
    {
        using var dir = new TempDir();
        dir.File("report-2024.pdf");
        dir.File("report-2025.pdf");
        var r = PathCompletion.Complete(Path.Combine(dir.Path, "rep"));
        Assert.Equal(Path.Combine(dir.Path, "report-202"), r.Completed);
        Assert.Equal(2, r.Candidates.Count);
    }

    [Fact]
    public void Hidden_entries_need_a_leading_dot()
    {
        using var dir = new TempDir();
        dir.File(".secret");
        dir.File("visible");
        var r = PathCompletion.Complete(dir.Path + Path.DirectorySeparatorChar);
        Assert.Equal(Path.Combine(dir.Path, "visible"), r.Completed);
        r = PathCompletion.Complete(Path.Combine(dir.Path, "."));
        Assert.Equal(Path.Combine(dir.Path, ".secret"), r.Completed);
    }

    [Fact]
    public void No_match_leaves_the_text_alone()
    {
        using var dir = new TempDir();
        string typed = Path.Combine(dir.Path, "zzz");
        Assert.Equal(typed, PathCompletion.Complete(typed).Completed);
        Assert.Equal("~" + Path.DirectorySeparatorChar, PathCompletion.Complete("~").Completed);
    }

    [Fact]
    public void Tab_in_the_editor_completes()
    {
        using var dir = new TempDir();
        dir.File("unique-name.txt");
        var editor = new LineEditor { CompletePaths = true, Initial = Path.Combine(dir.Path, "uni") };
        var term = new ScriptedTerminal(true).Press(ConsoleKey.Tab, ConsoleKey.Enter);
        Assert.Equal(Path.Combine(dir.Path, "unique-name.txt"), editor.Run(new Ui(term)));
    }
}

public class CheckListTests
{
    private static CheckList<string> Make() => new()
    {
        Items = [("A", null, "a"), ("B", "hint", "b"), ("C", null, "c")],
    };

    [Fact]
    public void Space_toggles_and_enter_returns_ticked_in_order()
    {
        var term = new ScriptedTerminal(true).Press(ConsoleKey.DownArrow, ConsoleKey.DownArrow).Type(" ").Press(ConsoleKey.Home).Type(" ").Press(ConsoleKey.Enter);
        Assert.Equal(["a", "c"], Make().Run(new Ui(term)));
    }

    [Fact]
    public void A_ticks_all_then_none()
    {
        Assert.Equal(["a", "b", "c"], Make().Run(new Ui(new ScriptedTerminal(true).Type("a").Press(ConsoleKey.Enter))));
        Assert.Empty(Make().Run(new Ui(new ScriptedTerminal(true).Type("aa").Press(ConsoleKey.Enter)))!);
    }

    [Fact]
    public void Escape_cancels()
    {
        Assert.Null(Make().Run(new Ui(new ScriptedTerminal(true).Type(" ").Press(ConsoleKey.Escape))));
    }
}

public class FileBrowserTests
{
    [Fact]
    public void Marks_files_and_folders_and_finishes()
    {
        using var dir = new TempDir();
        string sub = dir.Sub("folder");
        dir.File("folder/inside.txt");
        string file = dir.File("zfile.txt");
        var queue = new PathQueue();
        // Starts on the first real entry (the folder): mark it, move down to the file, mark it, done.
        var term = new ScriptedTerminal(true).Type(" ").Type(" ").Type("d");
        Assert.True(new FileBrowser(dir.Path, queue).Run(new Ui(term)));
        Assert.Equal([sub, file], queue.Items);
    }

    [Fact]
    public void Opening_a_folder_and_going_back_up()
    {
        using var dir = new TempDir();
        dir.Sub("folder");
        string inner = dir.File("folder/inside.txt");
        var queue = new PathQueue();
        var browser = new FileBrowser(dir.Path, queue);
        var term = new ScriptedTerminal(true).Press(ConsoleKey.Enter).Type(" ").Press(ConsoleKey.LeftArrow).Type("d");
        Assert.True(browser.Run(new Ui(term)));
        Assert.Equal([inner], queue.Items);
        Assert.Equal(dir.Path, browser.CurrentFolder);
    }

    [Fact]
    public void Filter_narrows_the_list()
    {
        using var dir = new TempDir();
        dir.File("apple.txt");
        string banana = dir.File("banana.txt");
        dir.File("cherry.txt");
        var queue = new PathQueue();
        var term = new ScriptedTerminal(true).Type("/ban").Press(ConsoleKey.Enter).Type(" d");
        Assert.True(new FileBrowser(dir.Path, queue).Run(new Ui(term)));
        Assert.Equal([banana], queue.Items);
    }

    [Fact]
    public void Toggle_all_and_cancel()
    {
        using var dir = new TempDir();
        dir.File("a.txt");
        dir.File("b.txt");
        dir.File(".hidden");
        var queue = new PathQueue();
        var term = new ScriptedTerminal(true).Type("a").Press(ConsoleKey.Escape);
        Assert.False(new FileBrowser(dir.Path, queue).Run(new Ui(term)));
        Assert.Equal(2, queue.Count); // hidden files aren't shown, so they aren't marked
    }

    [Fact]
    public void Names_with_escape_sequences_are_drawn_safely()
    {
        if (OperatingSystem.IsWindows()) return; // Windows file names can't contain control characters
        using var dir = new TempDir();
        dir.File("evil\x1b[2Jname");
        var term = new ScriptedTerminal(true).Press(ConsoleKey.Escape);
        new FileBrowser(dir.Path, new PathQueue()).Run(new Ui(term));
        Assert.DoesNotContain(term.Screen.Lines(), l => l.Contains('\x1b'));
    }

    [Fact]
    public void Starting_folder_that_does_not_exist_falls_back()
    {
        var browser = new FileBrowser(Path.Combine(Path.GetTempPath(), "does-not-exist-" + Guid.NewGuid(), "x"), new PathQueue());
        Assert.NotNull(browser.CurrentFolder);
        Assert.True(Directory.Exists(browser.CurrentFolder));
    }
}

public class KeyHintTests
{
    [Fact]
    public void Hints_wrap_onto_more_lines_instead_of_being_cut()
    {
        string[] hints = ["space mark", "enter open", "<- up", "/ filter", ". hidden", ": go to", "d done", "esc cancel"];
        Assert.Single(Ui.KeyLines(200, hints));
        var narrow = Ui.KeyLines(40, hints);
        Assert.True(narrow.Count > 1);
        Assert.All(narrow, l => Assert.True(Text.Width(l) < 40, l));
        Assert.Equal(hints.Length, narrow.Sum(l => l.Split(Theme.G.Dot).Length));
    }
}

public class TableTests
{
    [Fact]
    public void Columns_align_and_right_align()
    {
        var t = new Table().Add("Name").Add("Size", right: true);
        t.Row("a", "1 B");
        t.Row("longer", "100 KB");
        var lines = t.Render();
        Assert.Equal("  Name      Size", lines[0]);
        Assert.Equal("  a          1 B", lines[1]);
        Assert.Equal("  longer  100 KB", lines[2]);
    }

    [Fact]
    public void Flex_path_column_shrinks_from_the_middle()
    {
        var t = new Table().Add("Path", flex: true, path: true).Add("Size", right: true);
        t.Row("/very/long/path/to/some/deeply/nested/file-name.txt", "1 KB");
        var lines = t.Render(width: 30, header: false);
        Assert.Single(lines);
        Assert.True(Text.Width(lines[0]) <= 30);
        Assert.Contains("file-name.txt", lines[0]);
    }

    [Fact]
    public void Wrapping_column_continues_on_extra_lines()
    {
        var t = new Table().Add("Key").Add("About", flex: true, wrap: true);
        t.Row("k", "a fairly long description that will not fit on one line");
        var lines = t.Render(width: 30, header: false);
        Assert.True(lines.Count > 1);
        Assert.All(lines, l => Assert.True(Text.Width(l) <= 30, l));
        Assert.All(lines, l => Assert.Equal(l.TrimEnd(), l));
    }
}

public class OperationFrameTests
{
    [Fact]
    public void Frame_fits_the_width_at_every_stage()
    {
        var states = new[]
        {
            new OperationState(0, 0, 0, 0, 0, 0, null, null),
            new OperationState(0.5, 512L << 20, 1L << 30, 3, 10, 80e6, "Pass 1 of 3", "/a/very/long/path/that/keeps/going/and/going/file.bin"),
            new OperationState(1, 1L << 30, 1L << 30, 10, 10, 1e9, null, null),
        };
        foreach (int width in new[] { 30, 60, 120 })
            foreach (var s in states)
                foreach (var line in Operation.Frame("Shredding", s, TimeSpan.FromSeconds(5), stopping: false, keysCancel: true, width))
                    Assert.True(Text.Width(line) <= width, $"{width}: '{line}'");
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(0.5, 10)]
    [InlineData(1, 10)]
    [InlineData(0.333, 7)]
    [InlineData(-1, 5)]
    [InlineData(2, 5)]
    public void Bar_is_exactly_its_width(double fraction, int width)
    {
        Assert.Equal(width, Text.Width(Operation.Bar(fraction, width)));
    }

    [Fact]
    public void Plain_progress_line_for_logs()
    {
        var s = new OperationState(0.25, 256, 1024, 1, 4, 100, null, null);
        string line = Operation.Plain("Shredding", s, TimeSpan.FromSeconds(10));
        Assert.Contains("25%", line);
        Assert.DoesNotContain('\x1b', line);
    }
}

public class LogoAndBannerTests
{
    [Theory]
    [InlineData(20)]
    [InlineData(28)]
    public void Logo_renders_square_at_every_colour_depth(int size)
    {
        foreach (var colors in Enum.GetValues<ColorLevel>())
            foreach (var glyphs in new[] { Glyphs.Rich, Glyphs.Basic, Glyphs.Ascii })
            {
                var lines = Logo.Render(size, colors, glyphs);
                Assert.Equal(size / 2, lines.Count);
                Assert.All(lines, l => Assert.True(Text.Width(l) <= size, $"{colors}/{size}: {Text.Width(l)}"));
                if (glyphs == Glyphs.Ascii) Assert.All(lines, l => Assert.True(Text.Strip(l).All(c => c < 128)));
            }
    }

    private static Banner.Facts Facts() => new()
    {
        System = "Ubuntu 24.04 (x64)",
        Host = "user@server",
        Kernel = "6.8.0",
        Level = "2 · Standard (NIST 800-88 Clear)",
        Trash = "3 items · 1 MB",
        Disk = "/ 10 GB free of 50 GB",
        Shredded = "nothing yet",
        Engine = "self-test passed",
    };

    [Theory]
    [InlineData(120, 40)]
    [InlineData(80, 24)]
    [InlineData(64, 22)]
    [InlineData(50, 20)]
    [InlineData(30, 10)]
    public void Banner_adapts_to_the_window(int width, int height)
    {
        var lines = Banner.Render(Facts(), width, height, ColorLevel.TrueColor, Glyphs.Rich);
        Assert.NotEmpty(lines);
        Assert.True(lines.Count < height, $"{lines.Count} lines at height {height}");
        Assert.All(lines, l => Assert.True(Text.Width(l) <= width, $"{width}: {Text.Width(l)} '{Text.Strip(l)}'"));
        Assert.Contains(lines, l => Text.Strip(l).Contains("obliterator-cli"));
    }

    [Fact]
    public void Banner_sanitises_what_it_shows()
    {
        var facts = Facts() with { Host = "evil\x1b]0;title\x07host" };
        var lines = Banner.Render(facts, 120, 40, ColorLevel.None, Glyphs.Rich);
        Assert.DoesNotContain(lines, l => l.Contains('\x07'));
    }
}
