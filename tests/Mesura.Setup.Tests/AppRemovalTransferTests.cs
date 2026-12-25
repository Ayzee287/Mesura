using System.Text.Json.Nodes;
using Mesura.Core.Apps;
using Mesura.Core.Setup;
using Mesura.Core.Windows;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Profiles;

namespace Mesura.Setup.Tests;

/// <summary>
/// A PC setup carried from one PC to another must never cost the second PC an app nobody chose to remove. Up to 1.0.0 (and in the 1.1.0-preview.1 candidates) an app that was never on the first PC
/// read as "removed" there, was saved as a choice, and the restore removed it. Each test ends by looking at the apps that are on the second PC, not at the plan.
/// </summary>
public sealed class AppRemovalTransferTests : IDisposable
{
    private const string Solitaire = "Microsoft.MicrosoftSolitaireCollection";
    private const string Weather = "Microsoft.BingWeather";
    private const string Netflix = "4DF9E0F8.Netflix";
    private const string StoreSpotify = "SpotifyAB.SpotifyMusic";
    private const string Unknown = "Contoso.MyOwnApp";

    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-transfer-tests-").FullName;
    private DateTimeOffset _now = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private DateTimeOffset Next() => _now = _now.AddMinutes(1);

    // ---- what a user does ---------------------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>Removes apps (or applies settings) on a PC through Mesura, as the Declutter page and the levels do: applied by the engine and recorded in that PC's history.</summary>
    private SetupRun ApplyWithMesura(StandInPc pc, params string[] operationIds)
    {
        var started = Next();
        var id = SetupRun.NewId(started, "windows-apply");
        var steps = new WindowsConfigurator(pc, pc).Apply(operationIds.Select(o => WindowsCatalog.Default.ById(o)!), CancellationToken.None, new RunJournalFile(pc.Store, id, "windows-apply", started));
        var run = SetupRun.Create(id, "windows-apply", null, SetupRun.Stamp(started), SetupRun.Stamp(_now), [], [], steps);
        pc.Store.WriteRunRecord(id, run.ToJson());
        return run;
    }

    /// <summary>Undo in Activity: put back by the engine and recorded.</summary>
    private SetupRun Undo(StandInPc pc, SetupRun run)
    {
        var started = Next();
        var id = SetupRun.NewId(started, "undo");
        var steps = new WindowsConfigurator(pc, pc).Revert(run.WindowsSteps, new RunJournalFile(pc.Store, id, "undo", started));
        var undo = SetupRun.Create(id, "undo", null, SetupRun.Stamp(started), SetupRun.Stamp(_now), [], [], steps) with { UndoOf = run.Id };
        pc.Store.WriteRunRecord(id, undo.ToJson());
        return undo;
    }

    private static AppInstallService NoApps() => new(new NoWingetApps());

    private string Save(StandInPc pc, string? outcome = null) =>
        ProfileRunner.Capture("my-pc", "my-pc.settings.json", AppCatalog.Default, NoApps(), WindowsCatalog.Default, pc, TestPlanning.Desktop(), "2026-12-24T09:00:00Z",
            outcome, includeSettings: false, history: pc.Store).Profile.ToJson();

    /// <summary>A first PC somebody set up: one setting chosen through Mesura, so there is something to save beside the apps.</summary>
    private StandInPc SetUp(params string[] apps)
    {
        var pc = new StandInPc(_dir, apps);
        ApplyWithMesura(pc, "explorer.show-extensions");
        return pc;
    }

    private ProfilePlan Open(StandInPc pc, string file) =>
        ProfileRunner.Plan(SetupProfile.Parse(file, AppCatalog.Default), _dir, AppCatalog.Default, NoApps(), TestPlanning.For(pc, TestPlanning.Desktop()), pc.Store);

    private SetupRun Run(StandInPc pc, ProfilePlan plan, params string[] confirmed) =>
        ProfileRunner.Run(plan, NoApps(), pc.Store, Next, null, CancellationToken.None, new WindowsConfigurator(pc, pc), removeApps: confirmed.ToHashSet(StringComparer.OrdinalIgnoreCase));

    private static string OldFile(string body) => $$"""{ "kind": "Mesura.SetupProfile", "schemaVersion": 1, "name": "old", {{body}} }""";

    private static IEnumerable<(string Package, RemovalState State)> States(ProfilePlan plan) => plan.Removals.Select(r => (r.Package, r.State));

    private static void Has(StandInPc pc, params string[] apps) => Assert.Equal(apps.Order(StringComparer.Ordinal), pc.Apps.Order(StringComparer.Ordinal));

