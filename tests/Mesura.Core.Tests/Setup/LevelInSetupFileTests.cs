using System.Text.Json.Nodes;
using Mesura.Core.Apps;
using Mesura.Core.Hardware;
using Mesura.Core.Profiles;
using Mesura.Core.Setup;
using Mesura.Core.Tests.Windows;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Setup;

/// <summary>
/// A level saved in a PC setup, and what each version makes of the file. The published 1.0.0 applies a level a file names in <c>windowsPresets</c> as a whole, with every app it removes, so a file that
/// named Maximum performance there cost the second PC apps nobody chose to remove (vault D075). The level's name now stands where 1.0.0 doesn't look, and its settings are listed one by one.
/// These tests read a file the way 1.0.0 does (the fields it knows, the operations it has); what the real 1.0.0 does with the same files is checked in Windows Sandbox (level-files.ps1).
/// </summary>
public sealed class LevelInSetupFileTests
{
    private const string Balanced = "381b4222-f694-41f0-9685-ff5bb260df2e";
    private const string Solitaire = "Microsoft.MicrosoftSolitaireCollection";
    private const string OwnApp = "Contoso.MyOwnApp";

    private static readonly WindowsCatalog Catalog = WindowsCatalog.Default;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // ---- the PCs ------------------------------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>A desktop with an NVMe drive, a SATA one and a Realtek adapter; <paramref name="twoDies"/>: a Ryzen X3D with two core dies, for which the levels leave some settings out.</summary>
    private static HardwareProfile Desktop(bool twoDies = false) => new(
        new WindowsPlatform(26100, "Professional", "24H2", true), DeviceForm.Desktop, new PowerPlatform(false, false, true),
        twoDies ? new CpuProfile("AMD Ryzen 9 7950X3D 16-Core Processor", CpuMaker.Amd, 16, 32, false, [new CacheGroup(3, 96L << 20, 16), new CacheGroup(3, 32L << 20, 16)])
            : new CpuProfile("Test CPU", CpuMaker.Intel, 8, 16, false, [new CacheGroup(3, 30L << 20, 16)]),
        32UL << 30, [new GpuProfile("Test GPU", GpuMaker.Nvidia, 0x10DE, 1, "1.0", false)],
        [new DiskProfile("NVMe", StorageClass.Nvme, 1, true, Mesura.Core.Raw.BusKind.Nvme), new DiskProfile("SSD", StorageClass.Ssd, 1, false, Mesura.Core.Raw.BusKind.Sata)],
        [new NetworkProfile("Ethernet", AdapterKind.Ethernet, "Realtek", true)]);

    private static string FullName(string app) => $"{app}_1.0.0.0_x64__8wekyb3d8bbwe";

