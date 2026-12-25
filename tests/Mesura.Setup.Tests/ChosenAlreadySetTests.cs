using Mesura.Core.Apps;
using Mesura.Core.Setup;
using Mesura.Core.Windows;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Profiles;

namespace Mesura.Setup.Tests;

/// <summary>
/// A setting somebody asked Mesura for that already held the wanted value: is the choice kept, does it reach another PC, is it told apart from a value that only happens to be so, and what Undo does
/// with it (check of candidate 794250d, 2026-12-24). The tests named "Known limit" hold what the engine does today where that is less than the choice deserves; each errs towards carrying too
/// little, except the one that says otherwise. Change them together with the behaviour, never alone.
/// </summary>
public sealed class ChosenAlreadySetTests : IDisposable
{
    private const string AdvertisingId = "privacy.no-advertising-id";
    private const string Extensions = "explorer.show-extensions";
    private const string Search = "services.windows-search-off";
    private const string AdvertisingValue = @"HKCU\Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo\Enabled";
    private const string ExtensionsValue = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\HideFileExt";

    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-chosen-tests-").FullName;
    private DateTimeOffset _now = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private DateTimeOffset Next() => _now = _now.AddMinutes(1);

    /// <summary>A PC whose Windows already has the advertising ID off and Windows Search disabled: nobody set them with Mesura.</summary>
    private StandInPc AlreadySet() => new(_dir) { Values = { [AdvertisingValue] = (RegistryKind.DWord, "0") }, Services = { ["WSearch"] = 4 } };

    /// <summary>A PC where neither is so.</summary>
    private StandInPc Untouched() => new(_dir) { Services = { ["WSearch"] = 2 } };

    /// <summary>Applies settings by name, and records the run by the rule both the command line and the window use: only when something changed or failed.</summary>
    private SetupRun Apply(StandInPc pc, params string[] ids)
    {
        var started = Next();
        var id = SetupRun.NewId(started, "windows-apply");
        var steps = new WindowsConfigurator(pc, pc).Apply(ids.Select(o => WindowsCatalog.Default.ById(o)!), CancellationToken.None, new RunJournalFile(pc.Store, id, "windows-apply", started));
        var run = SetupRun.Create(id, "windows-apply", null, SetupRun.Stamp(started), SetupRun.Stamp(_now), [], [], steps);
        if (steps.Any(o => o.Changes.Count > 0 || !o.Ok))
        {
            pc.Store.WriteRunRecord(id, run.ToJson());
        }

        return run;
    }

    private SetupRun Undo(StandInPc pc, SetupRun run)
    {
        var started = Next();
        var id = SetupRun.NewId(started, "windows-revert");
        var steps = new WindowsConfigurator(pc, pc).Revert(run.WindowsSteps, new RunJournalFile(pc.Store, id, "windows-revert", started));
        var undo = SetupRun.Create(id, "windows-revert", null, SetupRun.Stamp(started), SetupRun.Stamp(_now), [], [], steps, undoOf: run.Id);
        pc.Store.WriteRunRecord(id, undo.ToJson());
        return undo;
    }

    private static AppInstallService NoApps() => new(new NoWingetApps());

    private static ProfileCapture Capture(StandInPc pc, string? level = null) =>
        ProfileRunner.Capture("my-pc", "my-pc.settings.json", AppCatalog.Default, NoApps(), WindowsCatalog.Default, pc, TestPlanning.Desktop(), "2026-12-24T09:00:00Z",
            level, includeSettings: false, history: pc.Store, savedWith: "1.1.0");

    private static string[] Saved(StandInPc pc) => [.. Capture(pc).Profile.Windows.Order(StringComparer.Ordinal)];

    private SetupRun Restore(StandInPc from, StandInPc to)
    {
        var plan = ProfileRunner.Plan(SetupProfile.Parse(Capture(from).Profile.ToJson(), AppCatalog.Default), _dir, AppCatalog.Default, NoApps(),
            TestPlanning.For(to, TestPlanning.Desktop()), to.Store);
        return ProfileRunner.Run(plan, NoApps(), to.Store, Next, null, CancellationToken.None, new WindowsConfigurator(to, to));
    }

    private static WindowsOpStatus Status(SetupRun run, string id) => run.WindowsSteps.Single(s => s.OperationId == id).Status;

    [Fact]
    public void A_setting_asked_for_and_found_already_set_is_kept_as_a_choice_and_reaches_the_other_pc()
    {
        var (first, second) = (AlreadySet(), Untouched());
        var run = Apply(first, AdvertisingId, Search, Extensions);
        Assert.Equal(WindowsOpStatus.AlreadyApplied, Status(run, AdvertisingId));
        Assert.Equal(WindowsOpStatus.AlreadyApplied, Status(run, Search));

        Assert.Equal([Extensions, AdvertisingId, Search], Saved(first));
        Restore(first, second);

        Assert.Equal("0", second.Values[AdvertisingValue].Value);
        Assert.Equal("0", second.Values[ExtensionsValue].Value);
        Assert.Equal(4, second.Services["WSearch"]);
    }