    // ---- the first PC: what is saved --------------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void An_app_that_was_never_on_the_first_pc_stays_on_the_second()
    {
        var first = SetUp();
        var second = new StandInPc(_dir, Solitaire, Weather, Unknown);

        var plan = Open(second, Save(first));
        Run(second, plan, Solitaire, Weather); // even asked for: the file offers nothing to confirm

        Assert.Empty(plan.Removals);
        Has(second, Solitaire, Weather, Unknown);
    }

    [Fact]
    public void An_app_on_both_pcs_that_nobody_removed_stays()
    {
        var first = SetUp(Solitaire);
        var second = new StandInPc(_dir, Solitaire);

        Run(second, Open(second, Save(first)));

        Has(second, Solitaire);
        Has(first, Solitaire);
    }

    [Fact]
    public void A_removed_app_is_offered_by_name_and_goes_only_when_it_is_confirmed()
    {
        var first = new StandInPc(_dir, Solitaire, Weather, Unknown);
        ApplyWithMesura(first, "apps.remove-solitaire");
        var file = Save(first);
        var second = new StandInPc(_dir, Solitaire, Weather, Unknown);

        var plan = Open(second, file);
        Assert.Equal([(Solitaire, RemovalState.CanRemove)], States(plan));
        Assert.DoesNotContain(plan.Windows, o => o.AppxSettings.Count > 0);

        Run(second, plan);
        Has(second, Solitaire, Weather, Unknown); // run without the confirmation: nothing is removed

        Run(second, Open(second, file), Solitaire);
        Has(second, Weather, Unknown);
    }

    [Fact]
    public void Of_an_entry_that_removes_several_apps_only_the_one_that_was_there_travels()
    {
        // "Promoted streaming apps" removes four. The first PC only had Netflix; Spotify on the second was never anybody's choice.
        var first = new StandInPc(_dir, Netflix);
        ApplyWithMesura(first, "apps.remove-promoted-streaming");
        var second = new StandInPc(_dir, Netflix, StoreSpotify);

        var plan = Open(second, Save(first));
        Run(second, plan, Netflix, StoreSpotify);

        Assert.Equal([(Netflix, RemovalState.CanRemove), (StoreSpotify, RemovalState.NotSaid)], States(plan));
        Has(second, StoreSpotify);
    }

    [Fact]
    public void An_app_mesura_found_already_missing_is_not_saved_as_removed()
    {
        var first = SetUp();
        var run = ApplyWithMesura(first, "apps.remove-solitaire");
        Assert.Equal(WindowsOpStatus.AlreadyApplied, Assert.Single(run.WindowsSteps).Status);
        var second = new StandInPc(_dir, Solitaire);

        Run(second, Open(second, Save(first)), Solitaire);

        Has(second, Solitaire);
    }

    [Fact]
    public void A_removal_undone_on_the_first_pc_does_not_travel_even_if_the_app_is_gone_again_by_other_means()
    {
        var first = SetUp(Solitaire);
        Undo(first, ApplyWithMesura(first, "apps.remove-solitaire"));
        Has(first, Solitaire);
        first.Apps.Remove(Solitaire); // uninstalled in Windows later
        var second = new StandInPc(_dir, Solitaire);

        Run(second, Open(second, Save(first)), Solitaire);

        Has(second, Solitaire);
    }

    [Fact]
    public void An_app_that_came_back_on_the_first_pc_is_not_saved_as_removed()
    {
        var first = new StandInPc(_dir, Solitaire);
        ApplyWithMesura(first, "apps.remove-solitaire");
        first.Install(Solitaire); // from the Store

        Assert.Empty(SetupProfile.Parse(OldFile("\"apps\": [\"brave\"]"), AppCatalog.Default).RemovedApps);
        Assert.DoesNotContain("removedApps", Save(first), StringComparison.Ordinal);
    }

    [Fact]
    public void With_the_list_of_installed_apps_unread_no_removal_is_saved()
    {
        var first = new StandInPc(_dir, Solitaire);
        ApplyWithMesura(first, "apps.remove-solitaire");
        first.AppsReadable = false;

        Assert.DoesNotContain("removedApps", Save(first), StringComparison.Ordinal);
    }

    [Fact]
    public void Another_users_removal_is_not_saved()
    {
        var first = new StandInPc(_dir, Solitaire);
        ApplyWithMesura(first, "apps.remove-solitaire");
        first.User = first.User with { Sid = "S-1-5-21-1-1-1-1002" };

        Assert.DoesNotContain("removedApps", Save(first), StringComparison.Ordinal);
    }

