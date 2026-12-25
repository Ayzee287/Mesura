using Mesura.Core.Setup;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Setup;

/// <summary>
/// Product quality, Phase 2 (MQ-16): Activity no longer says "can be undone" of a run a later undo already put back. The undo names the run it undid
/// (<see cref="SetupRun.UndoOf"/>); an undo recorded before that is matched by holding the exact reverse of every change. An undo that was itself undone, or
/// that left settings behind, puts nothing back.
/// </summary>
public sealed class UndoHistoryTests
{
    private static RecordedChange Reg(string name, string before, string after) =>
        new(ChangeKind.Registry, $@"HKLM\Software\Test\{name}", "HKLM", @"Software\Test", name, RegistryKind.DWord, before, after);

    private static RecordedChange Reverse(RecordedChange c) => c with { Before = c.After, After = c.Before };

    private static WindowsOpOutcome Step(WindowsOpStatus status, params RecordedChange[] changes) =>
        new("test.op", "Test", status, "", Activation.Immediate, changes);

    private static SetupRun Run(string id, string started, string operation, string? undoOf, params WindowsOpOutcome[] steps) =>
        SetupRun.Create(id, operation, null, started, started.Replace(":00Z", ":01Z", StringComparison.Ordinal), [], [], steps, undoOf: undoOf);

    private static readonly RecordedChange A = Reg("A", "1", "0");
    private static readonly RecordedChange B = Reg("B", "1", "0");

    private static SetupRun Applied => Run("20261201T100000Z-windows-apply", "2026-12-01T10:00:00Z", "windows-apply", null, Step(WindowsOpStatus.Applied, A, B));

    [Fact]
    public void A_run_an_undo_named_and_completed_is_put_back_and_the_undo_itself_is_not()
    {
        var undo = Run("20261202T100000Z-windows-revert", "2026-12-02T10:00:00Z", "windows-revert", Applied.Id, Step(WindowsOpStatus.Reverted, Reverse(B), Reverse(A)));

        var putBack = UndoHistory.PutBack([Applied, undo]);

        Assert.Same(undo, putBack[Applied.Id]);
        Assert.False(putBack.ContainsKey(undo.Id));   // the undo's own changes are in place: it can be undone in turn
    }

    [Fact]
    public void An_undo_recorded_before_undo_of_existed_is_matched_by_the_exact_reverse_of_every_change()
    {
        var old = Run("20261202T100000Z-windows-revert", "2026-12-02T10:00:00Z", "windows-revert", null, Step(WindowsOpStatus.Reverted, Reverse(B), Reverse(A)));
        Assert.True(UndoHistory.PutBack([Applied, old]).ContainsKey(Applied.Id));

        // One change missing, or a value that isn't the reverse: not this run's undo.
        var partial = Run("20261202T100000Z-windows-revert", "2026-12-02T10:00:00Z", "windows-revert", null, Step(WindowsOpStatus.Reverted, Reverse(A)));
        Assert.Empty(UndoHistory.PutBack([Applied, partial]));
        var other = Run("20261202T100000Z-windows-revert", "2026-12-02T10:00:00Z", "windows-revert", null, Step(WindowsOpStatus.Reverted, Reverse(A), B with { Before = "5", After = "1" }));
        Assert.Empty(UndoHistory.PutBack([Applied, other]));

        // An apply that happens to write the reverse is not an undo.
        var apply = Run("20261202T100000Z-windows-apply", "2026-12-02T10:00:00Z", "windows-apply", null, Step(WindowsOpStatus.Applied, Reverse(B), Reverse(A)));
        Assert.Empty(UndoHistory.PutBack([Applied, apply]));
    }

    [Fact]
    public void An_undo_that_was_undone_in_turn_puts_nothing_back_so_the_run_offers_its_undo_again()
    {
        var undo = Run("20261202T100000Z-windows-revert", "2026-12-02T10:00:00Z", "windows-revert", Applied.Id, Step(WindowsOpStatus.Reverted, Reverse(B), Reverse(A)));
        var redo = Run("20261203T100000Z-windows-revert", "2026-12-03T10:00:00Z", "windows-revert", undo.Id, Step(WindowsOpStatus.Reverted, A, B));

        var putBack = UndoHistory.PutBack([Applied, undo, redo]);

        Assert.Same(redo, putBack[undo.Id]);
        Assert.False(putBack.ContainsKey(Applied.Id));
    }

