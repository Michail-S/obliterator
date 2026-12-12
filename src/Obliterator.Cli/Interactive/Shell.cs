using Obliterator.Cli.Commands;
using Obliterator.Cli.Services;
using Obliterator.Cli.Terminal;
using Obliterator.Cli.UI;
using Obliterator.Core;

namespace Obliterator.Cli.Interactive;

/// <summary>
/// The interactive mode: the banner, then menus for everything the desktop app does. Results are printed into the
/// scrollback above the menu, so the session reads like a transcript. Esc goes back, Ctrl+C quits from anywhere.
/// </summary>
internal sealed partial class Shell
{
    private readonly CliContext _ctx;
    private readonly Ui _ui;
    private readonly List<string> _notices = new();
    private int _mainSelected;

    private Shell(CliContext ctx)
    {
        _ctx = ctx;
        _ui = new Ui(ctx.Term);
    }

    public static int Run(CliContext ctx)
    {
        var shell = new Shell(ctx);
        try
        {
            shell.MainMenu();
        }
        catch (UserQuitException) { }
        finally
        {
            shell._ui.Clear();
        }
        shell._ui.Output.WriteLine();
        shell._ui.Output.Flush();
        return ctx.Signals.Terminating ? ExitCodes.Interrupted : ExitCodes.Ok;
    }

    private void MainMenu()
    {
        var caps = _ctx.Term.Caps;
        _ui.Print(Banner.Render(Banner.Gather(_ctx), _ui.Width, _ui.Height, caps.Colors, caps.Glyphs));
        while (true)
        {
            var s = _ctx.Store.Settings;
            var bin = BinSummary();
            var items = new List<MenuItem<string>>
            {
                new("Shred files and folders", "shred", _queue.Count > 0 ? $"{Format.Count(_queue.Count, "item")} queued" : "browse or type paths"),
                new($"Empty the {Product.BinName}", "bin", bin),
                new("Wipe free space", "free", "make deleted files unrecoverable"),
                new("Autopilot", "autopilot", Policy.Short(s)),
                new("Security level", "level", $"{s.Method.Level} {Theme.G.Dot} {s.Method.LevelName}"),
                new("Preferences", "prefs", "verify, zeros, renames, confirmation"),
                new("Health check", "health", HealthHint(s)),
                new("Activity", "activity", _ctx.Store.Activity.TotalRuns == 0 ? "nothing yet" : $"{Format.Bytes(_ctx.Store.Activity.TotalBytes)} shredded"),
                new("Quit", "quit"),
            };
            bool helpRequested = false;
            var menu = new Menu<string>
            {
                Header = Header("What would you like to do?"),
                Items = items,
                Selected = _mainSelected,
                BackHint = "esc quit",
                ExtraHints = ["? help"],
                OnKey = (key, _) =>
                {
                    if (!key.IsChar('?')) return MenuKeyResult.NotHandled;
                    helpRequested = true;
                    return MenuKeyResult.Choose;
                },
            };
            var choice = menu.Run(_ui);
            _mainSelected = menu.Selected;
            _notices.Clear();
            if (helpRequested) { ShowHelp(); continue; }
            if (choice is null || choice.Value == "quit") return;
            _ui.Clear();
            switch (choice.Value)
            {
                case "shred": ShredScreen(); break;
                case "bin": BinScreen(); break;
                case "free": FreeSpaceScreen(); break;
                case "autopilot": AutopilotScreen(); break;
                case "level": LevelScreen(); break;
                case "prefs": PreferencesScreen(); break;
                case "health": HealthScreen(); break;
                case "activity": ActivityScreen(); break;
            }
            StopIfTerminating();
        }
    }

    // ---- shared helpers ------------------------------------------------------------------------------------

    /// <summary>A screen title, with any notices from the last action under it.</summary>
    private List<string> Header(string title, params string[] extra)
    {
        var lines = new List<string> { "  " + Theme.Title(title) };
        lines.AddRange(extra);
        if (_notices.Count > 0)
        {
            lines.Add("");
            lines.AddRange(_notices);
        }
        return lines;
    }

    private void Notice(string text) => _notices.Add("  " + text);

    /// <summary>Prints into the scrollback above the menus.</summary>
    private void Print(IEnumerable<string> lines)
    {
        _ui.Print(lines);
    }

