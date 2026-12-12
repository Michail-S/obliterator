using Obliterator.Cli.Terminal;

namespace Obliterator.Cli.Commands;

/// <summary>Process exit codes, documented in the help.</summary>
internal static class ExitCodes
{
    public const int Ok = 0;
    /// <summary>The operation failed, or finished with errors.</summary>
    public const int Failed = 1;
    /// <summary>The command line was wrong.</summary>
    public const int Usage = 2;
    /// <summary>Confirmation was needed and not given (declined, or no --yes without a terminal).</summary>
    public const int NotConfirmed = 3;
    /// <summary>Stopped by Ctrl+C or a termination signal.</summary>
    public const int Interrupted = 130;
}

/// <summary>A mistake in the command line; reported with a pointer to the command's help.</summary>
internal sealed class UsageException(string message, string? command = null) : Exception(message)
{
    public string? Command { get; } = command;
}

internal sealed record OptionSpec(string Long, char? Short, string Help, string? Value = null)
{
    public bool TakesValue => Value is not null;

    public string Display =>
        (Short is { } s ? "-" + s + ", " : "    ") + "--" + Long + (Value is null ? "" : " <" + Value + ">");
}

internal sealed class CommandSpec
{
    /// <summary>The words that select the command, e.g. "trash empty".</summary>
    public required string Name { get; init; }
    public required string Summary { get; init; }
    /// <summary>Positional arguments as shown in the usage line, e.g. "&lt;path&gt;...".</summary>
    public string Arguments { get; init; } = "";
    public string? Description { get; init; }
    public IReadOnlyList<OptionSpec> Options { get; init; } = [];
    public int MinArgs { get; init; }
    public int MaxArgs { get; init; }
    public IReadOnlyList<string> Examples { get; init; } = [];
    public IReadOnlyList<string> Aliases { get; init; } = [];
    public required Func<CliContext, ParsedArgs, int> Run { get; init; }
}

/// <summary>A command's arguments after parsing.</summary>
internal sealed class ParsedArgs
{
    private readonly Dictionary<string, string?> _options = new(StringComparer.Ordinal);

    public ParsedArgs(CommandSpec command) => Command = command;

    public CommandSpec Command { get; }
    public List<string> Positionals { get; } = new();

    public bool Has(string name) => _options.ContainsKey(name);

    public string? Value(string name) => _options.TryGetValue(name, out var v) ? v : null;

    internal void Set(string name, string? value) => _options[name] = value;

    /// <summary>A flag with a --no- twin (--verify / --no-verify): the last one given wins, otherwise the fallback.</summary>
    public bool Switch(string name, bool fallback) => Has("no-" + name) && Has(name) ? Order(name) > Order("no-" + name) : Has(name) || (!Has("no-" + name) && fallback);

    private readonly List<string> _order = new();
    internal void Seen(string name) { _order.Remove(name); _order.Add(name); }
    private int Order(string name) => _order.IndexOf(name);

    /// <summary>An integer option within a range; a bad value is a usage error.</summary>
    public int? Int(string name, int min, int max)
    {
        if (Value(name) is not { } text) return null;
        if (!int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) || n < min || n > max)
            throw new UsageException($"--{name} takes a whole number from {min} to {max}, not '{text}'.", Command.Name);
        return n;
    }
}

/// <summary>Options that apply to every command, read before the command is chosen.</summary>
internal sealed record GlobalOptions(ColorChoice Color, bool Ascii, bool Help, bool Version);

/// <summary>Splits the command line into global options, the command and its arguments.</summary>
internal static class CommandLine
{
    public static readonly IReadOnlyList<OptionSpec> Globals =
    [
        new("color", null, "When to use colour: auto, always or never", "when"),
        new("no-color", null, "Same as --color never"),
        new("ascii", null, "Draw with plain ASCII characters only"),
        new("help", 'h', "Show help"),
        new("version", null, "Show the version"),
    ];