    [Fact]
    public void An_undo_that_left_settings_changed_since_or_unreadable_or_failed_does_not_count_as_putting_the_run_back()
    {
        foreach (var why in new[] { LeftReason.Changed, LeftReason.Gone, LeftReason.Unreadable })
        {
            var left = Step(WindowsOpStatus.Reverted, Reverse(A)) with { Left = [new LeftChange(B.Target, why)] };
            var undo = Run("20261202T100000Z-windows-revert", "2026-12-02T10:00:00Z", "windows-revert", Applied.Id, left);
            Assert.Empty(UndoHistory.PutBack([Applied, undo]));
        }

        var failed = Run("20261202T100000Z-windows-revert", "2026-12-02T10:00:00Z", "windows-revert", Applied.Id, Step(WindowsOpStatus.Failed));
        Assert.Empty(UndoHistory.PutBack([Applied, failed]));

        // Settings that already read as before are nothing left over.
        var back = Step(WindowsOpStatus.Reverted, Reverse(A)) with { Left = [new LeftChange(B.Target, LeftReason.AlreadyBack)] };
        Assert.True(UndoHistory.PutBack([Applied, Run("20261202T100000Z-windows-revert", "2026-12-02T10:00:00Z", "windows-revert", Applied.Id, back)]).ContainsKey(Applied.Id));
    }

    [Fact]
    public void A_run_with_nothing_to_undo_and_an_undo_older_than_the_run_are_left_alone()
    {
        var nothing = Run("20261201T090000Z-windows-apply", "2026-12-01T09:00:00Z", "windows-apply", null, Step(WindowsOpStatus.AlreadyApplied));
        var earlier = Run("20261130T100000Z-windows-revert", "2026-11-30T10:00:00Z", "windows-revert", null, Step(WindowsOpStatus.Reverted, Reverse(B), Reverse(A)));

        Assert.Empty(UndoHistory.PutBack([nothing, earlier, Applied]));
    }

    private static ConfigImportOutcome Files(string port, ConfigImportStatus status, params string[] files) =>
        new(port, port, status, [], [], [], [.. files.Select(f => new WrittenConfigFile(f, $"{port}-{f}", "AB"))]);

    private static SetupRun Settings(string id, string started, string? undoOf, params ConfigImportOutcome[] apps) =>
        SetupRun.Create(id, undoOf is null ? "config-import" : "config-restore", null, started, started.Replace(":00Z", ":01Z", StringComparison.Ordinal), [], apps, undoOf: undoOf);

    /// <summary>Backups puts one app's settings back: that is the whole undo of a run that set up one app, and only a part of one that set up two.</summary>
    [Fact]
    public void One_apps_settings_put_back_undo_the_run_only_when_it_set_up_no_other()
    {
        var one = Settings("20261201T100000Z-config-import", "2026-12-01T10:00:00Z", null, Files("discord", ConfigImportStatus.Applied, "main"), Files("steam", ConfigImportStatus.Unchanged));
        var two = one with { Config = [Files("discord", ConfigImportStatus.Applied, "main"), Files("vencord", ConfigImportStatus.Applied, "main")] };
        var undo = Settings("20261202T100000Z-config-restore", "2026-12-02T10:00:00Z", one.Id, Files("discord", ConfigImportStatus.Applied, "main"));

        Assert.True(UndoHistory.PutBack([one, undo]).ContainsKey(one.Id));
        Assert.Empty(UndoHistory.PutBack([two, undo]));

        // The other app a day later: now both are back, by two undos.
        var rest = Settings("20261203T100000Z-config-restore", "2026-12-03T10:00:00Z", one.Id, Files("vencord", ConfigImportStatus.Applied, "main"));
        Assert.True(UndoHistory.PutBack([two, undo, rest]).ContainsKey(two.Id));

        // The first of them undone in turn: Discord's imported settings are in place again.
        var again = Settings("20261204T100000Z-config-restore", "2026-12-04T10:00:00Z", undo.Id, Files("discord", ConfigImportStatus.Applied, "main"));
        Assert.DoesNotContain(two.Id, UndoHistory.PutBack([two, undo, rest, again]).Keys);
    }

    [Fact]
    public void Settings_put_back_leave_the_Windows_changes_of_the_same_run_to_undo()
    {
        var run = Applied with { Config = [Files("discord", ConfigImportStatus.Applied, "main")] };
        var undo = Settings("20261202T100000Z-config-restore", "2026-12-02T10:00:00Z", run.Id, Files("discord", ConfigImportStatus.Applied, "main"));

        Assert.Empty(UndoHistory.PutBack([run, undo]));
    }