    /// <summary>A termination signal stops the shell once the current step has finished cleanly.</summary>
    private void StopIfTerminating()
    {
        if (_ctx.Signals.Terminating) throw new UserQuitException();
    }

    /// <summary>
    /// Runs engine work with progress; Esc or Ctrl+C stops it. A termination signal is acted on by the main menu
    /// once the caller has printed the outcome, so a stop never hides a result.
    /// </summary>
    private T Run<T>(string title, Func<ProgressSink, CancellationToken, Task<T>> work)
    {
        _ui.Clear();
        return Operation.Run(_ctx, title, work, new Operation.Options { KeysCancel = true });
    }

    private bool Confirm(string question, IReadOnlyList<string>? context = null) => Prompts.Confirm(_ui, question, context: context);

    private string BinSummary()
    {
        try
        {
            var items = _ctx.Bin.GetItems();
            return items.Count == 0 ? "empty" : $"{Format.Count(items.Count, "item")} {Theme.G.Dot} {Format.Bytes(items.Sum(i => Math.Max(0, i.Size)))}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "can't be read";
        }
    }

    private static string HealthHint(Core.Settings.AppSettings s) => s.LastSelfTest switch
    {
        null => "not run yet",
        { Passed: true } t => "passed " + Format.Ago(t.WhenUtc),
        var t => Theme.Bad("failed " + Format.Ago(t.WhenUtc)),
    };

    /// <summary>A menu of security levels with what each protects against; null if the user backed out.</summary>
    private WipeMethod? PickLevel(string title, string currentId, string? note = null)
    {
        var g = Theme.G;
        var bench = _ctx.Store.Settings.Benchmark;
        var items = WipeMethods.All.Select(m => new MenuItem<WipeMethod>(
            $"{(m.Id == currentId ? g.RadioOn : g.RadioOff)} {m.Level} {m.LevelName}", m,
            Theme.Fold($"{m.Name}, {m.ShortName}"))).ToList();
        var menu = new Menu<WipeMethod>
        {
            Header = Header(title, note is null ? [] : ["  " + Theme.Dim(note)]),
            Items = items,
            Selected = Math.Max(0, WipeMethods.All.ToList().FindIndex(m => m.Id == currentId)),
            Details = item =>
            {
                var m = item.Value;
                int width = Math.Max(20, _ui.Width - 8);
                var lines = new List<string> { "  " + Services.Levels.Bar(m.Level) + "  " + Theme.Bold(Theme.Fold(m.Name)) };
                lines.AddRange(Text.Wrap(Theme.Fold(m.Description), width).Select(l => "    " + l));
                lines.AddRange(Text.Wrap("Stops: " + Theme.Fold(m.Protects), width).Select(l => "    " + Theme.Dim(l)));
                lines.AddRange(Text.Wrap("Like: " + Theme.Fold(m.Equivalent), width).Select(l => "    " + Theme.Dim(l)));
                if (Services.Levels.Estimate(1L << 30, m, false, true, bench) is { } perGb)
                    lines.Add("    " + Theme.Dim($"Takes {perGb} per GB on this machine"));
                return lines;
            },
        };
        var chosen = menu.Run(_ui);
        _ui.Clear();
        return chosen?.Value;
    }

    private void ShowHelp()
    {
        var g = Theme.G;
        int width = _ui.Width;
        var keys = new Table().Add("").Add("").Add("").Add("", flex: true);
        keys.Row(Theme.Accented($"{g.Up}{g.Down} or j k"), "move", Theme.Accented($"enter or {g.Arrow}"), "choose");
        keys.Row(Theme.Accented("1-9"), "choose by number", Theme.Accented($"esc or {g.Left}"), "back");
        keys.Row(Theme.Accented("space"), "mark (in lists)", Theme.Accented("ctrl+c"), "quit");
        var lines = new List<string> { "", "  " + Theme.Title("Keys") };
        lines.AddRange(keys.Render(width, indent: "    ", header: false));
        lines.Add("");
        lines.Add("  " + Theme.Title("Command line"));
        lines.AddRange(Text.Wrap($"Everything here also works as a command, for scripts and servers. '{Product.Command} help' lists them; for example:",
            Math.Max(20, width - 5)).Select(l => "    " + l));
        foreach (var example in new[] { "shred <path>...", "trash empty --older-than 30d", "autopilot run" })
            lines.Add("    " + Theme.Accented(Product.Command + " " + example));
        lines.Add("");
        Print(lines);
    }
}
