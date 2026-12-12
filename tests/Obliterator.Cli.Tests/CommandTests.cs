using System.Text.Json;
using Obliterator.Cli.Commands;
using Obliterator.Core.Settings;
using Xunit;

namespace Obliterator.Cli.Tests;

/// <summary>Commands run in-process as a script would run them: no terminal, output captured.</summary>
public class CommandTests
{
    private static JsonDocument Json(TestEnv env) => JsonDocument.Parse(env.Term.OutText);

    [Fact]
    public void Shred_needs_confirmation_when_there_is_no_terminal()
    {
        using var env = new TestEnv();
        string f = env.Dir.File("keep.txt", "secret");
        Assert.Equal(ExitCodes.NotConfirmed, env.Run("shred", f));
        Assert.True(File.Exists(f));
        Assert.Contains("--yes", env.Term.ErrText);
    }

    [Fact]
    public void Shred_with_yes_removes_files_and_folders_and_records_the_run()
    {
        using var env = new TestEnv();
        string f = env.Dir.File("a.txt", "secret");
        string folder = env.Dir.Sub("tree");
        env.Dir.File("tree/sub/b.txt", "more");

        Assert.Equal(ExitCodes.Ok, env.Run("shred", "-y", f, folder));

        Assert.False(File.Exists(f));
        Assert.False(Directory.Exists(folder));
        var log = env.FreshStore().Activity;
        Assert.Equal(1, log.TotalRuns);
        Assert.Equal(2, log.TotalFiles);
        Assert.Equal("Command line", log.Recent[^1].Source);
        // Names never reach the log.
        Assert.DoesNotContain("a.txt", File.ReadAllText(Path.Combine(env.ConfigDir, "activity.json")));
    }

    [Fact]
    public void Dry_run_changes_nothing()
    {
        using var env = new TestEnv();
        string f = env.Dir.File("a.txt", "secret");
        Assert.Equal(ExitCodes.Ok, env.Run("shred", "-n", f));
        Assert.True(File.Exists(f));
        Assert.Contains("Dry run", env.Term.OutText);
        Assert.Equal(0, env.FreshStore().Activity.TotalRuns);
    }

    [Fact]
    public void Dry_run_refuses_protected_places()
    {
        using var env = new TestEnv();
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(ExitCodes.Failed, env.Run("shred", "-n", home));
        Assert.True(Directory.Exists(home));
    }

    [Fact]
    public void Missing_paths_stop_unless_skipped()
    {
        using var env = new TestEnv();
        string f = env.Dir.File("a.txt");
        string missing = Path.Combine(env.Dir.Path, "missing.txt");

        Assert.Equal(ExitCodes.Failed, env.Run("shred", "-y", missing, f));
        Assert.True(File.Exists(f));

        Assert.Equal(ExitCodes.Ok, env.Run("shred", "-y", "--skip-missing", missing, f));
        Assert.False(File.Exists(f));
        Assert.Contains("warning", env.Term.ErrText);
    }

    [Fact]
    public void Shred_json_is_valid_and_complete()
    {
        using var env = new TestEnv();
        string f = env.Dir.File("a.txt", "12345");
        Assert.Equal(ExitCodes.Ok, env.Run("shred", "-y", "--json", "-m", "dod3", f));
        using var doc = Json(env);
        var root = doc.RootElement;
        Assert.Equal("dod3", root.GetProperty("method").GetString());
        Assert.True(root.GetProperty("success").GetBoolean());
        Assert.Equal(1, root.GetProperty("filesShredded").GetInt32());
        Assert.Equal(5, root.GetProperty("bytesShredded").GetInt64());
    }

    [Fact]
    public void Dry_run_json_lists_the_plan()
    {
        using var env = new TestEnv();
        string f = env.Dir.File("a.txt", "12345");
        Assert.Equal(ExitCodes.Ok, env.Run("shred", "-n", "--json", f));
        using var doc = Json(env);
        Assert.True(doc.RootElement.GetProperty("dryRun").GetBoolean());
        Assert.True(File.Exists(f));
    }

    [Fact]
    public void Bad_method_is_a_usage_error_and_shreds_nothing()
    {
        using var env = new TestEnv();
        string f = env.Dir.File("a.txt");
        Assert.Equal(ExitCodes.Usage, env.Run("shred", "-y", "-m", "gutman", f));
        Assert.True(File.Exists(f));
        Assert.Contains("gutman", env.Term.ErrText);
    }

    [Fact]
    public void Quiet_prints_nothing_on_success()
    {
        using var env = new TestEnv();
        string f = env.Dir.File("a.txt");
        Assert.Equal(ExitCodes.Ok, env.Run("shred", "-yq", f));
        Assert.Equal("", env.Term.OutText);
        Assert.Equal("", env.Term.ErrText);
    }