    [Fact]
    public void An_older_mesura_reads_the_new_file_without_any_removal_in_it()
    {
        // Up to 1.0.0 "windows" is applied as it is listed, so a removal never stands there; the new field is one it doesn't know and skips.
        var first = new StandInPc(_dir, Solitaire);
        ApplyWithMesura(first, "apps.remove-solitaire", "explorer.show-extensions");
        var file = JsonNode.Parse(Save(first))!;

        Assert.Equal(1, (int)file["schemaVersion"]!);
        Assert.Equal([Solitaire], file["removedApps"]!.AsArray().Select(a => (string)a!));
        Assert.Equal(["explorer.show-extensions"], file["windows"]!.AsArray().Select(a => (string)a!));
    }

    // ---- older and damaged files ------------------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void An_old_backup_with_entries_that_may_be_there_by_chance_removes_nothing_and_says_what_stays()
    {
        var second = new StandInPc(_dir, Solitaire, Unknown);
        var plan = Open(second, OldFile("\"windows\": [\"apps.remove-solitaire\", \"apps.remove-bing-weather\", \"explorer.show-extensions\"]"));

        Assert.Equal([(Solitaire, RemovalState.NotSaid)], States(plan)); // Weather isn't here, so there is nothing to say about it
        Assert.Equal(["explorer.show-extensions"], plan.Windows.Select(o => o.Id));

        var run = Run(second, plan, Solitaire, Weather);

        Has(second, Solitaire, Unknown);
        Assert.Equal("explorer.show-extensions", Assert.Single(run.WindowsSteps).OperationId); // the settings of an old file are still restored
    }

    [Theory]
    [InlineData("\"windowsPresets\": [\"maximum-performance\"]")]
    [InlineData("\"windowsPresets\": [\"maximum-performance\", \"recommended-gaming\"]")]
    [InlineData("\"windowsPresets\": [\"reference-convenience\"]")]
    public void A_level_or_a_collection_named_in_a_backup_removes_no_app(string body)
    {
        // Maximum performance removes eighteen apps when it is chosen on Optimization. A backup that only names it doesn't say which of them were on the first PC.
        var second = new StandInPc(_dir, Solitaire, Weather, Netflix, Unknown);
        var plan = Open(second, OldFile(body));

        Run(second, plan, Solitaire, Weather, Netflix);

        Has(second, Solitaire, Weather, Netflix, Unknown);
        Assert.NotEmpty(plan.Removals);
        Assert.All(plan.Removals, r => Assert.Equal(RemovalState.NotSaid, r.State));
        Assert.NotEmpty(plan.Windows); // the rest of the level is planned as before
    }

    [Fact]
    public void A_saved_level_offers_the_apps_it_really_removed_on_the_first_pc_and_no_other()
    {
        var first = new StandInPc(_dir, Solitaire);
        var maximum = WindowsCatalog.Default.PresetById("maximum-performance")!;
        ApplyWithMesura(first, [.. maximum.OperationIds.Where(id => WindowsCatalog.Default.ById(id)!.AppxSettings.Count > 0)]);
        var file = JsonNode.Parse(Save(first))!;
        file["windowsPresets"] = new JsonArray("maximum-performance");
        var second = new StandInPc(_dir, Solitaire, Weather);

        var plan = Open(second, file.ToJsonString());
        Run(second, plan, Solitaire, Weather);

        Assert.Equal([(Solitaire, RemovalState.CanRemove), (Weather, RemovalState.NotSaid)], States(plan));
        Has(second, Weather);
    }

    [Theory]
    [InlineData("\"removedApps\": null, \"windows\": [\"explorer.show-extensions\"]")]
    [InlineData("\"removedApps\": [], \"windows\": [\"explorer.show-extensions\"]")]
    [InlineData("\"removedApps\": [null, \"\", \"   \"], \"windows\": [\"explorer.show-extensions\"]")]
    [InlineData("\"removedApps\": [\"*\", \"Microsoft\", \"Microsoft.\", \"Contoso.MyOwnApp\", \"apps.remove-solitaire\"], \"windows\": [\"explorer.show-extensions\"]")]
    [InlineData("\"removedApps\": [\"Microsoft.WindowsStore\"], \"windows\": [\"explorer.show-extensions\"]")]
    public void Missing_partial_and_unknown_removal_entries_remove_nothing(string body)
    {
        var second = new StandInPc(_dir, Solitaire, Unknown, "Microsoft.WindowsStore");
        var plan = Open(second, OldFile(body));

        Run(second, plan, Solitaire, Unknown, "Microsoft.WindowsStore", "*", "Microsoft", "apps.remove-solitaire");

        Assert.DoesNotContain(plan.Removals, r => r.State == RemovalState.CanRemove);
        Has(second, Solitaire, Unknown, "Microsoft.WindowsStore");
    }

