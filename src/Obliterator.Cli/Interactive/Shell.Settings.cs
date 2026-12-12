using System.Globalization;
using Obliterator.Cli.Commands;
using Obliterator.Cli.Services;
using Obliterator.Cli.Terminal;
using Obliterator.Cli.UI;
using Obliterator.Core;
using Obliterator.Core.Settings;

namespace Obliterator.Cli.Interactive;

internal sealed partial class Shell
{
    /// <summary>Saves a change, noting it when it worked and saying so when the file couldn't be written.</summary>
    private void Save(Action<AppSettings> change, string done)
    {
        if (_ctx.UpdateSettings(change)) Notice($"{Theme.CheckMark} {done}");
        else Notice($"{Theme.CrossMark} Couldn't save {Text.Safe(_ctx.Store.SettingsPath)}.");
    }

    private void AutopilotScreen()
    {
        int? selected = null;
        while (true)
        {
            var s = _ctx.Store.Settings;
            var g = Theme.G;
            bool desktop = UserScope.IsDesktopAppRunning();
            List<Core.Trash.TrashItem> due;
            try { due = AutopilotCommands.Due(_ctx.Bin.GetItems(), s, DateTime.UtcNow); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { due = []; }
            DateTime? next = s.TrashMode == TrashMode.Interval ? (s.LastIntervalRunUtc ?? DateTime.UtcNow) + s.TrashSpan() : null;

            string Radio(TrashMode mode) => s.TrashMode == mode ? Theme.Accented(g.RadioOn) : g.RadioOff;
            string age = Ages.Format(s.TrashAmount, s.TrashUnit);
            var items = new List<MenuItem<string>>
            {
                new($"{Radio(TrashMode.Off)} Off", "off", $"leave the {Product.BinName} alone"),
                new($"{Radio(TrashMode.Instant)} Shred instantly", "instant", "everything deleted from now on"),
                new($"{Radio(TrashMode.OlderThan)} Shred after a while", "older", s.TrashMode == TrashMode.OlderThan ? "after " + age : "e.g. after 7 days"),
                new($"{Radio(TrashMode.Interval)} Empty on a schedule", "every", s.TrashMode == TrashMode.Interval ? "every " + age : "e.g. every day"),
                new("Level for the bin", "level", $"{s.TrashMethod.Level} {g.Dot} {s.TrashMethod.LevelName}"),
                new("Apply it now", "now", due.Count > 0 ? Format.Count(due.Count, "item") + " due" : "nothing due", s.TrashMode != TrashMode.Off && due.Count > 0),
                new("Back", "back"),
            };
            var menu = new Menu<string>
            {
                Header = Header("Autopilot", ["", .. AutopilotCommands.StatusLines(s, desktop, due, next)]),
                Items = items,
                Selected = selected ?? (int)s.TrashMode,
            };
            var choice = menu.Run(_ui);
            selected = menu.Selected;
            _notices.Clear();
            if (choice is null || choice.Value == "back") { _ui.Clear(); return; }

            var before = s.TrashMode;
            switch (choice.Value)
            {
                case "off":
                    Save(x => x.SetTrashMode(TrashMode.Off, DateTime.UtcNow), "Autopilot off.");
                    break;
                case "instant":
                    _ui.Clear();
                    if (Confirm($"Shred everything deleted to the {Product.BinName} from now on, within seconds? Nothing could be restored."))
                        Save(x => x.SetTrashMode(TrashMode.Instant, DateTime.UtcNow), "Autopilot: shred instantly.");
                    break;
                case "older" or "every":
                    bool older = choice.Value == "older";
                    var mode = older ? TrashMode.OlderThan : TrashMode.Interval;
                    string initial = s.TrashMode == mode ? Ages.Compact(s.TrashAmount, s.TrashUnit) : older ? "7d" : "1d";
                    if (AskAge(older ? "Shred items once they have been in the bin for how long?" : "Empty the bin how often?", initial) is { } span)
                    {
                        Save(x => { x.TrashAmount = span.Amount; x.TrashUnit = span.Unit; x.SetTrashMode(mode, DateTime.UtcNow); },
                            "Autopilot: " + Policy.Describe(new AppSettings { TrashMode = mode, TrashAmount = span.Amount, TrashUnit = span.Unit }) + ".");
                    }
                    break;
                case "level":
                    if (PickLevel($"Level for the {Product.BinName}", s.TrashMethodId, "Used by the autopilot and when emptying the bin.") is { } m)
                        Save(x => x.TrashMethodId = m.Id, $"Bin level: {m.Level} {g.Dot} {m.LevelName}.");
                    break;
                case "now":
                    ShredBin(due);
                    break;
            }
            var after = _ctx.Store.Settings.TrashMode;
            if (after != before && after != TrashMode.Off && !UserScope.IsDesktopAppRunning())
                Notice(Theme.Dim($"It applies while the desktop app or '{Product.Command} autopilot run' is running."));
            StopIfTerminating();
        }
    }

    private void LevelScreen()
    {
        var s = _ctx.Store.Settings;
        var chosen = PickLevel("Security level", s.MethodId, $"For shredding files. The {Product.BinName} has its own, under Autopilot.");
        if (chosen is null || chosen.Id == s.MethodId) return;
        Save(x => x.MethodId = chosen.Id, $"Security level: {chosen.Level} {Theme.G.Dot} {chosen.LevelName}.");
        _shredLevel = null;
    }

    private void PreferencesScreen()
    {
        int selected = 0;
        while (true)
        {
            var s = _ctx.Store.Settings;
            var g = Theme.G;
            string Box(bool on) => on ? Theme.Accented(g.Marked) : Theme.Dim(g.Unmarked);
            var items = new List<MenuItem<string>>
            {
                new($"{Box(s.Verify)} Verify after writing", "verify", s.Verify ? "on" : "off"),
                new($"{Box(s.ZeroFinish)} Finish with a pass of zeros", "zero", s.ZeroFinish ? "on" : "off"),
                new($"{Box(s.ConfirmBeforeShred)} Ask before shredding", "confirm", s.ConfirmBeforeShred ? "on" : "off"),
                new($"{new string(' ', Text.Width(g.Marked))} Rename before deleting", "rename",
                    Format.Count(Math.Clamp(s.RenamePasses, 0, 35), "time")),
                new("Back", "back"),
            };
            var help = new Dictionary<string, string>
            {
                ["verify"] = "Reads the last pass back and compares it, so a failing drive can't silently skip a write. Costs one extra read.",
                ["zero"] = "Adds a final pass of zeros, so the space looks empty rather than random. One extra write.",
                ["confirm"] = "Shows what will be shredded and asks first. The command line always asks unless given --yes.",
                ["rename"] = "Renames each item to random names before deleting it, so its name doesn't linger in the file table.",
                ["back"] = "",
            };
            var menu = new Menu<string>
            {
                Header = Header("Preferences", "  " + Theme.Dim("Shared with the desktop app: " + Text.Safe(_ctx.Store.SettingsPath))),
                Items = items,
                Selected = selected,
                ExtraHints = ["space toggle"],
                OnKey = (key, _) => key.IsChar(' ') ? MenuKeyResult.Choose : MenuKeyResult.NotHandled,
                Details = item => Text.Wrap(help[item.Value], Math.Max(20, _ui.Width - 6)).Select(l => "  " + Theme.Dim(l)).ToList(),
            };
            var choice = menu.Run(_ui);
            selected = menu.Selected;
            _notices.Clear();
            if (choice is null || choice.Value == "back") { _ui.Clear(); return; }
            switch (choice.Value)
            {
                case "verify": Save(x => x.Verify = !x.Verify, "Verify after writing: " + (!s.Verify ? "on." : "off.")); break;
                case "zero": Save(x => x.ZeroFinish = !x.ZeroFinish, "Finish with zeros: " + (!s.ZeroFinish ? "on." : "off.")); break;
                case "confirm": Save(x => x.ConfirmBeforeShred = !x.ConfirmBeforeShred, "Ask before shredding: " + (!s.ConfirmBeforeShred ? "on." : "off.")); break;
                case "rename":
                    var editor = new LineEditor
                    {
                        Header = Header("Rename each item how many times before deleting it?"),
                        Prompt = "Times",
                        Initial = Math.Clamp(s.RenamePasses, 0, 35).ToString(CultureInfo.InvariantCulture),
                        Validate = t => int.TryParse(t.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n is >= 0 and <= 35 ? null : "A whole number from 0 to 35.",
                        Footer = [Ui.Keys("enter ok", "esc back")],
                    };
                    string? text = editor.Run(_ui);
                    _ui.Clear();
                    if (text is not null && int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int passes))
                        Save(x => x.RenamePasses = passes, $"Rename before deleting: {Format.Count(passes, "time")}.");
                    break;
            }
        }
    }
}