    /// <summary>Removes the global options from <paramref name="args"/>; what's left is the command and its arguments.</summary>
    public static GlobalOptions ExtractGlobals(List<string> args)
    {
        var color = ColorChoice.Auto;
        bool ascii = false, help = false, version = false;
        for (int i = 0; i < args.Count; i++)
        {
            string a = args[i];
            if (a == "--") break; // everything after is a path, even "--help"
            string? value = null;
            bool matched = true;
            if (a is "--no-color" or "--no-colour") color = ColorChoice.Never;
            else if (a is "--ascii") ascii = true;
            else if (a is "--help" or "-h" or "-?" || (OperatingSystem.IsWindows() && a == "/?")) help = true;
            else if (a is "--version") version = true;
            else if (a is "--color" or "--colour")
            {
                if (i + 1 >= args.Count) throw new UsageException("--color needs a value: auto, always or never.");
                value = args[i + 1];
                args.RemoveAt(i + 1);
            }
            else if (a.StartsWith("--color=", StringComparison.Ordinal) || a.StartsWith("--colour=", StringComparison.Ordinal)) value = a[(a.IndexOf('=') + 1)..];
            else matched = false;

            if (value is not null)
            {
                color = value.ToLowerInvariant() switch
                {
                    "auto" => ColorChoice.Auto,
                    "always" or "yes" or "force" => ColorChoice.Always,
                    "never" or "no" or "none" => ColorChoice.Never,
                    _ => throw new UsageException($"--color takes auto, always or never, not '{value}'."),
                };
            }
            if (matched) args.RemoveAt(i--);
        }
        return new GlobalOptions(color, ascii, help, version);
    }

    /// <summary>
    /// Finds the command named by the leading words of <paramref name="args"/> (the longest match wins, so
    /// "trash empty" beats "trash") and parses the rest against its options.
    /// </summary>
    public static ParsedArgs Parse(IReadOnlyList<CommandSpec> commands, IReadOnlyList<string> args)
    {
        var (command, words) = Resolve(commands, args);
        return ParseOptions(command, args.Skip(words).ToList());
    }

    /// <summary>The command the leading words name, and how many words that took; its arguments aren't checked.</summary>
    public static (CommandSpec Command, int Words) Resolve(IReadOnlyList<CommandSpec> commands, IReadOnlyList<string> args)
    {
        if (args.Count == 0) throw new UsageException("No command given.");
        CommandSpec? best = null;
        int bestWords = 0;
        foreach (var command in commands)
        {
            foreach (var name in command.Aliases.Prepend(command.Name))
            {
                var words = name.Split(' ');
                if (words.Length <= bestWords || words.Length > args.Count) continue;
                if (words.Select((w, i) => w == args[i]).All(x => x)) { best = command; bestWords = words.Length; }
            }
        }
        if (best is null)
        {
            string word = args[0];
            if (word.StartsWith('-')) throw new UsageException($"Unknown option '{word}'. Options go after the command, e.g. '{Product.Command} shred -y file'.");
            var names = commands.SelectMany(c => c.Aliases.Prepend(c.Name)).Select(n => n.Split(' ')[0]).Distinct();
            string hint = Suggest(word, names) is { } s ? $" Did you mean '{s}'?" : "";
            throw new UsageException($"Unknown command '{Text.Safe(word)}'.{hint}");
        }
        // A group name followed by an unknown word ("trash emtpy") is a typo, not an argument.
        if (best.MaxArgs == 0 && args.Count > bestWords && !args[bestWords].StartsWith('-'))
        {
            string prefix = string.Join(' ', args.Take(bestWords)) + " ";
            var subs = commands.SelectMany(c => c.Aliases.Prepend(c.Name)).Where(n => n.StartsWith(prefix, StringComparison.Ordinal)).Select(n => n[prefix.Length..]).ToList();
            if (subs.Count > 0)
            {
                string hint = Suggest(args[bestWords], subs) is { } s ? $" Did you mean '{prefix}{s}'?" : $" Try: {string.Join(", ", subs)}.";
                throw new UsageException($"Unknown command '{Text.Safe(prefix + args[bestWords])}'.{hint}");
            }
        }
        return (best, bestWords);
    }

