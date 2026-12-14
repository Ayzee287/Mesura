using System.Text.Json;
using System.Text.RegularExpressions;
using Mesura.Core.GpuControl;

namespace Mesura.Setup.Tests;

/// <summary>
/// The Graphics page's contract, and every word it builds at run time exists in both languages. The page's sources are read from the tree (the window has no test project). Since 1.0 F7-01 (which
/// replaced P1's read-only contract on purpose) it is a dock page whose Apply runs the offered, ticked settings through the engine after the confirmation; the facts and the per-game section only read.
/// What it shows and offers is tested in Core (GraphicsOverviewTests, F7GraphicsPageTests) on models.
/// </summary>
public sealed partial class GraphicsPageTests
{
    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Mesura.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("The repository root (Mesura.slnx) wasn't found above the test folder.");
    }

    private static string App(params string[] parts) => File.ReadAllText(Path.Combine([RepoRoot(), "src", "Mesura.App", .. parts]));

    private static Dictionary<string, string> Strings(string language) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(App("Localization", $"{language}.json"), new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!;

    [Fact]
    public void F7_01_the_page_binds_refresh_apply_clear_and_the_game_choice_and_its_apply_is_the_docks()
    {
        // 1.0 F7-01 replaced P1's "Refresh and nothing else": the page is a dock page whose one primary action is Apply, the per-game section has a read-only choice, and nothing else is bound.
        var xaml = Comment().Replace(App("Pages", "GraphicsPage.xaml"), "");
        var code = App("Pages", "GraphicsPage.xaml.cs");

        Assert.Equal(["Apply", "ChooseGame", "Clear", "Refresh"], CommandBinding().Matches(xaml).Select(m => m.Groups[1].Value).Distinct().Order(StringComparer.Ordinal));
        Assert.Matches(@"class GraphicsPage\s*:\s*UserControl\s*,\s*IDockPage", code);
        var dock = xaml[xaml.IndexOf(@"x:Key=""DockActions""", StringComparison.Ordinal)..];
        Assert.Contains(@"Command=""{Binding Apply}""", dock[..dock.IndexOf("</DataTemplate>", StringComparison.Ordinal)], StringComparison.Ordinal);
        Assert.Single(Regex.Matches(xaml, @"Command=""\{Binding Apply\}"""));   // only in the dock
        Assert.Matches(@"<CheckBox IsChecked=""\{Binding Included\}"" IsEnabled=""\{Binding CanInclude\}""[^>]*AutomationProperties\.Name=""\{Binding Name\}""", xaml);
        Assert.Contains(@"GraphicsPage.DataContext = new GraphicsViewModel(services, _windows, OpenActivity);", App("MainWindow.xaml.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public void F7_01_the_view_model_changes_the_pc_only_through_the_engine_run_after_the_confirmation_and_offers_no_held_back_operation()
    {
        var vm = App("GraphicsViewModel.cs");

        // No writer of its own: the one way is the run Optimize and All settings use, after ConfirmDialog; Undo is RunActions' too.
        foreach (var writer in new[] { "WindowsConfigurator", "IWindowsWriter", "WindowsWriter", "SetGpuFeature", "SetAntiLag", "AmdGpuChanger", "UndoGpuChange", "NvidiaDrsWriter", ".Revert(", "SetNvidia", "SetValue(" })
        {
            Assert.DoesNotContain(writer, vm, StringComparison.Ordinal);
        }

        Assert.Equal(["Refresh", "Apply", "Clear", "ChooseGame"], PublicCommand().Matches(vm).Select(m => m.Groups[1].Value));
        Assert.Single(Regex.Matches(vm, @"RunActions\.ApplyWindowsAsync\("));
        var confirm = vm.IndexOf("Loc.Get(\"Optimize.Apply\")))", StringComparison.Ordinal);
        Assert.InRange(confirm, 0, vm.IndexOf("RunActions.ApplyWindowsAsync(", StringComparison.Ordinal));
        Assert.Contains("RunActions.UndoAndShowAsync(", vm, StringComparison.Ordinal);

        // Offered = the loaded catalog's Graphics operations that are not held back (GraphicsFunctions.Offered with WindowsCatalog.IsHeldBack); the OD-1 and OD-6 notes are in the confirmation.
        Assert.Contains("GraphicsFunctions.Offered(catalog, WindowsCatalog.IsHeldBack)", vm, StringComparison.Ordinal);
        Assert.Contains("RunActions.OutsideValueNote(rows)", vm, StringComparison.Ordinal);
        Assert.Contains("\"Graphics.ConfirmPower\"", vm, StringComparison.Ordinal);

        // F7-02: the game is only read, through the command line's read-only verb; nothing here creates a profile or writes per game.
        Assert.Contains("GraphicsReadings.ReadNvidiaGame(", vm, StringComparison.Ordinal);
        foreach (var write in new[] { "game-set", "CreateProfile", "CreateApplication", "AddApplication", "--apply" })
        {
            Assert.DoesNotContain(write, vm, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void F7_04_the_read_time_is_stamped_after_each_reading_and_shown_beside_refresh()
    {
        var vm = App("GraphicsViewModel.cs");
        var xaml = App("Pages", "GraphicsPage.xaml");

        var load = vm[vm.IndexOf("private async Task LoadAsync()", StringComparison.Ordinal)..];
        load = load[..load.IndexOf("private void Fail(", StringComparison.Ordinal)];
        Assert.Contains("_readAt = DateTime.Now;", load, StringComparison.Ordinal);   // every Refresh goes through LoadAsync, so each one stamps the time again
        Assert.Contains("Raise(nameof(ReadAt));", load, StringComparison.Ordinal);
        Assert.Matches(@"<TextBlock Text=""\{Binding ReadAt\}""[^>]*/>\s*<Button Content=""\{StaticResource IconRefresh\}""", xaml);
        Assert.Contains("{0}", Strings("en")["Graphics.ReadAt"], StringComparison.Ordinal);
        Assert.Contains("{0}", Strings("ru")["Graphics.ReadAt"], StringComparison.Ordinal);
    }

    [Fact]
    public void F7_every_word_the_settings_and_game_sections_build_exists_in_both_languages()
    {
        var en = Strings("en");
        var ru = Strings("ru");
        var keys = Enum.GetNames<GraphicsFunction>().Select(f => $"Graphics.Function.{f}")
            .Concat(Enum.GetNames<NvidiaGameProfileKind>().Select(k => $"Graphics.Game.{k}"))
            .Concat(new[] { "Graphics.ReadAt", "Graphics.Settings.Title", "Graphics.Settings.Note", "Graphics.Settings.None", "Graphics.Item.Changes", "Graphics.Item.Validation",
                "Graphics.Item.WindowsWriter", "Graphics.Item.PowerNotice", "Graphics.ConfirmPower", "Graphics.Game.Title", "Graphics.Game.Note", "Graphics.Game.SteamHint", "Graphics.Game.SteamList",
                "Graphics.Game.Choose", "Graphics.Game.DialogTitle", "Graphics.Game.Filter", "Graphics.Game.ProfileNvidia", "Graphics.Game.ProfileOutside", "Graphics.Game.Programs",
                "Graphics.Game.Unread", "Graphics.Game.NoNvidia", "Graphics.Game.AmdWholeGpu", "Graphics.Settings.HeldBack.one", "Graphics.Settings.HeldBack.other" })
            .ToList();
        Assert.All(keys, key => Assert.True(!string.IsNullOrWhiteSpace(en.GetValueOrDefault(key)) && !string.IsNullOrWhiteSpace(ru.GetValueOrDefault(key)), $"'{key}' is missing"));
        Assert.All(new[] { "few", "many" }, form => Assert.True(ru.ContainsKey($"Graphics.Settings.HeldBack.{form}")));
        Assert.All(new[] { en, ru }, t => Assert.EndsWith("|*.exe", t["Graphics.Game.Filter"], StringComparison.Ordinal));
        Assert.Contains("never creates a driver profile", en["Graphics.Game.Note"], StringComparison.Ordinal);   // OD-2, said where the choice is
        Assert.Contains("never writes a game's driver profile", en["Graphics.Game.Note"], StringComparison.Ordinal);   // owner decision Q-1: per game is read only
        Assert.Contains("Base Profile only", en["Graphics.Game.Note"], StringComparison.Ordinal);                       // OD-6
        Assert.Contains("никогда не записывает профиль драйвера игры", ru["Graphics.Game.Note"], StringComparison.Ordinal);
        Assert.All(new[] { en, ru }, t => Assert.DoesNotContain("command line", t["Graphics.Game.Note"], StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("командной строки", ru["Graphics.Game.Note"], StringComparison.Ordinal);
        Assert.DoesNotContain("per-game change", en["Graphics.Game.Programs"], StringComparison.Ordinal);
        Assert.Contains("battery", en["Graphics.Item.PowerNotice"], StringComparison.Ordinal);                 // OD-6
        Assert.DoesNotContain("changes nothing", en["Graphics.ReadOnly"], StringComparison.Ordinal);            // the page has an Apply now; the pill must not say otherwise
    }

    [Fact]
    public void The_role_reader_the_window_calls_in_its_own_process_loads_no_vendor_library_and_changes_no_adapter()
    {
        var reader = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Mesura.Platform.Windows", "Gpu", "GpuRoleReader.cs"));
        var collector = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Mesura.Platform.Windows", "Collectors", "AdapterCollector.cs"));

        foreach (var vendor in new[] { "Nvapi", "Adlx", "AmdGpuReader", "NvidiaGpuReader", "VrrFactsReader" })
        {
            Assert.DoesNotContain(vendor, reader, StringComparison.Ordinal);
            Assert.DoesNotContain(vendor, collector, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("SetState", collector, StringComparison.Ordinal);   // the only DXCore call that changes an adapter (banned in BannedSymbols.txt as well)
    }

    [Fact]
    public void The_dock_has_the_graphics_entry_with_an_accessible_name()
    {
        var main = App("MainWindow.xaml");

        Assert.Matches(@"x:Name=""NavGraphics""[^>]*AutomationProperties\.Name=""\{l:T Nav\.Graphics\}""", main);
        Assert.Contains(@"<p:GraphicsPage x:Name=""GraphicsPage""", main, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_word_the_page_builds_at_run_time_exists_in_both_languages_with_the_right_placeholders()
    {
        var keys = Enum.GetNames<GpuRole>().Select(r => $"Graphics.Role.{r}")
            .Concat(Enum.GetNames<GpuRoleBasis>().Select(b => $"Graphics.Basis.{b}"))
            .Concat(Enum.GetNames<WindowsGraphicsToken>().Select(t => $"Graphics.Token.{t}"))
            .Concat(Enum.GetNames<VrrState>().Select(s => $"Graphics.Vrr.{s}"))
            .Concat(new[] { "enabled", "disabled", "unsupported" }.Select(s => $"Graphics.Scheduling.{s}"))
            .Concat(GraphicsOverviewBuilder.FindingCodes.Select(c => $"Graphics.Finding.{c}"))
            .Concat(DrsSettings.Core.Select(s => $"Graphics.Nvidia.Setting.{s.Key}"))
            .ToList();
        var en = Strings("en");
        var ru = Strings("ru");
        Assert.All(keys, key => Assert.True(en.ContainsKey(key) && ru.ContainsKey(key), $"'{key}' is missing"));

        // A finding's words name exactly the values the overview gives it (the unknown gaming GPU is said in words of its own).
        var values = new Dictionary<string, int>
        {
            [GraphicsOverviewBuilder.FindingRefreshBelowMax] = 3,
            [GraphicsOverviewBuilder.FindingDisplayNotOnGamingGpu] = 3,
            [GraphicsOverviewBuilder.FindingVrrCanEnable] = 2,
            [GraphicsOverviewBuilder.FindingGamingGpuUnknown] = 0,
            [GraphicsOverviewBuilder.FindingNvidiaVsyncForcedOff] = 0,
        };
        Assert.Equal(GraphicsOverviewBuilder.FindingCodes.Order(), values.Keys.Order());
        foreach (var (code, count) in values)
        {
            foreach (var table in new[] { en, ru })
            {
                Assert.Equal(count, Placeholder().Matches(table[$"Graphics.Finding.{code}"]).Select(m => m.Value).Distinct().Count());
            }
        }
    }

    [Fact]
    public void F1_drift_findings_are_worded_in_both_languages_with_their_values_and_offer_only_undo_or_a_new_plan()
    {
        // 1.0 F1 (F1-02): the line names the setting (and for "set X, now Y" both values; for a likely reset both driver versions); its offer sentence says nothing changes on its own.
        var values = new Dictionary<string, int>
        {
            [Mesura.Core.Windows.DriftFindings.LimitMismatch] = 1,
            [Mesura.Core.Windows.DriftFindings.SecondDisplay] = 1,
            [Mesura.Core.Windows.DriftFindings.VrrOff] = 1,
            [Mesura.Core.Windows.DriftFindings.ConditionsChanged] = 1,
            [Mesura.Core.Windows.DriftFindings.Changed] = 3,
            [Mesura.Core.Windows.DriftFindings.BackToBefore] = 2,
            [Mesura.Core.Windows.DriftFindings.LikelyReset] = 4,
        };
        Assert.Equal(Mesura.Core.Windows.DriftFindings.Codes.Order(), values.Keys.Order());
        foreach (var table in new[] { Strings("en"), Strings("ru") })
        {
            foreach (var (code, count) in values)
            {
                Assert.Equal(count, Placeholder().Matches(table[$"Drift.Finding.{code}"]).Select(m => m.Value).Distinct().Count());
            }

            foreach (var key in new[] { "Drift.Offer.UndoRun", "Drift.Offer.Replan", "Drift.Offer.Both", "Drift.Finding.Run", "Drift.Value.None", "Plan.Drift.Note", "Plan.Drift.OpenActivity",
                "Plan.Drift.Header.one", "Plan.Drift.Header.other", "Graphics.RawValue", "Graphics.RawValueNone" })
            {
                Assert.False(string.IsNullOrWhiteSpace(table.GetValueOrDefault(key)), key);
            }
        }

        Assert.Contains("Nothing is changed on its own", Strings("en")["Drift.Offer.Both"], StringComparison.Ordinal);
        Assert.Contains("isn't certain", Strings("en")["Drift.Finding.drift-reset"], StringComparison.Ordinal); // a likely reset is never stated as fact
        Assert.DoesNotContain("outside Mesura", Strings("en")["Drift.Finding.drift-changed"], StringComparison.Ordinal); // no cause without evidence
    }

    [Fact]
    public void F1_04_a_missing_token_reads_as_windows_default_on_where_observed_and_default_unknown_elsewhere_in_both_languages()
    {
        // The overview gives DefaultOn on the observed build and NotSet elsewhere (Core, GraphicsFactsF1Tests); here, the words each renders.
        var en = Strings("en");
        var ru = Strings("ru");
        Assert.Contains("on", en["Graphics.Token.DefaultOn"], StringComparison.Ordinal);
        Assert.Contains("this Windows build", en["Graphics.Token.DefaultOn"], StringComparison.Ordinal);
        Assert.Contains("isn't known on this Windows build", en["Graphics.Token.NotSet"], StringComparison.Ordinal);
        Assert.Contains("неизвестно", ru["Graphics.Token.NotSet"], StringComparison.Ordinal);
        Assert.Contains("сборк", ru["Graphics.Token.DefaultOn"], StringComparison.Ordinal);
        Assert.NotEqual(en["Graphics.Token.DefaultOn"], en["Graphics.Token.NotSet"]);
        Assert.NotEqual(ru["Graphics.Token.DefaultOn"], ru["Graphics.Token.NotSet"]);
    }

    [Fact]
    public void The_plans_drift_section_is_read_only_and_named()
    {
        var page = App("Pages", "OptimizePage.xaml");
        var vm = App("OptimizeViewModel.cs");

        Assert.Matches(@"Command=""\{Binding OpenActivityForDrift\}""[^>]*AutomationProperties\.Name=""\{l:T Plan\.Drift\.OpenActivity\}""", page);
        Assert.Matches(@"Header=""\{Binding DriftHeader\}"" AutomationProperties\.Name=""\{Binding DriftHeader\}""", page);
        Assert.Contains("OpenActivityForDrift = new RelayCommand(() => _openActivity(DriftRunId));", vm, StringComparison.Ordinal); // it only opens Activity
    }

    [GeneratedRegex(@"Command=""\{Binding (\w+)\}""")]
    private static partial Regex CommandBinding();

    [GeneratedRegex(@"public (?:Async|Relay)Command(?:<\w+>)? (\w+) \{")]
    private static partial Regex PublicCommand();

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comment();
}
