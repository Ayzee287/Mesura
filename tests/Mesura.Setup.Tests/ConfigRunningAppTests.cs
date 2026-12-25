using System.Text.Json.Nodes;
using Mesura.Core.Config;
using Mesura.Core.Setup;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Config;

namespace Mesura.Setup.Tests;

/// <summary>
/// Importing and undoing app settings while the app itself gets in the way. The app is a model (<see cref="FakeApp"/>): it reads its settings file when it starts and writes back
/// what it read when it closes, which is the worst an app can do. The files are real files in a temporary folder; no real app runs here.
/// </summary>
public sealed class ConfigRunningAppTests : IDisposable
{
    private const string ImportRun = "20261223T000000Z-config-import";
    private const string Old = """{"BACKGROUND_COLOR":"#000000","other":1}""";
    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-setup-tests-").FullName;
    private readonly string _discord;
    private readonly string _vencord;
    private readonly SetupStore _store;
    private int _run;

    public ConfigRunningAppTests()
    {
        _discord = Path.Combine(_dir, "discord.json");
        _vencord = Path.Combine(_dir, "vencord.json");
        File.WriteAllText(_discord, Old);
        File.WriteAllText(_vencord, """{"autoUpdate":false,"other":1}""");
        _store = new SetupStore(Path.Combine(_dir, "store"));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class FakeApp(string process, string file)
    {
        private string _memory = "";

        public bool Running { get; private set; }

        public string Process => process;

        public void Start()
        {
            _memory = File.ReadAllText(file);
            Running = true;
        }

        public void Close(bool save = true)
        {
            Running = false;
            if (save)
            {
                File.WriteAllText(file, _memory);
            }
        }
    }

    private IReadOnlyList<LocatedConfigFile> Locate(ConfigPortDefinition port) =>
        [new LocatedConfigFile("main", Format.Json, port.Id == "discord" ? _discord : _vencord, true)];

    private static AppConfigBundle Values(string app) => app == "discord"
        ? new AppConfigBundle("discord", "Discord", new Dictionary<string, string> { ["discord.backgroundColor"] = "\"#123456\"" }, [])
        : new AppConfigBundle("vencord", "Vencord", new Dictionary<string, string> { ["vencord.autoUpdate"] = "true" }, []);

    private IReadOnlyList<ConfigImportOutcome> Import(Func<string, bool> isRunning, params string[] apps) => ConfigService.Import(
        ConfigBundleFile.Load(ConfigBundleFile.Save(apps.Select(Values), "2026-12-23T00:00:00Z")),
        apps.Select(a => ConfigCatalog.ById(a)!), _store, _run++ == 0 ? ImportRun : $"20261223T00000{_run}Z-config-import", Locate, isRunning);

    private ConfigImportOutcome Undo(ConfigImportOutcome import, Func<string, bool> isRunning) => ConfigService.RestoreBackups(
        ConfigCatalog.ById(import.PortId)!, ImportRun, import.Written, _store, $"20261223T00010{_run++}Z-config-restore", Locate, isRunning);

    /// <summary>The app is closed when Mesura first asks, and starts right after that: it holds the file as it was before the write.</summary>
    private static Func<string, bool> StartsAfterTheFirstLook(FakeApp app, Action? beforeTheSecondLook = null)
    {
        var looks = 0;
        return name =>
        {
            if (!string.Equals(name, app.Process, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (looks++ == 0)
            {
                app.Start();
                return false;
            }

            beforeTheSecondLook?.Invoke();
            return app.Running;
        };
    }

    private static string? Color(string text) => JsonNode.Parse(text)!["BACKGROUND_COLOR"]!.GetValue<string>();

    [Fact]
    public void Closed_before_the_import_the_settings_are_applied_and_undo_puts_the_file_back_byte_for_byte()
    {
        var import = Import(_ => false, "discord").Single();

        Assert.Equal(ConfigImportStatus.Applied, import.Status);
        Assert.Equal("#123456", Color(File.ReadAllText(_discord)));
        Assert.Equal(ConfigImportStatus.Applied, Undo(import, _ => false).Status);
        Assert.Equal(Old, File.ReadAllText(_discord));
    }

    [Fact]
    public void Started_during_the_import_it_is_not_confirmed_and_what_the_app_saves_later_is_left_alone_by_undo()
    {
        var app = new FakeApp("Discord", _discord);

        var import = Import(StartsAfterTheFirstLook(app), "discord").Single();

        Assert.Equal(ConfigImportStatus.SkippedAppRunning, import.Status);
        Assert.Empty(import.Applied);
        Assert.Single(import.Written);   // something was written: that is what tells "not confirmed" from "skipped"

        File.WriteAllText(_discord, """{"BACKGROUND_COLOR":"#000000","other":2}""");   // it closes and saves its own settings, with a change of the user's
        var undo = Undo(import, _ => false);
        Assert.Equal(ConfigImportStatus.ChangedSince, undo.Status);
        Assert.Equal("""{"BACKGROUND_COLOR":"#000000","other":2}""", File.ReadAllText(_discord));

        app.Close(save: false);
        Assert.Equal(ConfigImportStatus.Applied, Import(_ => app.Running, "discord").Single().Status);   // closed, the import can be run again
        Assert.Equal("#123456", Color(File.ReadAllText(_discord)));
    }

    [Fact]
    public void Started_during_the_import_and_closed_without_saving_undo_still_puts_the_file_back()
    {
        var app = new FakeApp("Discord", _discord);
        var import = Import(StartsAfterTheFirstLook(app), "discord").Single();
        app.Close(save: false);

        Assert.Equal(ConfigImportStatus.Applied, Undo(import, _ => app.Running).Status);
        Assert.Equal(Old, File.ReadAllText(_discord));
    }

    [Fact]
    public void An_app_that_put_its_old_settings_back_before_the_import_ended_makes_it_a_failure()
    {
        var app = new FakeApp("Discord", _discord);

        var import = Import(StartsAfterTheFirstLook(app, beforeTheSecondLook: () => app.Close()), "discord").Single();

        Assert.Equal(Old, File.ReadAllText(_discord));   // the imported value is really gone
        Assert.Equal(ConfigImportStatus.Failed, import.Status);
        Assert.Empty(import.Applied);
        Assert.Equal(ConfigImportStatus.Unchanged, Undo(import, _ => false).Status);   // nothing is left to put back
        Assert.Equal(Old, File.ReadAllText(_discord));
    }

    [Fact]
    public void A_settings_file_that_is_gone_after_the_import_is_a_failure()
    {
        var app = new FakeApp("Discord", _discord);

        var import = Import(StartsAfterTheFirstLook(app, beforeTheSecondLook: () => { app.Close(save: false); File.Delete(_discord); }), "discord").Single();

        Assert.Equal(ConfigImportStatus.Failed, import.Status);
    }

    [Fact]
    public void An_app_that_saved_its_file_with_the_imported_values_in_it_does_not_make_the_import_a_failure()
    {
        const string own = """{ "other": 5, "BACKGROUND_COLOR": "#123456" }""";
        var app = new FakeApp("Discord", _discord);

        var import = Import(StartsAfterTheFirstLook(app, beforeTheSecondLook: () => { app.Close(save: false); File.WriteAllText(_discord, own); }), "discord").Single();

        Assert.Equal(ConfigImportStatus.Applied, import.Status);
        Assert.Equal(ConfigImportStatus.ChangedSince, Undo(import, _ => false).Status);   // the file is the app's now: undo doesn't touch it
        Assert.Equal(own, File.ReadAllText(_discord));
    }

    [Fact]
    public void Running_when_the_undo_begins_nothing_is_put_back()
    {
        var import = Import(_ => false, "discord").Single();
        var imported = File.ReadAllText(_discord);

        var undo = Undo(import, _ => true);

        Assert.Equal(ConfigImportStatus.SkippedAppRunning, undo.Status);
        Assert.Empty(undo.Written);
        Assert.Equal(imported, File.ReadAllText(_discord));
    }

    [Fact]
    public void Started_during_the_undo_it_is_not_confirmed()
    {
        var import = Import(_ => false, "discord").Single();
        var app = new FakeApp("Discord", _discord);

        var undo = Undo(import, StartsAfterTheFirstLook(app));

        Assert.Equal(ConfigImportStatus.SkippedAppRunning, undo.Status);
        Assert.Single(undo.Written);
        app.Close();   // and it does bring the imported settings back
        Assert.Equal("#123456", Color(File.ReadAllText(_discord)));
    }

    [Fact]
    public void An_app_that_replaced_the_file_before_the_undo_ended_makes_it_a_failure()
    {
        var import = Import(_ => false, "discord").Single();
        var app = new FakeApp("Discord", _discord);

        var undo = Undo(import, StartsAfterTheFirstLook(app, beforeTheSecondLook: () => app.Close()));

        Assert.Equal("#123456", Color(File.ReadAllText(_discord)));
        Assert.Equal(ConfigImportStatus.Failed, undo.Status);
        Assert.Single(undo.Written);
    }

    /// <summary>Discord Stable, PTB and Canary each keep their own Discord settings, and share one Vencord folder. Mesura writes Stable's file and the shared one.</summary>
    [Theory]
    [InlineData("Discord", "vencord", true)]
    [InlineData("DiscordPTB", "vencord", true)]
    [InlineData("DiscordCanary", "vencord", true)]
    [InlineData("Discord", "discord", true)]
    [InlineData("DiscordPTB", "discord", false)]
    [InlineData("DiscordCanary", "discord", false)]
    public void Each_discord_holds_back_the_settings_it_can_overwrite_and_no_others(string process, string app, bool held)
    {
        var file = app == "discord" ? _discord : _vencord;
        var before = File.ReadAllText(file);

        var import = Import(name => name.Equals(process, StringComparison.OrdinalIgnoreCase), app).Single();

        Assert.Equal(held ? ConfigImportStatus.SkippedAppRunning : ConfigImportStatus.Applied, import.Status);
        Assert.Equal(held, File.ReadAllText(file) == before);

        var closed = Import(_ => false, app).Single();
        if (!held)
        {
            Assert.Equal(ConfigImportStatus.Unchanged, closed.Status);
            return;
        }

        var written = File.ReadAllText(file);
        var undo = ConfigService.RestoreBackups(ConfigCatalog.ById(app)!, "20261223T000002Z-config-import", closed.Written, _store, "20261223T000200Z-config-restore", Locate,
            name => name.Equals(process, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(ConfigImportStatus.SkippedAppRunning, undo.Status);
        Assert.Equal(written, File.ReadAllText(file));
    }

    [Theory]
    [InlineData("Discord")]
    [InlineData("DiscordPTB")]
    [InlineData("DiscordCanary")]
    public void Any_discord_started_during_a_vencord_import_leaves_it_not_confirmed(string process)
    {
        var import = Import(StartsAfterTheFirstLook(new FakeApp(process, _vencord)), "vencord").Single();

        Assert.Equal(ConfigImportStatus.SkippedAppRunning, import.Status);
        Assert.Single(import.Written);
    }

    [Fact]
    public void With_canary_open_one_import_applies_discords_own_settings_and_leaves_vencords_shared_folder_alone()
    {
        var shared = File.ReadAllText(_vencord);

        var both = Import(name => name == "DiscordCanary", "vencord", "discord");

        Assert.Equal([ConfigImportStatus.SkippedAppRunning, ConfigImportStatus.Applied], both.Select(o => o.Status));
        Assert.Equal(shared, File.ReadAllText(_vencord));
        Assert.Equal("#123456", Color(File.ReadAllText(_discord)));
    }

    /// <summary>The window's words for these outcomes, in both languages, each naming the app; read from the source tree.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("ru")]
    public void Every_word_for_an_unconfirmed_change_is_there_and_names_the_app(string language)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "Mesura.slnx")))
        {
            dir = dir.Parent;
        }

        var strings = JsonNode.Parse(File.ReadAllText(Path.Combine(dir.FullName, "src", "Mesura.App", "Localization", $"{language}.json")))!.AsObject();
        foreach (var key in ConfigWords.Keys.Concat(["Config.ResultNotConfirmed", "Config.UndoNotConfirmed"]))
        {
            var text = strings[key]?.GetValue<string>();
            Assert.False(string.IsNullOrWhiteSpace(text), $"{language}.json lacks '{key}'");
            Assert.True(ConfigWords.LineKeys.Contains(key) || text!.Contains("{0}", StringComparison.Ordinal), $"'{key}' doesn't name the app in {language}.json");
        }
    }

    [Fact]
    public void The_real_check_finds_a_process_by_its_name()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();

        Assert.True(ConfigService.IsRunning(self.ProcessName));
        Assert.False(ConfigService.IsRunning("mesura-no-such-process"));
    }
}

/// <summary>The one writer of an app's settings file never replaces a file that isn't the one its caller read.</summary>
public sealed class ReplaceAppConfigTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-setup-tests-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void A_file_saved_by_its_app_since_it_was_read_is_left_as_it_is()
    {
        var file = Path.Combine(_dir, "settings.json");
        File.WriteAllText(file, "saved by the app");
        var store = new SetupStore(Path.Combine(_dir, "store"));

        Assert.Throws<IOException>(() => store.ReplaceAppConfig(file, "ours"u8.ToArray(), "20261223T000000Z-test", "b", "what was read"u8.ToArray()));
        Assert.Equal("saved by the app", File.ReadAllText(file));
        Assert.Equal([file], Directory.GetFiles(_dir));   // no temporary copy is left beside it

        store.ReplaceAppConfig(file, "ours"u8.ToArray(), "20261223T000000Z-test", "b", "saved by the app"u8.ToArray());
        Assert.Equal("ours", File.ReadAllText(file));
    }
}