    [Fact]
    public void Trash_list_and_json()
    {
        using var env = new TestEnv();
        env.Trash("old.txt", TimeSpan.FromDays(10));
        env.Trash("new.txt", TimeSpan.FromHours(1));

        Assert.Equal(ExitCodes.Ok, env.Run("trash"));
        Assert.Contains("old.txt", env.Term.OutText);
        Assert.Contains("new.txt", env.Term.OutText);

        using var env2 = new TestEnv();
        env2.Trash("old.txt", TimeSpan.FromDays(10));
        env2.Trash("new.txt", TimeSpan.FromHours(1));
        Assert.Equal(ExitCodes.Ok, env2.Run("trash", "list", "--older-than", "7d", "--json"));
        using var doc = Json(env2);
        var items = doc.RootElement.GetProperty("items");
        Assert.Equal(1, items.GetArrayLength());
    }

    [Fact]
    public void Trash_empty_respects_age_and_dry_run()
    {
        using var env = new TestEnv();
        string old = env.Trash("old.txt", TimeSpan.FromDays(10));
        string recent = env.Trash("new.txt", TimeSpan.FromHours(1));

        Assert.Equal(ExitCodes.Ok, env.Run("trash", "empty", "-n"));
        Assert.True(File.Exists(old));

        Assert.Equal(ExitCodes.Ok, env.Run("trash", "empty", "-y", "--older-than", "7d"));
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        Assert.False(File.Exists(Path.Combine(env.TrashRoot, "info", "old.txt.trashinfo")));

        Assert.Equal(ExitCodes.Ok, env.Run("trash", "empty", "-y"));
        Assert.False(File.Exists(recent));
        var log = env.FreshStore().Activity;
        Assert.Equal(2, log.TotalRuns);
    }

    [Fact]
    public void Trash_empty_without_yes_is_not_confirmed()
    {
        using var env = new TestEnv();
        string old = env.Trash("old.txt", TimeSpan.FromDays(10));
        Assert.Equal(ExitCodes.NotConfirmed, env.Run("trash", "empty"));
        Assert.True(File.Exists(old));
    }

    [Fact]
    public void Trash_empty_waits_its_turn_behind_a_running_autopilot()
    {
        using var env = new TestEnv();
        string old = env.Trash("old.txt", TimeSpan.FromDays(10));
        Assert.True(Obliterator.Core.Trash.TrashAutopilot.TryLockRun(env.ConfigDir, out var held));
        using (held)
        {
            Assert.Equal(ExitCodes.Failed, env.Run("trash", "empty", "-y"));
            Assert.True(File.Exists(old));
        }
        Assert.Equal(ExitCodes.Ok, env.Run("trash", "empty", "-y"));
        Assert.False(File.Exists(old));
    }

    [Fact]
    public void Config_set_get_and_validation()
    {
        using var env = new TestEnv();
        Assert.Equal(ExitCodes.Ok, env.Run("config", "set", "method", "strong"));
        Assert.Equal("dod3", env.FreshStore().Settings.MethodId);

        Assert.Equal(ExitCodes.Ok, env.Run("config", "set", "verify", "off"));
        Assert.False(env.FreshStore().Settings.Verify);

        Assert.Equal(ExitCodes.Ok, env.Run("config", "set", "rename-passes", "0"));
        Assert.Equal(0, env.FreshStore().Settings.RenamePasses);

        Assert.Equal(ExitCodes.Usage, env.Run("config", "set", "rename-passes", "36"));
        Assert.Equal(ExitCodes.Usage, env.Run("config", "set", "method", "nope"));
        Assert.Equal(ExitCodes.Usage, env.Run("config", "set", "nokey", "1"));
        Assert.Equal("dod3", env.FreshStore().Settings.MethodId);
    }

    [Fact]
    public void Config_get_prints_just_the_value()
    {
        using var env = new TestEnv();
        env.Run("config", "set", "trash-method", "1");
        env.Term.ClearOutput();
        Assert.Equal(ExitCodes.Ok, env.Run("config", "get", "trash-method"));
        Assert.Equal("zero" + Environment.NewLine, env.Term.OutText);
    }

    [Fact]
    public void Config_set_keeps_what_the_desktop_app_saved_meanwhile()
    {
        using var env = new TestEnv();
        _ = env.Ctx.Store.Settings; // loaded before the "desktop app" writes
        env.FreshStore().Update(s => s.ShowSplash = false);
        Assert.Equal(ExitCodes.Ok, env.Run("config", "set", "zero-finish", "on"));
        var s = env.FreshStore().Settings;
        Assert.True(s.ZeroFinish);
        Assert.False(s.ShowSplash);
    }