    [Fact]
    public void The_same_values_nobody_asked_for_are_not_saved_and_do_not_reach_the_other_pc()
    {
        var (first, second) = (AlreadySet(), Untouched());
        Apply(first, Extensions);

        Assert.Equal([Extensions], Saved(first));
        Restore(first, second);

        Assert.False(second.Values.ContainsKey(AdvertisingValue));
        Assert.Equal(2, second.Services["WSearch"]);
    }

    [Fact]
    public void Undo_leaves_a_value_mesura_only_found_on_the_first_pc_and_puts_back_the_one_it_wrote_on_the_second()
    {
        var (first, second) = (AlreadySet(), Untouched());
        var here = Apply(first, AdvertisingId, Search, Extensions);
        var there = Restore(first, second);

        Undo(second, there);
        Assert.False(second.Values.ContainsKey(AdvertisingValue)); // absent before the restore, absent again
        Assert.False(second.Values.ContainsKey(ExtensionsValue));
        Assert.Equal(2, second.Services["WSearch"]);
        Assert.Empty(Saved(second));

        Undo(first, here);
        Assert.Equal("0", first.Values[AdvertisingValue].Value); // as Mesura found it
        Assert.Equal(4, first.Services["WSearch"]);
        Assert.False(first.Values.ContainsKey(ExtensionsValue));
    }

    [Fact]
    public void Undo_of_a_restore_leaves_a_value_the_second_pc_already_had()
    {
        var (first, second) = (AlreadySet(), AlreadySet());
        Apply(first, AdvertisingId, Extensions);
        var there = Restore(first, second);
        Assert.Equal(WindowsOpStatus.AlreadyApplied, Status(there, AdvertisingId));

        Undo(second, there);

        Assert.Equal("0", second.Values[AdvertisingValue].Value);
        Assert.False(second.Values.ContainsKey(ExtensionsValue));
    }

    [Fact]
    public void Undoing_a_later_run_that_only_found_a_setting_keeps_the_earlier_choice()
    {
        var pc = Untouched();
        Apply(pc, AdvertisingId);
        var later = Apply(pc, AdvertisingId, Extensions);

        Undo(pc, later);

        Assert.Equal("0", pc.Values[AdvertisingValue].Value);
        Assert.Equal([AdvertisingId], Saved(pc));
    }

    [Fact]
    public void Undoing_the_run_that_set_it_takes_the_choice_back_even_after_a_later_run_found_it_set()
    {
        var pc = Untouched();
        var set = Apply(pc, AdvertisingId);
        Apply(pc, AdvertisingId, Extensions);

        Undo(pc, set);

        Assert.False(pc.Values.ContainsKey(AdvertisingValue));
        Assert.Equal([Extensions], Saved(pc));
    }

    [Fact]
    public void Known_limit_a_run_that_found_everything_already_set_is_not_recorded_so_its_choice_is_not_saved()
    {
        var pc = AlreadySet();

        Apply(pc, AdvertisingId, Search);

        Assert.Empty(pc.Store.ReadRuns());
        var capture = Capture(pc);
        Assert.Empty(capture.Profile.Windows);
        Assert.Equal([AdvertisingId], capture.NotChosen.Select(o => o.Id)); // the registry setting is named before saving; the service is not
    }

    [Fact]
    public void Known_limit_a_restore_that_found_everything_already_set_leaves_nothing_to_save_on_that_pc()
    {
        var (first, second) = (AlreadySet(), AlreadySet());
        second.Values[ExtensionsValue] = (RegistryKind.DWord, "0");
        Apply(first, AdvertisingId, Extensions);

        Assert.True(Restore(first, second).ChangedNothing);

        Assert.Empty(second.Store.ReadRuns());
        Assert.Empty(Saved(second));
    }

    [Fact]
    public void Known_limit_undoing_the_run_keeps_the_choice_of_what_it_only_found()
    {
        // The one that carries more than it should: the undo has no step for a setting the run didn't change, so the history doesn't show that its choice went back too.
        var pc = AlreadySet();
        var run = Apply(pc, AdvertisingId, Extensions);

        Undo(pc, run);

        Assert.Equal([AdvertisingId], Saved(pc));
    }

    [Fact]
    public void Known_limit_undoing_an_undo_sets_the_value_again_and_does_not_bring_the_choice_back()
    {
        var pc = Untouched();
        var undo = Undo(pc, Apply(pc, AdvertisingId));

        Undo(pc, undo);

        Assert.Equal("0", pc.Values[AdvertisingValue].Value);
        var capture = Capture(pc);
        Assert.Empty(capture.Profile.Windows);
        Assert.Equal([AdvertisingId], capture.NotChosen.Select(o => o.Id));
    }

    [Fact]
    public void Known_limit_of_a_level_that_is_not_wholly_in_place_only_what_mesura_set_is_saved()
    {
        // A level in place travels by name. With one of its entries left out it doesn't, and its entries that were already set are in no record: the window offers only what is left to set.
        var pc = AlreadySet();
        Assert.Contains(AdvertisingId, WindowsCatalog.Default.PresetById("recommended-gaming")!.OperationIds);
        Apply(pc, Extensions);

        var capture = Capture(pc, level: "recommended-gaming");

        Assert.Empty(capture.Profile.WindowsPresets);
        Assert.Equal([Extensions], capture.Profile.Windows);
        Assert.Contains(AdvertisingId, capture.NotChosen.Select(o => o.Id));
    }
}