    [Theory]
    [InlineData("\"windows\": [null]")]
    [InlineData("\"windowsPresets\": [null]")]
    [InlineData("\"apps\": [null]")]
    public void A_file_with_an_empty_entry_is_refused_with_a_reason_and_nothing_runs(string body) =>
        Assert.Throws<FormatException>(() => SetupProfile.Parse(OldFile(body), AppCatalog.Default));

    private const string SavedByAnOlderMesura = "\"description\": \"Saved from a PC by Mesura on 2026-11-20.\", ";

    [Fact]
    public void A_service_an_older_mesura_saved_without_asking_is_not_switched_off_until_it_is_confirmed()
    {
        // 1.0.0 saved Windows Search as "off" from an untouched Windows where it happened to be off (Windows Sandbox, 2026-12-24). Whether somebody chose that, the file doesn't say.
        var file = OldFile(SavedByAnOlderMesura + "\"windows\": [\"services.windows-search-off\", \"explorer.show-extensions\"]");
        var second = new StandInPc(_dir) { Services = { ["WSearch"] = 2 } };

        var plan = Open(second, file);
        Assert.Equal(["explorer.show-extensions"], plan.Windows.Select(o => o.Id));
        Assert.Equal(["services.windows-search-off"], plan.Uncertain.Select(o => o.Id));
        Run(second, plan);
        Assert.Equal(2, second.Services["WSearch"]);

        ProfileRunner.Run(Open(second, file), NoApps(), second.Store, Next, null, CancellationToken.None, new WindowsConfigurator(second, second), confirmed: new HashSet<string> { "services.windows-search-off" });
        Assert.Equal(4, second.Services["WSearch"]);
        Assert.Empty(Open(second, file).Uncertain); // in place: nothing left to confirm
    }

    [Theory]
    [InlineData("\"savedWith\": \"1.1.0\", \"description\": \"Saved from a PC by Mesura on 2026-12-24.\", ")] // this version saves it only when it was chosen
    [InlineData("\"description\": \"My own list\", ")] // written by hand: every entry is there on purpose
    public void The_same_entry_is_applied_as_before_when_the_file_shows_that_it_was_meant(string head)
    {
        var second = new StandInPc(_dir) { Services = { ["WSearch"] = 2 } };
        var plan = Open(second, OldFile(head + "\"windows\": [\"services.windows-search-off\"]"));

        Run(second, plan);

        Assert.Empty(plan.Uncertain);
        Assert.Equal(4, second.Services["WSearch"]);
    }

    [Fact]
    public void A_confirmation_for_something_the_plan_does_not_hold_back_does_nothing()
    {
        var second = new StandInPc(_dir) { Services = { ["WSearch"] = 2 } };
        var plan = Open(second, OldFile("\"windows\": [\"explorer.show-extensions\"]"));

        ProfileRunner.Run(plan, NoApps(), second.Store, Next, null, CancellationToken.None, new WindowsConfigurator(second, second), confirmed: new HashSet<string> { "services.windows-search-off" });

        Assert.Equal(2, second.Services["WSearch"]);
    }

    // ---- the second PC: another set of apps, an unreadable one, stopped in the middle, undone ---------------------------------------------------------------------------------------

    [Fact]
    public void A_pc_with_another_set_of_apps_loses_only_what_was_confirmed()
    {
        var first = new StandInPc(_dir, Solitaire, Weather);
        ApplyWithMesura(first, "apps.remove-solitaire", "apps.remove-bing-weather");
        var second = new StandInPc(_dir, Weather, StoreSpotify, Unknown); // no Solitaire here

        var plan = Open(second, Save(first));
        Assert.Equal([(Solitaire, RemovalState.NotHere), (Weather, RemovalState.CanRemove)], States(plan));
        Run(second, plan, Solitaire, Weather);

        Has(second, StoreSpotify, Unknown);
    }

    [Fact]
    public void With_the_second_pcs_apps_unread_nothing_is_offered_and_nothing_goes()
    {
        var first = new StandInPc(_dir, Solitaire);
        ApplyWithMesura(first, "apps.remove-solitaire");
        var second = new StandInPc(_dir, Solitaire) { AppsReadable = false };

        var plan = Open(second, Save(first));
        Run(second, plan, Solitaire);

        Assert.Equal([(Solitaire, RemovalState.CantTell)], States(plan));
        Has(second, Solitaire);
    }