    [Fact]
    public void Config_list_json_has_every_key()
    {
        using var env = new TestEnv();
        Assert.Equal(ExitCodes.Ok, env.Run("config", "--json"));
        using var doc = Json(env);
        foreach (var key in new[] { "method", "trash-method", "verify", "zero-finish", "rename-passes", "confirm" })
            Assert.True(doc.RootElement.TryGetProperty(key, out _), key);
    }

    [Fact]
    public void Autopilot_set_and_status()
    {
        using var env = new TestEnv();
        Assert.Equal(ExitCodes.Ok, env.Run("autopilot", "set", "older-than", "7d", "-m", "1"));
        var s = env.FreshStore().Settings;
        Assert.Equal(TrashMode.OlderThan, s.TrashMode);
        Assert.Equal(7, s.TrashAmount);
        Assert.Equal(TimeUnitKind.Days, s.TrashUnit);
        Assert.Equal("zero", s.TrashMethodId);

        Assert.Equal(ExitCodes.Ok, env.Run("autopilot", "set", "every", "12h"));
        s = env.FreshStore().Settings;
        Assert.Equal(TrashMode.Interval, s.TrashMode);
        Assert.Equal(TimeUnitKind.Hours, s.TrashUnit);

        Assert.Equal(ExitCodes.Usage, env.Run("autopilot", "set", "older-than"));
        Assert.Equal(ExitCodes.Usage, env.Run("autopilot", "set", "instant", "7d"));
        Assert.Equal(ExitCodes.Ok, env.Run("autopilot", "set", "off"));
        Assert.Equal(TrashMode.Off, env.FreshStore().Settings.TrashMode);
    }

    [Fact]
    public void Autopilot_run_once_shreds_what_is_due()
    {
        using var env = new TestEnv();
        string old = env.Trash("old.txt", TimeSpan.FromDays(10));
        string recent = env.Trash("new.txt", TimeSpan.FromHours(1));
        env.Run("autopilot", "set", "older-than", "7d");

        // --force: the real desktop app may be running on the machine that runs the tests.
        Assert.Equal(ExitCodes.Ok, env.Run("autopilot", "run", "--once", "--force"));
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
    }

    [Fact]
    public void Autopilot_run_once_when_off_does_nothing()
    {
        using var env = new TestEnv();
        string old = env.Trash("old.txt", TimeSpan.FromDays(10));
        Assert.Equal(ExitCodes.Ok, env.Run("autopilot", "run", "--once", "--force"));
        Assert.True(File.Exists(old));
    }

    [Fact]
    public void Read_only_commands_succeed()
    {
        foreach (var args in new[]
                 {
                     new[] { "levels" }, ["levels", "--json"], ["activity"], ["activity", "--json"], ["autopilot"],
                     ["autopilot", "status", "--json"], ["config", "path"], ["drives"], ["drives", "--json"], ["info"],
                     ["version"], ["help"], ["help", "trash", "empty"], ["--version"],
                 })
        {
            using var env = new TestEnv();
            Assert.True(env.Run(args) == ExitCodes.Ok, string.Join(' ', args) + ": " + env.Term.ErrText);
            Assert.NotEqual("", env.Term.OutText);
            if (args.Contains("--json")) JsonDocument.Parse(env.Term.OutText).Dispose();
        }
    }

    [Fact]
    public void Help_for_an_unknown_command_is_a_usage_error()
    {
        using var env = new TestEnv();
        Assert.Equal(ExitCodes.Usage, env.Run("help", "shrd"));
        Assert.Contains("Did you mean 'shred'?", env.Term.ErrText);
    }

    [Fact]
    public void Command_help_flag_works_even_without_required_arguments()
    {
        using var env = new TestEnv();
        Assert.Equal(ExitCodes.Ok, env.Run("shred", "--help"));
        Assert.Contains("Usage:", env.Term.OutText);
    }

    [Fact]
    public void No_arguments_without_a_terminal_prints_usage()
    {
        using var env = new TestEnv();
        Assert.Equal(ExitCodes.Usage, env.Run());
        Assert.Contains("Commands", env.Term.OutText);
    }

    [Fact]
    public void Wipe_free_needs_confirmation_without_a_terminal()
    {
        using var env = new TestEnv();
        Assert.Equal(ExitCodes.NotConfirmed, env.Run("wipe-free", env.Dir.Path));
        // Nothing was written next to the test's own folders.
        Assert.Equal(["Trash", "config"], Directory.EnumerateFileSystemEntries(env.Dir.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Activity_limit_is_validated()
    {
        using var env = new TestEnv();
        Assert.Equal(ExitCodes.Usage, env.Run("activity", "-n", "0"));
        Assert.Equal(ExitCodes.Usage, env.Run("activity", "--limit", "51"));
        Assert.Equal(ExitCodes.Ok, env.Run("activity", "-n", "50"));
    }
}