    /// <summary>Every app an entry of the catalog can remove, and one of the user's own.</summary>
    private static readonly string[] EveryApp = [.. Catalog.Operations.SelectMany(o => o.AppxSettings).Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase), OwnApp];

    /// <summary>A Windows on which nothing a level sets is set yet, with these apps.</summary>
    private static FakeWindows Pc(params string[] apps)
    {
        var pc = new FakeWindows { HasBattery = false, ModernStandby = false, HybridCpu = false, PolicyEdition = true, PhysicalMemoryBytes = 32UL << 30, Effect = "enabled" };
        foreach (var setting in Catalog.Operations.SelectMany(o => o.PowerSettings.Select(s => s.Setting).Concat(o.PowerPlan?.PlanValues.Select(v => v.Setting) ?? [])))
        {
            pc.PowerSettings[$"{Balanced}|{setting}"] = 7;
            pc.PowerSettingsDc[$"{Balanced}|{setting}"] = 42;
        }

        foreach (var service in Catalog.Operations.SelectMany(o => o.Services))
        {
            pc.Services[service.Name] = 2;
        }

        foreach (var task in Catalog.Operations.SelectMany(o => o.Tasks))
        {
            pc.Tasks[task.Path] = FeatureState.Enabled;
        }

        foreach (var feature in Catalog.Operations.SelectMany(o => o.Features))
        {
            pc.Features[feature.Name] = FeatureState.Enabled;
        }

        pc.Adapters =
        [
            new AdapterReading("{11111111-2222-3333-4444-555555555555}", "Ethernet", "Realtek PCIe GbE Family Controller", "Realtek", 0x10EC, "10.50.0.0", "2023-01-01", AdapterKind.Ethernet, true, true,
                new[] { "*InterruptModeration", "*EEE" }.ToDictionary(k => k, k => new AdapterPropertyReading(k, k, "1", "Enabled", ["0", "1"], ["Disabled", "Enabled"])),
                new Dictionary<string, bool>(), true),
        ];
        pc.System["mmagent:memorycompression"] = "enabled";
        pc.Apps.UnionWith(apps.Select(FullName));
        return pc;
    }

    private static string[] Apps(FakeWindows pc) => [.. pc.Apps.Select(a => a.Split('_')[0]).Order(StringComparer.Ordinal)];

    private static PlanningContext Context(FakeWindows pc, HardwareProfile hardware) => PlanningContext.Reading(Catalog, hardware, pc);

    private static IReadOnlyList<WindowsOpOutcome> Apply(FakeWindows pc, IEnumerable<WindowsOperation> operations)
    {
        var outcomes = new WindowsConfigurator(pc, pc).Apply(operations, Token);
        Assert.DoesNotContain(outcomes, o => !o.Ok);
        pc.Effect = "disabled"; // what Windows says of the settings it is asked about, once they are applied
        return outcomes;
    }

    /// <summary>Everything a test compares before and after, in words.</summary>
    private static string[] State(FakeWindows pc) =>
    [
        .. pc.Registry.Select(v => $"{v.Key}={v.Value.Value}").Concat(pc.Services.Select(s => $"service {s.Key}={s.Value}")).Concat(pc.Tasks.Select(t => $"task {t.Key}={t.Value}"))
            .Concat(pc.Features.Select(f => $"feature {f.Key}={f.Value}")).Concat(pc.System.Select(s => $"{s.Key}={s.Value}")).Concat(pc.Schemes.Select(s => $"plan {s}"))
            .Concat(pc.PowerSettings.Where(p => pc.Schemes.Contains(p.Key.Split('|')[0])).Select(p => $"power {p.Key}={p.Value}")).Append($"active plan {pc.Active}")
            .Concat(pc.Adapters!.SelectMany(a => a.Properties.Select(p => $"adapter {p.Key}={p.Value.RegistryValue}").Append($"adapter power={a.AllowTurnOff}")))
            .Concat(pc.Apps.Select(a => $"app {a}")).Order(StringComparer.Ordinal),
    ];

    /// <summary>A PC on which the level was chosen on Optimization and is in place; of the apps it removes, Solitaire was there.</summary>
    private static FakeWindows WithLevel(string level, HardwareProfile hardware)
    {
        var pc = Pc(Solitaire, OwnApp);
        Apply(pc, LevelPlanning.Plan(Catalog.PresetById(level)!, Context(pc, hardware)).OperationIds.Select(id => Catalog.ById(id)!));
        Assert.True(LevelPlanning.InPlace(Catalog.PresetById(level)!, Context(pc, hardware)));
        return pc;
    }

    // ---- saving, as ProfileRunner.Capture does ------------------------------------------------------------------------------------------------------------------------------------

    private static string Save(FakeWindows pc, string level, HardwareProfile hardware, params string[] chosenBesides)
    {
        var context = Context(pc, hardware);
        var preset = Catalog.PresetById(level)!;
        var chosen = LevelPlanning.Plan(preset, context).Entries.Where(e => e.Entry.Role == EntryRole.Default).Select(e => e.OperationId).Concat(chosenBesides);
        string[] removed = Apps(pc).Contains(Solitaire) ? [] : [Solitaire];
        return (SetupProfile.FromMachine("my-pc", SetupProfile.SavedOnPrefix + "2026-12-24.", [], Catalog.Operations.Select(o => context.Evaluate(o.Id)!), null,
            LevelPlanning.SavedLevel(preset, context), null, chosen.ToHashSet(StringComparer.OrdinalIgnoreCase), removed) with { SavedWith = "1.1.0-preview.1" }).ToJson();
    }

    // ---- reading, as the published 1.0.0 does -------------------------------------------------------------------------------------------------------------------------------------

    private static readonly IReadOnlyDictionary<string, bool> In100 = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "setup-files", "operations-1.0.0.txt"))
        .Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split(' ')).ToDictionary(l => l[0], l => l.Length > 1, StringComparer.OrdinalIgnoreCase);

    private static string[] Listed(string file, string field) => [.. (JsonNode.Parse(file)![field]?.AsArray() ?? []).Select(n => n!.GetValue<string>())];

    /// <summary>
    /// What 1.0.0 applies from a file (f6fc018: <c>SetupProfile.Parse</c>, <c>ResolveWindows</c>, <c>ProfileRunner.Run</c>): it skips fields it doesn't know without a word, refuses a file that names an
    /// operation it doesn't have, plans every level in <c>windowsPresets</c> with all its defaults, removals of apps among them, and then takes the single operations. One of those must meet every
    /// condition any level puts on it (its <c>LeftOutByLevel</c>, written out here because this version's differs: it takes Balanced Mesura on any PC, 1.0.0 on a two-die X3D only).
    /// </summary>
    private static IReadOnlyList<WindowsOperation> ReadBy100(string file, PlanningContext context)
    {
        Assert.All(Listed(file, "windows"), id => Assert.True(In100.ContainsKey(id), $"1.0.0 doesn't have {id} and would refuse the file"));
        var levels = LevelPlanning.Resolve(Listed(file, "windowsPresets"), [], context, ExplicitOperations.LevelConditions); // the planner itself is unchanged since 1.0.0
        bool ForThisPc(string id)
        {
            var entries = levels.Levels.SelectMany(l => l.Profile.Entries).Where(e => e.OperationId == id).ToList();
            entries = entries.Count > 0 ? entries : [.. context.Profiles.Profiles.SelectMany(p => p.Entries).Where(e => e.OperationId == id)];
            return entries.Where(e => e.When is not null).Select(e => e.When!).Concat(context.Profiles.RestrictionsFor(id).Select(r => r.When)).All(when => when.Holds(context.Hardware!, out _) == true);
        }

        return [.. levels.Operations.Concat(Listed(file, "windows").Where(ForThisPc).Select(id => Catalog.ById(id)!)).DistinctBy(o => o.Id)];
    }

    // ---- the regression -----------------------------------------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("recommended-gaming", false)]
    [InlineData("maximum-performance", false)]
    [InlineData("maximum-performance", true)]
    public void A_file_that_carries_a_level_makes_1_0_0_remove_no_app(string level, bool twoDies)
    {
        var file = Save(WithLevel(level, Desktop(twoDies)), level, Desktop(twoDies));
        var second = Pc(EveryApp);
        var before = Apps(second);

        Apply(second, ReadBy100(file, Context(second, Desktop(twoDies))));

        Assert.Equal(before, Apps(second));
    }

    [Fact]
    public void The_same_reading_of_the_old_format_does_remove_them()
    {
        // The proof that the test above can fail: the file as candidate 794250d wrote it, with the level's name where 1.0.0 looks.
        var second = Pc(EveryApp);

        Apply(second, ReadBy100(SavedByCandidateD, Context(second, Desktop())));

        Assert.DoesNotContain("Clipchamp.Clipchamp", Apps(second));
        Assert.DoesNotContain("Microsoft.BingNews", Apps(second));
        Assert.Contains(OwnApp, Apps(second));
    }

    [Theory]
    [InlineData("recommended-gaming")]
    [InlineData("maximum-performance")]
    public void A_file_that_carries_a_level_names_it_only_where_1_0_0_does_not_look_and_lists_nothing_that_removes_an_app(string level)
    {
        var file = Save(WithLevel(level, Desktop()), level, Desktop());

        Assert.Equal([level], Listed(file, "levels"));
        Assert.DoesNotContain("windowsPresets", file, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Listed(file, "windows"), id => In100[id]);
        Assert.Equal([Solitaire], level == LevelPlanning.MaximumId ? Listed(file, "removedApps") : [Solitaire]);
    }

    [Theory]
    [InlineData("recommended-gaming", "power.mesura-balanced-plan")]
    [InlineData("maximum-performance", null)]
    public void An_older_version_finds_every_setting_of_the_level_in_the_list_the_power_plan_first(string level, string? leftOut)
    {
        var first = WithLevel(level, Desktop());
        var listed = Listed(Save(first, level, Desktop()), "windows");

        var plan = LevelPlanning.Plan(Catalog.PresetById(level)!, Context(first, Desktop()));
        var ofLevel = plan.Entries.Where(e => e.Entry.Role == EntryRole.Default && e.State is EntryState.Applied or EntryState.Waiting && e.Operation!.AppxSettings.Count == 0).Select(e => e.OperationId);
        Assert.Equal(ofLevel.Order(StringComparer.Ordinal), listed.Order(StringComparer.Ordinal));
        Assert.True(listed.Length > 20);
        Assert.NotNull(Catalog.ById(listed[0])!.PowerPlan); // settings are written into the plan in use, so the switch comes before them
        Assert.DoesNotContain(listed.Skip(1), id => Catalog.ById(id)!.PowerPlan is not null);

        // What it makes of the list: everything but the power plan of Mesura Reference, which it takes for a two-die X3D's (known limit; the Sandbox check shows the same of the real 1.0.0).
        var second = Pc(EveryApp);
        var before = State(second);
        var file = Save(first, level, Desktop());
        var applied = ReadBy100(file, Context(second, Desktop()));
        Assert.Equal(listed.Where(id => id != leftOut), applied.Select(o => o.Id));
        var outcomes = Apply(second, applied);
        Assert.Equal(leftOut is null, second.Active != Balanced);

        var again = Apply(second, ReadBy100(file, Context(second, Desktop())));
        Assert.DoesNotContain(again, o => o.Changes.Count > 0);

        var undone = new WindowsConfigurator(second, second).Revert(outcomes);
        Assert.DoesNotContain(undone, o => !o.Ok);
        Assert.Equal(before, State(second));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Known_limit_in_1_0_0_a_level_saved_on_other_hardware_switches_no_power_plan(bool firstTwoDies, bool secondTwoDies)
    {
        // The list is of the first PC's settings, and each of these two kinds of PC has a plan of its own. This version plans the level again for the second PC; 1.0.0 only has the list.
        var file = Save(WithLevel("maximum-performance", Desktop(firstTwoDies)), "maximum-performance", Desktop(firstTwoDies));
        var second = Pc(EveryApp);

        Apply(second, ReadBy100(file, Context(second, Desktop(secondTwoDies))));

        Assert.Equal(Balanced, second.Active);
        Assert.Equal(EveryApp.Order(StringComparer.Ordinal), Apps(second));
    }

    // ---- this version -------------------------------------------------------------------------------------------------------------------------------------------------------------

    private static (IReadOnlyList<WindowsOperation> Settings, IReadOnlyList<AppRemoval> Removals, WindowsResolution Resolution) Read(string file, PlanningContext context)
    {
        var profile = SetupProfile.Parse(file, AppCatalog.Default, Catalog);
        var resolution = profile.ResolveWindows(context);
        var (settings, removals) = AppRemoval.Split(profile, resolution, context);
        return (settings, removals, resolution);
    }

    [Theory]
    [InlineData("recommended-gaming", false, false)]
    [InlineData("maximum-performance", false, false)]
    [InlineData("maximum-performance", true, true)]
    [InlineData("maximum-performance", false, true)] // from an ordinary PC to a two-die X3D, and back: the level is planned for the PC it is restored on
    [InlineData("maximum-performance", true, false)]
    public void This_version_plans_the_level_for_the_second_pc_and_the_list_beside_its_name_changes_nothing(string level, bool firstTwoDies, bool secondTwoDies)
    {
        var file = Save(WithLevel(level, Desktop(firstTwoDies)), level, Desktop(firstTwoDies));
        var second = Pc();
        var context = Context(second, Desktop(secondTwoDies));

        var read = Read(file, context);

        Assert.Equal(LevelPlanning.Plan(Catalog.PresetById(level)!, context).OperationIds.Where(id => Catalog.ById(id)!.AppxSettings.Count == 0), read.Settings.Select(o => o.Id));
        Apply(second, read.Settings);
        Assert.True(LevelPlanning.InPlace(Catalog.PresetById(level)!, Context(second, Desktop(secondTwoDies))));

        var again = Read(file, Context(second, Desktop(secondTwoDies)));
        Assert.Empty(again.Settings); // in place: a second restore has nothing to do
    }

    [Fact]
    public void This_version_offers_the_app_that_was_removed_on_the_first_pc_and_touches_no_other()
    {
        var file = Save(WithLevel("maximum-performance", Desktop()), "maximum-performance", Desktop());
        var second = Pc(EveryApp);

        var read = Read(file, Context(second, Desktop()));
        Apply(second, read.Settings);

        Assert.Equal(EveryApp.Order(StringComparer.Ordinal), Apps(second));
        Assert.Equal([Solitaire], read.Removals.Where(r => r.State == RemovalState.CanRemove).Select(r => r.Package));

        Apply(second, AppRemoval.Confirmed(read.Removals, new HashSet<string> { Solitaire, "Microsoft.BingNews" }));
        Assert.Equal(EveryApp.Where(a => a != Solitaire).Order(StringComparer.Ordinal), Apps(second));
    }

    [Fact]
    public void An_optional_entry_of_the_level_travels_only_when_it_was_chosen_here()
    {
        const string Transparency = "visual.transparency-off";
        Assert.Contains(Transparency, Catalog.PresetById("maximum-performance")!.OptionalIds);
        var pc = WithLevel("maximum-performance", Desktop());
        Apply(pc, [Catalog.ById(Transparency)!]);

        Assert.DoesNotContain(Transparency, Listed(Save(pc, "maximum-performance", Desktop()), "windows"));
        var file = Save(pc, "maximum-performance", Desktop(), Transparency);
        Assert.Contains(Transparency, Listed(file, "windows"));
        Assert.Contains(Transparency, Read(file, Context(Pc(), Desktop())).Settings.Select(o => o.Id));
    }

    [Fact]
    public void The_settings_counted_beside_a_level_are_not_its_own()
    {
        var pc = WithLevel("maximum-performance", Desktop());
        Assert.Equal(0, SetupProfile.Parse(Save(pc, "maximum-performance", Desktop()), AppCatalog.Default, Catalog).SettingsBesideLevel(Catalog));

        Apply(pc, [Catalog.ById("visual.transparency-off")!]);
        Assert.Equal(1, SetupProfile.Parse(Save(pc, "maximum-performance", Desktop(), "visual.transparency-off"), AppCatalog.Default, Catalog).SettingsBesideLevel(Catalog));

        // Without a level each setting counts, and an old file's entry that removes an app doesn't.
        const string Old = """{ "kind": "Mesura.SetupProfile", "schemaVersion": 1, "name": "old", "windows": [ "explorer.show-extensions", "apps.remove-solitaire" ] }""";
        Assert.Equal(1, SetupProfile.Parse(Old, AppCatalog.Default, Catalog).SettingsBesideLevel(Catalog));
    }

    [Fact]
    public void A_file_that_names_a_level_the_old_way_is_read_as_before_and_written_the_safe_way()
    {
        const string From100 = """{ "kind": "Mesura.SetupProfile", "schemaVersion": 1, "name": "old", "windows": [ "explorer.show-extensions" ], "windowsPresets": [ "maximum-performance" ] }""";
        foreach (var file in new[] { From100, SavedByCandidateD })
        {
            var profile = SetupProfile.Parse(file, AppCatalog.Default, Catalog);
            Assert.Equal(["maximum-performance"], profile.WindowsPresets);
            var written = profile.ToJson();

            Assert.Empty(Listed(written, "windowsPresets"));
            var again = SetupProfile.Parse(written, AppCatalog.Default, Catalog);
            Assert.Equal(profile.WindowsPresets, again.WindowsPresets);
            Assert.Equal(profile.Windows, again.Windows);
        }
    }

    [Theory]
    [InlineData("\"levels\": [\"a-level-of-another-version\"], \"windows\": [\"explorer.show-extensions\"]")]
    [InlineData("\"levels\": [null], \"windows\": [\"explorer.show-extensions\"]")]
    [InlineData("\"levels\": [\"\"]")]
    [InlineData("\"levels\": []")]
    public void A_level_that_is_unknown_or_empty_is_refused_with_a_reason_and_nothing_is_guessed(string body) =>
        Assert.Throws<FormatException>(() => SetupProfile.Parse($$"""{ "kind": "Mesura.SetupProfile", "schemaVersion": 1, "name": "x", {{body}} }""", AppCatalog.Default, Catalog));

    [Fact]
    public void A_level_named_in_both_fields_is_planned_once()
    {
        var profile = SetupProfile.Parse("""{ "kind": "Mesura.SetupProfile", "schemaVersion": 1, "name": "x", "windowsPresets": [ "maximum-performance" ], "levels": [ "Maximum-Performance" ] }""", AppCatalog.Default, Catalog);

        Assert.Equal(["maximum-performance"], profile.WindowsPresets);
    }

    // ---- the files the Sandbox check opens ----------------------------------------------------------------------------------------------------------------------------------------

    private static string SavedByCandidateD => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "setup-files", "maximum-performance.794250d.profile.json"));

    [Theory]
    [InlineData("recommended-gaming")]
    [InlineData("maximum-performance")]
    public void The_committed_files_are_what_this_code_writes(string level)
    {
        // level-files.ps1 opens these with the real builds. When this fails because the format was changed on purpose, take the new text and run that scenario again.
        var written = Save(WithLevel(level, Desktop()), level, Desktop()).ReplaceLineEndings("\n") + "\n";

        Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "setup-files", level + ".profile.json")).ReplaceLineEndings("\n"), written);
    }
}