    [Fact]
    public void An_app_installed_after_the_preview_is_not_removed_by_the_run_that_follows()
    {
        var first = new StandInPc(_dir, Solitaire, Weather);
        ApplyWithMesura(first, "apps.remove-solitaire", "apps.remove-bing-weather");
        var file = Save(first);
        var second = new StandInPc(_dir, Solitaire);
        var shown = Open(second, file).Removals.Where(r => r.State == RemovalState.CanRemove).Select(r => r.Package).ToArray();
        second.Install(Weather);

        Run(second, Open(second, file), shown); // the window plans again before it runs, with what was confirmed

        Has(second, Weather);
    }

    [Fact]
    public void Undo_after_a_restore_puts_the_confirmed_apps_back_and_touches_no_other()
    {
        var first = new StandInPc(_dir, Solitaire, Weather);
        ApplyWithMesura(first, "apps.remove-solitaire", "apps.remove-bing-weather", "explorer.show-extensions");
        var second = new StandInPc(_dir, Solitaire, Weather, Unknown);
        var before = second.Values.ToDictionary();

        var run = Run(second, Open(second, Save(first)), Solitaire);
        Has(second, Weather, Unknown);
        Assert.NotEqual(before, second.Values);

        var undo = Undo(second, run);

        Has(second, Solitaire, Weather, Unknown);
        Assert.Equal(before, second.Values);
        Assert.All(undo.WindowsSteps, s => Assert.Equal(WindowsOpStatus.Reverted, s.Status));
    }

    [Fact]
    public void A_restore_that_dies_between_two_removals_is_found_undone_and_can_be_run_again()
    {
        var first = new StandInPc(_dir, Solitaire, Weather);
        ApplyWithMesura(first, "apps.remove-bing-weather", "apps.remove-solitaire");
        var file = Save(first);
        var second = new StandInPc(_dir, Solitaire, Weather, Unknown) { DiesRemoving = Solitaire };

        Assert.Throws<DiedHere>(() => Run(second, Open(second, file), Solitaire, Weather));
        Has(second, Solitaire, Unknown); // Weather went, Solitaire didn't
        second.DiesRemoving = null;

        // The next start: the journal becomes a record that holds only what really went, and its Undo puts it back.
        var report = RunRecovery.Recover(second.Store, new WindowsConfigurator(second, second).Check, (_, _) => false, Next);
        var record = Assert.Single(report.WithChanges).Record!;
        Assert.Equal([Weather], record.WindowsSteps.SelectMany(s => s.Changes).Where(c => c.Kind == ChangeKind.Appx).Select(c => c.Name));
        Undo(second, record);
        Has(second, Solitaire, Weather, Unknown);

        // And the same setup again: it asks again, and does what is confirmed now.
        var again = Open(second, file);
        Assert.Equal(2, again.Removals.Count(r => r.State == RemovalState.CanRemove));
        Run(second, again);
        Has(second, Solitaire, Weather, Unknown);
        Run(second, Open(second, file), Solitaire, Weather);
        Has(second, Unknown);
        Assert.All(Open(second, file).Removals, r => Assert.Equal(RemovalState.NotHere, r.State));
    }

    [Fact]
    public void A_setup_restored_and_saved_again_carries_only_what_was_removed_on_each_pc()
    {
        // Three PCs in a row: the middle one kept Weather, so the third isn't offered to lose it.
        var first = new StandInPc(_dir, Solitaire, Weather);
        ApplyWithMesura(first, "apps.remove-solitaire", "apps.remove-bing-weather");
        var second = new StandInPc(_dir, Solitaire, Weather);
        Run(second, Open(second, Save(first)), Solitaire);
        var third = new StandInPc(_dir, Solitaire, Weather);

        Assert.Equal([Solitaire], SetupProfile.Parse(Save(second), AppCatalog.Default).RemovedApps);
        Run(third, Open(third, Save(second)), Solitaire, Weather);

        Has(third, Weather);
    }

    [Fact]
    public void A_plan_can_never_carry_an_unconfirmed_removal_into_the_run()
    {
        // The last door: even a plan somebody put a removal into runs without it.
        var second = new StandInPc(_dir, Solitaire);
        var plan = Open(second, OldFile("\"windows\": [\"explorer.show-extensions\"]"));

        Run(second, plan with { Windows = [.. plan.Windows, WindowsCatalog.Default.ById("apps.remove-solitaire")!] });

        Has(second, Solitaire);
    }
}
