using System.Text.Json.Nodes;
using Mesura.Core.Apps;
using Mesura.Core.Profiles;
using Mesura.Core.Setup;
using Mesura.Core.Windows;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Profiles;

namespace Mesura.Setup.Tests;

/// <summary>
/// A whole level carried from one PC to another through the real code on both sides: chosen on the first PC and recorded in its history, saved by <see cref="ProfileRunner.Capture"/>, planned and run on
/// the second, run again, undone. What the file must look like for 1.0.0 is in the Core tests (LevelInSetupFileTests); this is what the user gets from this version.
/// </summary>
public sealed class LevelTransferTests : IDisposable
{
    private const string Maximum = "maximum-performance";
    private const string Reference = "recommended-gaming";
    private const string Solitaire = "Microsoft.MicrosoftSolitaireCollection";
    private const string Weather = "Microsoft.BingWeather";
    private const string OwnApp = "Contoso.MyOwnApp";

    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-level-tests-").FullName;
    private DateTimeOffset _now = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private DateTimeOffset Next() => _now = _now.AddMinutes(1);

    private static AppInstallService NoApps() => new(new NoWingetApps());

    private static PlanningContext Context(StandInPc pc) => TestPlanning.For(pc, TestPlanning.Desktop());

    /// <summary>A PC on which the level was chosen on Optimization, applied and recorded; the apps in <paramref name="apps"/> were there before.</summary>
    private StandInPc WithLevel(string level, params string[] apps)
    {
        var pc = new StandInPc(_dir, apps).WithWholeWindows();
        var started = Next();
        var id = SetupRun.NewId(started, "windows-apply");
        var operations = LevelPlanning.Plan(WindowsCatalog.Default.PresetById(level)!, Context(pc)).OperationIds.Select(o => WindowsCatalog.Default.ById(o)!);
        var steps = new WindowsConfigurator(pc, pc).Apply(operations, CancellationToken.None, new RunJournalFile(pc.Store, id, "windows-apply", started));
        Assert.DoesNotContain(steps, s => !s.Ok);
        pc.Store.WriteRunRecord(id, SetupRun.Create(id, "windows-apply", null, SetupRun.Stamp(started), SetupRun.Stamp(_now), [], [], steps).ToJson());
        pc.Effect = "disabled";
        return pc;
    }

    private static string Save(StandInPc pc, string level) =>
        ProfileRunner.Capture("my-pc", "my-pc.settings.json", AppCatalog.Default, NoApps(), WindowsCatalog.Default, pc, TestPlanning.Desktop(), "2026-12-24T09:00:00Z",
            level, includeSettings: false, history: pc.Store, savedWith: "1.1.0").Profile.ToJson();

    private Mesura.Setup.Windows.Profiles.ProfilePlan Open(StandInPc pc, string file) =>
        ProfileRunner.Plan(SetupProfile.Parse(file, AppCatalog.Default), _dir, AppCatalog.Default, NoApps(), Context(pc), pc.Store);

    private SetupRun Run(StandInPc pc, Mesura.Setup.Windows.Profiles.ProfilePlan plan, params string[] confirmed)
    {
        var run = ProfileRunner.Run(plan, NoApps(), pc.Store, Next, null, CancellationToken.None, new WindowsConfigurator(pc, pc), removeApps: confirmed.ToHashSet(StringComparer.OrdinalIgnoreCase));
        pc.Effect = "disabled";
        return run;
    }

    private static string[] Listed(string file, string field) => [.. (JsonNode.Parse(file)![field]?.AsArray() ?? []).Select(n => n!.GetValue<string>())];

    [Theory]
    [InlineData(Reference)]
    [InlineData(Maximum)]
    public void A_level_in_place_is_saved_by_name_with_its_settings_and_not_one_that_removes_an_app(string level)
    {
        var file = Save(WithLevel(level, Solitaire, OwnApp), level);

        Assert.Equal([level], Listed(file, "levels"));
        Assert.Empty(Listed(file, "windowsPresets"));
        Assert.Equal(level == Maximum ? [Solitaire] : [], Listed(file, "removedApps"));
        var listed = Listed(file, "windows");
        Assert.DoesNotContain(listed, id => WindowsCatalog.Default.ById(id)!.AppxSettings.Count > 0);
        Assert.Contains("tasks.ceip-off", listed);
        Assert.Equal(level == Maximum, listed.Contains("features.xps-off"));
        Assert.Equal(listed.Distinct(StringComparer.OrdinalIgnoreCase), listed);
    }

    [Theory]
    [InlineData(Reference)]
    [InlineData(Maximum)]
    public void A_level_is_restored_whole_removes_no_app_does_nothing_the_second_time_and_is_undone(string level)
    {
        var file = Save(WithLevel(level, Solitaire, Weather, OwnApp), level);
        var second = new StandInPc(_dir, Solitaire, Weather, OwnApp).WithWholeWindows();
        var before = second.Settings();

        var run = Run(second, Open(second, file));

        Assert.True(InPlaceButForTheApps(second, level));
        Assert.Equal(new[] { OwnApp, Weather, Solitaire }.Order(StringComparer.Ordinal), second.Apps.Order(StringComparer.Ordinal));
        var after = second.Settings();

        var again = Run(second, Open(second, file));
        Assert.DoesNotContain(again.WindowsSteps, s => s.Changes.Count > 0);
        Assert.Equal(after, second.Settings());

        var undone = new WindowsConfigurator(second, second).Revert(run.WindowsSteps, new RunJournalFile(second.Store, "undo", "undo", Next()));
        Assert.DoesNotContain(undone, s => !s.Ok);
        Assert.Equal(before, second.Settings());
        Assert.Equal(3, second.Apps.Count);
    }

    /// <summary>Every default of the level that isn't the removal of an app is set.</summary>
    private static bool InPlaceButForTheApps(StandInPc pc, string level) =>
        LevelPlanning.Plan(WindowsCatalog.Default.PresetById(level)!, Context(pc)).OperationIds.All(id => WindowsCatalog.Default.ById(id)!.AppxSettings.Count > 0);

    [Fact]
    public void An_app_that_is_already_gone_is_still_named_beside_a_level_so_a_run_can_be_repeated()
    {
        // The level lists the removal of Solitaire too. Where it is gone the level has nothing to do about it, and the file's own word about the app must not be lost with that.
        var file = Save(WithLevel(Maximum, Solitaire), Maximum);
        var second = new StandInPc(_dir, Solitaire, Weather).WithWholeWindows();
        Run(second, Open(second, file), Solitaire);
        Assert.Equal([Weather], second.Apps);

        var again = Open(second, file);

        Assert.Contains((Solitaire, RemovalState.NotHere), again.Removals.Select(r => (r.Package, r.State)));
        Run(second, again, Solitaire);
        Assert.Equal([Weather], second.Apps);
    }

    [Theory]
    [InlineData("levels")]
    [InlineData("windowsPresets")]
    public void With_the_apps_unread_the_app_a_level_also_removes_is_named_as_unread(string field)
    {
        var file = JsonNode.Parse(Save(WithLevel(Maximum, Solitaire), Maximum))!;
        file.AsObject().Remove("levels");
        file[field] = new JsonArray(Maximum);
        var second = new StandInPc(_dir, Solitaire) { AppsReadable = false }.WithWholeWindows();

        var plan = Open(second, file.ToJsonString());

        Assert.Equal([(Solitaire, RemovalState.CantTell)], plan.Removals.Select(r => (r.Package, r.State)));
    }
}