    /// <summary>An undo of both apps, then "Undo last change" on one of them: that app's imported settings are in place again, so the run isn't put back any more.</summary>
    [Fact]
    public void An_undo_that_was_undone_for_one_app_no_longer_puts_the_run_back()
    {
        var run = Settings("20261201T100000Z-config-import", "2026-12-01T10:00:00Z", null, Files("discord", ConfigImportStatus.Applied, "main"), Files("vencord", ConfigImportStatus.Applied, "main"));
        var undo = Settings("20261202T100000Z-config-restore", "2026-12-02T10:00:00Z", run.Id, Files("discord", ConfigImportStatus.Applied, "main"), Files("vencord", ConfigImportStatus.Applied, "main"));
        var again = Settings("20261203T100000Z-config-restore", "2026-12-03T10:00:00Z", undo.Id, Files("discord", ConfigImportStatus.Applied, "main"));

        Assert.True(UndoHistory.PutBack([run, undo]).ContainsKey(run.Id));
        Assert.Empty(UndoHistory.PutBack([run, undo, again]));
    }

    [Theory]
    [InlineData(ConfigImportStatus.SkippedAppRunning)]
    [InlineData(ConfigImportStatus.Failed)]
    [InlineData(ConfigImportStatus.ChangedSince)]
    public void Settings_that_werent_confirmed_back_are_still_to_undo(ConfigImportStatus status)
    {
        var run = Settings("20261201T100000Z-config-import", "2026-12-01T10:00:00Z", null, Files("discord", ConfigImportStatus.Applied, "main"));

        Assert.Empty(UndoHistory.PutBack([run, Settings("20261202T100000Z-config-restore", "2026-12-02T10:00:00Z", run.Id, Files("discord", status, "main"))]));
    }

    [Fact]
    public void Undo_of_survives_the_record_and_older_records_read_without_it()
    {
        var undo = Run("20261202T100000Z-windows-revert", "2026-12-02T10:00:00Z", "windows-revert", Applied.Id, Step(WindowsOpStatus.Reverted, Reverse(A)));
        Assert.Equal(Applied.Id, SetupRun.FromJson(undo.ToJson()).UndoOf);

        Assert.DoesNotContain("undoOf", Applied.ToJson(), StringComparison.OrdinalIgnoreCase);
        Assert.Null(SetupRun.FromJson(Applied.ToJson()).UndoOf);
    }

    /// <summary>A setup undone and then continued wrote its values again: the undo from before says nothing about them (2026-12-25).</summary>
    [Fact]
    public void An_undo_from_before_the_run_last_changed_something_no_longer_puts_it_back()
    {
        var undo = Run("20261202T100000Z-windows-revert", "2026-12-02T10:00:00Z", "windows-revert", Applied.Id, Step(WindowsOpStatus.Reverted, Reverse(B), Reverse(A)));
        var continued = Applied.Then(Run(Applied.Id, "2026-12-03T10:00:00Z", "windows-apply", null, Step(WindowsOpStatus.Applied, A, B)));
        Assert.Equal(continued.FinishedUtc, continued.ChangedUtc);
        Assert.Empty(UndoHistory.PutBack([continued, undo]));

        var later = Run("20261204T100000Z-windows-revert", "2026-12-04T10:00:00Z", "windows-revert", Applied.Id, Step(WindowsOpStatus.Reverted, Reverse(B), Reverse(A)));
        Assert.Same(later, UndoHistory.PutBack([continued, undo, later])[Applied.Id]);

        // A continuation that only found everything done leaves the undo standing, and a record without the date reads as before.
        var looked = Applied.Then(Run(Applied.Id, "2026-12-03T10:00:00Z", "windows-apply", null, Step(WindowsOpStatus.AlreadyApplied)));
        Assert.Null(looked.ChangedUtc);
        Assert.Same(undo, UndoHistory.PutBack([looked, undo])[Applied.Id]);
        Assert.DoesNotContain("changedUtc", looked.ToJson(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(continued.ChangedUtc, SetupRun.FromJson(continued.ToJson()).ChangedUtc);
    }

    /// <summary>An optional feature is only read back after a restart, so its undo isn't called done yet.</summary>
    [Fact]
    public void An_undo_Windows_finishes_at_a_restart_is_not_called_done()
    {
        var feature = new RecordedChange(ChangeKind.Feature, "Test-Feature", null, "Test-Feature", null, null, "enabled", "disabled");
        var run = Run("20261201T100000Z-windows-apply", "2026-12-01T10:00:00Z", "windows-apply", null, Step(WindowsOpStatus.Applied, A, feature));
        var undo = Run("20261202T100000Z-windows-revert", "2026-12-02T10:00:00Z", "windows-revert", run.Id, Step(WindowsOpStatus.Reverted, Reverse(feature), Reverse(A)));

        Assert.Equal(UndoVerdict.AfterRestart, UndoSummary.Of(run, undo, [run, undo]).Verdict);
        Assert.Equal(UndoVerdict.Partial, UndoSummary.Of(run, null, [run]).Verdict);
    }
}