    private static ParsedArgs ParseOptions(CommandSpec command, List<string> args)
    {
        var parsed = new ParsedArgs(command);
        bool optionsDone = false;
        for (int i = 0; i < args.Count; i++)
        {
            string a = args[i];
            if (optionsDone || a == "-" || !a.StartsWith('-')) { parsed.Positionals.Add(a); continue; }
            if (a == "--") { optionsDone = true; continue; }

            if (a.StartsWith("--", StringComparison.Ordinal))
            {
                int eq = a.IndexOf('=');
                string name = eq >= 0 ? a[2..eq] : a[2..];
                var spec = Find(command, name) ?? throw Unknown(command, a);
                string? value = null;
                if (spec.TakesValue)
                {
                    if (eq >= 0) value = a[(eq + 1)..];
                    else if (i + 1 < args.Count) value = args[++i];
                    else throw new UsageException($"--{spec.Long} needs a value ({spec.Value}).", command.Name);
                }
                else if (eq >= 0) throw new UsageException($"--{spec.Long} doesn't take a value.", command.Name);
                parsed.Set(spec.Long, value);
                parsed.Seen(spec.Long);
                continue;
            }

            // Short options, possibly bundled: -yq, -m dod3, -mdod3.
            for (int j = 1; j < a.Length; j++)
            {
                char c = a[j];
                var spec = command.Options.FirstOrDefault(o => o.Short == c) ?? throw Unknown(command, "-" + c);
                if (!spec.TakesValue)
                {
                    parsed.Set(spec.Long, null);
                    parsed.Seen(spec.Long);
                    continue;
                }
                string? value = j + 1 < a.Length ? a[(j + 1)..] : i + 1 < args.Count ? args[++i] : null;
                if (value is null) throw new UsageException($"-{c} needs a value ({spec.Value}).", command.Name);
                parsed.Set(spec.Long, value);
                parsed.Seen(spec.Long);
                break;
            }
        }

        if (parsed.Positionals.Count < command.MinArgs)
            throw new UsageException(command.Arguments.Length > 0
                ? $"'{command.Name}' needs {command.Arguments}" + (command.Arguments.EndsWith('.') ? "" : ".")
                : $"'{command.Name}' needs more arguments.", command.Name);
        if (parsed.Positionals.Count > command.MaxArgs)
        {
            string extra = Text.Safe(parsed.Positionals[command.MaxArgs]);
            throw new UsageException(command.MaxArgs == 0 ? $"'{command.Name}' takes no arguments (got '{extra}')." : $"Too many arguments for '{command.Name}' (from '{extra}').", command.Name);
        }
        return parsed;
    }

    private static OptionSpec? Find(CommandSpec command, string name) => command.Options.FirstOrDefault(o => o.Long == name);

    private static UsageException Unknown(CommandSpec command, string option)
    {
        string bare = option.TrimStart('-');
        string hint = Suggest(bare, command.Options.Select(o => o.Long)) is { } s ? $" Did you mean '--{s}'?" : "";
        return new UsageException($"Unknown option '{Text.Safe(option)}' for '{command.Name}'.{hint}", command.Name);
    }

    /// <summary>The closest candidate within a small edit distance, for "did you mean".</summary>
    internal static string? Suggest(string typed, IEnumerable<string> candidates)
    {
        string? best = null;
        int bestDistance = int.MaxValue;
        foreach (var candidate in candidates)
        {
            int d = Distance(typed.ToLowerInvariant(), candidate.ToLowerInvariant());
            if (d < bestDistance) { best = candidate; bestDistance = d; }
        }
        int allowed = typed.Length <= 4 ? 1 : 2;
        return bestDistance <= allowed || (best is not null && best.StartsWith(typed, StringComparison.OrdinalIgnoreCase) && typed.Length >= 2) ? best : null;
    }

    /// <summary>Optimal string alignment distance (Levenshtein plus adjacent swaps).</summary>
    internal static int Distance(string a, string b)
    {
        if (a.Length > 64 || b.Length > 64) return int.MaxValue;
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        }
        return d[a.Length, b.Length];
    }
}
