using System.Globalization;
using Obliterator.Cli.Services;
using Obliterator.Cli.Terminal;
using Obliterator.Cli.UI;
using Obliterator.Core.Settings;

namespace Obliterator.Cli.Commands;

/// <summary>Reading and changing the preferences shared with the desktop app.</summary>
internal static class ConfigCommands
{
    internal sealed record Key(string Name, string Help, string Values, Func<AppSettings, string> Get, Func<string, Action<AppSettings>?> Parse);

    internal static readonly IReadOnlyList<Key> Keys =
    [
        new("method", "Security level for shredding files", "1-6, a level name or a method id",
            s => s.Method.Id, v => Levels.Resolve(v) is { } m ? s => s.MethodId = m.Id : null),
        new("trash-method", $"Security level for the {Product.BinName}", "1-6, a level name or a method id",
            s => s.TrashMethod.Id, v => Levels.Resolve(v) is { } m ? s => s.TrashMethodId = m.Id : null),
        new("verify", "Read the last pass back to check it", "on or off",
            s => OnOff(s.Verify), v => ParseBool(v) is { } b ? s => s.Verify = b : null),
        new("zero-finish", "Finish with a pass of zeros", "on or off",
            s => OnOff(s.ZeroFinish), v => ParseBool(v) is { } b ? s => s.ZeroFinish = b : null),
        new("rename-passes", "Times to rename each item before deleting it", "0-35",
            s => Math.Clamp(s.RenamePasses, 0, 35).ToString(CultureInfo.InvariantCulture),
            v => int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n is >= 0 and <= 35 ? s => s.RenamePasses = n : null),
        new("confirm", "Ask before shredding in the interactive menu", "on or off",
            s => OnOff(s.ConfirmBeforeShred), v => ParseBool(v) is { } b ? s => s.ConfirmBeforeShred = b : null),
    ];

    public static CommandSpec List { get; } = new()
    {
        Name = "config list",
        Aliases = ["config"],
        Summary = "Show the preferences",
        Options = [Opt.Json],
        Run = RunList,
    };

    public static CommandSpec Get { get; } = new()
    {
        Name = "config get",
        Summary = "Print one preference",
        Arguments = "<key>",
        MinArgs = 1,
        MaxArgs = 1,
        Run = RunGet,
    };

    public static CommandSpec Set { get; } = new()
    {
        Name = "config set",
        Summary = "Change a preference",
        Arguments = "<key> <value>",
        MinArgs = 2,
        MaxArgs = 2,
        Description = "Keys: " + string.Join(", ", Keys.Select(k => k.Name)) + ". Run 'config list' to see what each one does.",
        Examples = ["obliterator-cli config set method strong", "obliterator-cli config set verify off"],
        Run = RunSet,
    };

    public static CommandSpec PathCommand { get; } = new()
    {
        Name = "config path",
        Summary = "Print where the preferences are stored",
        Run = (ctx, _) => { ctx.Line(ctx.Store.SettingsPath); return ExitCodes.Ok; },
    };

    private static string OnOff(bool value) => value ? "on" : "off";

    internal static bool? ParseBool(string v) => v.Trim().ToLowerInvariant() switch
    {
        "on" or "true" or "yes" or "1" or "enable" or "enabled" => true,
        "off" or "false" or "no" or "0" or "disable" or "disabled" => false,
        _ => null,
    };

    private static Key Find(string name, string command) =>
        Keys.FirstOrDefault(k => k.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
        ?? throw new UsageException($"Unknown key '{Text.Safe(name)}'." +
                                    (CommandLine.Suggest(name, Keys.Select(k => k.Name)) is { } s ? $" Did you mean '{s}'?" : $" Keys: {string.Join(", ", Keys.Select(k => k.Name))}."), command);

    private static int RunList(CliContext ctx, ParsedArgs args)
    {
        var s = ctx.Store.Settings;
        if (args.Has("json"))
        {
            Json.Write(ctx.Term.Out, w =>
            {
                w.WriteStartObject();
                foreach (var key in Keys) w.WriteString(key.Name, key.Get(s));
                w.WriteString("autopilot", Policy.Command(s));
                w.WriteEndObject();
            });
            return ExitCodes.Ok;
        }
        var table = new Table().Add("Key").Add("Value").Add("", flex: true);
        foreach (var key in Keys) table.Row(key.Name, Theme.Accented(key.Get(s)), Theme.Dim(key.Help));
        table.Row("autopilot", Theme.Accented(Policy.Command(s)), Theme.Dim("Change with 'autopilot set'"));
        var lines = table.Render(Shared.Width(ctx));
        lines.Add("");
        lines.Add("  " + Theme.Dim("Stored in " + Text.Safe(ctx.Store.SettingsPath)));
        Shared.Print(ctx, lines);
        return ExitCodes.Ok;
    }

    private static int RunGet(CliContext ctx, ParsedArgs args)
    {
        string name = args.Positionals[0];
        if (name.Equals("autopilot", StringComparison.OrdinalIgnoreCase)) ctx.Line(Policy.Command(ctx.Store.Settings));
        else ctx.Line(Find(name, "config get").Get(ctx.Store.Settings));
        return ExitCodes.Ok;
    }

    private static int RunSet(CliContext ctx, ParsedArgs args)
    {
        string name = args.Positionals[0], value = args.Positionals[1];
        if (name.Equals("autopilot", StringComparison.OrdinalIgnoreCase))
            throw new UsageException("Use 'autopilot set' to change the autopilot.", "config set");
        var key = Find(name, "config set");
        var change = key.Parse(value) ?? throw new UsageException($"'{Text.Safe(value)}' isn't a valid {key.Name}: use {key.Values}.", "config set");
        if (!ctx.UpdateSettings(change))
        {
            ctx.Error($"Couldn't save {Text.Safe(ctx.Store.SettingsPath)}.");
            return ExitCodes.Failed;
        }
        ctx.Line($"{key.Name} = {key.Get(ctx.Store.Settings)}");
        return ExitCodes.Ok;
    }
}
