using System.Text.Json;
using Mesura.Core.Setup;

namespace Mesura.Core.Tests.Setup;

/// <summary>An import or undo of app settings that couldn't be confirmed is never told as a success, and its record keeps the shape every earlier Mesura reads.</summary>
public sealed class ConfigNotConfirmedTests
{
    private static ConfigImportOutcome Outcome(ConfigImportStatus status, bool written, string port = "discord", string name = "Discord") =>
        new(port, name, status, [], [], [], written ? [new WrittenConfigFile("main", "discord-main.json", "AB")] : [], "detail");

    private static SetupRun Run(string operation, params ConfigImportOutcome[] config) => SetupRun.Create("id", operation, null, "a", "b", [], config);

    [Theory]
    [InlineData(ConfigImportStatus.SkippedAppRunning, true, RunStatus.Incomplete, "not confirmed")]
    [InlineData(ConfigImportStatus.SkippedAppRunning, false, RunStatus.Incomplete, "waiting")]
    [InlineData(ConfigImportStatus.Failed, true, RunStatus.NeedsAttention, "failed")]
    [InlineData(ConfigImportStatus.Applied, true, RunStatus.Succeeded, "applied")]
    public void Only_a_confirmed_import_counts_as_a_success(ConfigImportStatus status, bool written, RunStatus run, string word)
    {
        foreach (var operation in new[] { "config-import", "config-restore", "undo", "profile" })
        {
            var record = Run(operation, Outcome(status, written));

            Assert.Equal(run, RunFollowUp.Status(record));
            Assert.Equal(run == RunStatus.Succeeded, record.Ok);
            Assert.Equal(word, StepWords.Config(record.Config[0]));
            Assert.False(record.ChangedNothing);
        }
    }

    [Fact]
    public void What_is_left_to_do_says_that_files_were_written_when_they_were()
    {
        string Text(string operation, ConfigImportStatus status, bool written, string port = "discord", string name = "Discord") =>
            Assert.Single(RunFollowUp.For(Run(operation, Outcome(status, written, port, name)), id => id)).Text;

        Assert.Contains("weren't written", Text("config-import", ConfigImportStatus.SkippedAppRunning, written: false), StringComparison.Ordinal);
        var import = Text("config-import", ConfigImportStatus.SkippedAppRunning, written: true);
        Assert.Contains("not confirmed", import, StringComparison.Ordinal);
        Assert.DoesNotContain("weren't", import, StringComparison.Ordinal);
        Assert.Contains("put back", Text("config-restore", ConfigImportStatus.SkippedAppRunning, written: true), StringComparison.Ordinal);
        Assert.Contains("undo it again", Text("config-restore", ConfigImportStatus.SkippedAppRunning, written: false), StringComparison.Ordinal);
        Assert.Contains("Canary", Text("config-import", ConfigImportStatus.SkippedAppRunning, written: true, "vencord", "Vencord"), StringComparison.Ordinal);
        Assert.Contains("Canary", Text("config-import", ConfigImportStatus.SkippedAppRunning, written: false, "vencord", "Vencord"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("config-import", ConfigImportStatus.SkippedAppRunning, false, "discord", "FollowUp.AppRunning", "Activity.ConfigRunning")]
    [InlineData("config-import", ConfigImportStatus.SkippedAppRunning, true, "discord", "FollowUp.ConfigNotConfirmed", "Activity.ConfigNotConfirmed")]
    [InlineData("config-import", ConfigImportStatus.SkippedAppRunning, true, "vencord", "FollowUp.ConfigNotConfirmed.Vencord", "Activity.ConfigNotConfirmed")]
    [InlineData("config-import", ConfigImportStatus.SkippedAppRunning, false, "vencord", "FollowUp.AppRunning.Vencord", "Activity.ConfigRunning")]
    [InlineData("config-restore", ConfigImportStatus.SkippedAppRunning, false, "discord", "FollowUp.UndoAppRunning", "Activity.ConfigRunning")]
    [InlineData("undo", ConfigImportStatus.SkippedAppRunning, false, "vencord", "FollowUp.UndoAppRunning.Vencord", "Activity.ConfigRunning")]
    [InlineData("undo", ConfigImportStatus.SkippedAppRunning, true, "discord", "FollowUp.ConfigUndoNotConfirmed", "Activity.ConfigNotConfirmed")]
    [InlineData("config-restore", ConfigImportStatus.SkippedAppRunning, true, "vencord", "FollowUp.ConfigUndoNotConfirmed.Vencord", "Activity.ConfigNotConfirmed")]
    [InlineData("config-import", ConfigImportStatus.Failed, false, "discord", "FollowUp.ConfigFailed", "Activity.ConfigFailed")]
    [InlineData("config-import", ConfigImportStatus.Failed, true, "discord", "FollowUp.ConfigNotHeld", "Activity.ConfigNotHeld")]
    [InlineData("config-restore", ConfigImportStatus.Failed, true, "discord", "FollowUp.ConfigUndoNotHeld", "Activity.ConfigNotHeld")]
    public void The_window_words_come_from_what_was_really_written(string operation, ConfigImportStatus status, bool written, string port, string followUp, string line)
    {
        var outcome = Outcome(status, written, port);

        Assert.Equal(followUp, ConfigWords.FollowUp(Run(operation), outcome));
        Assert.Equal(line, ConfigWords.Line(Run(operation), outcome));
        Assert.Contains(followUp, ConfigWords.Keys);
        Assert.Contains(line, ConfigWords.Keys);
    }

    [Theory]
    [InlineData("config-import", "discord", "FollowUp.ConfigInterrupted")]
    [InlineData("config-import", "vencord", "FollowUp.ConfigInterrupted.Vencord")]
    [InlineData("config-restore", "discord", "FollowUp.ConfigUndoInterrupted")]
    [InlineData("undo", "vencord", "FollowUp.ConfigUndoInterrupted.Vencord")]
    public void Settings_a_stopped_run_had_begun_to_write_are_said_to_be_unchecked_not_failed(string operation, string port, string followUp)
    {
        var written = Outcome(ConfigImportStatus.Failed, written: true, port);
        var run = Run(operation, written) with { Interrupted = true };

        Assert.Equal((followUp, "Activity.ConfigInterrupted"), (ConfigWords.FollowUp(run, written), ConfigWords.Line(run, written)));
        Assert.Contains(followUp, ConfigWords.Keys);
        Assert.Contains("Activity.ConfigInterrupted", ConfigWords.LineKeys);
    }

    [Fact]
    public void What_the_window_says_about_a_stopped_run_names_the_settings_files()
    {
        var config = Run("config-import", Outcome(ConfigImportStatus.Failed, written: true)) with { Interrupted = true };

        Assert.Equal([("Recovery.Config", (int?)null)], RecoveryWords.For([config], 0));
    }

    [Fact]
    public void An_activity_title_claims_a_set_up_or_a_restore_only_when_every_app_was_confirmed()
    {
        var applied = Outcome(ConfigImportStatus.Applied, written: true);
        var notConfirmed = Outcome(ConfigImportStatus.SkippedAppRunning, written: true, "vencord", "Vencord");

        Assert.Equal("Activity.ConfigImported", ConfigWords.Title(Run("config-import", applied)));
        Assert.Equal("Activity.ConfigRestored", ConfigWords.Title(Run("config-restore", applied)));
        Assert.Equal("Activity.ConfigTried", ConfigWords.Title(Run("config-import", applied, notConfirmed)));
        Assert.Equal("Activity.ConfigTried", ConfigWords.Title(Run("config-import", Outcome(ConfigImportStatus.SkippedAppRunning, written: false))));
        Assert.Equal("Activity.ConfigUndoTried", ConfigWords.Title(Run("config-restore", Outcome(ConfigImportStatus.Failed, written: true))));
        Assert.True(ConfigWords.AnyConfirmed(Run("apps-install", applied, notConfirmed)));
        Assert.False(ConfigWords.AnyConfirmed(Run("apps-install", notConfirmed)));
    }

    [Fact]
    public void The_record_keeps_the_fields_and_the_status_names_earlier_versions_read()
    {
        var json = Run("config-import", Outcome(ConfigImportStatus.SkippedAppRunning, written: true)).ToJson();

        var config = JsonDocument.Parse(json).RootElement.GetProperty("config")[0];
        Assert.Equal(["portId", "appName", "status", "applied", "waitingOnScope", "destinationMissing", "written", "detail"], config.EnumerateObject().Select(p => p.Name));
        Assert.Equal(["Applied", "Unchanged", "SkippedAppRunning", "Failed", "ChangedSince"], Enum.GetNames<ConfigImportStatus>());
        var read = SetupRun.FromJson(json);
        Assert.True(read.Config[0].NotConfirmed);
        Assert.Single(read.Config[0].Written);
    }

    [Fact]
    public void An_undo_that_was_not_confirmed_does_not_take_the_undo_of_its_run_away()
    {
        var import = SetupRun.Create("1", "config-import", null, "2026-12-23T00:00:00Z", "2026-12-23T00:00:01Z", [], [Outcome(ConfigImportStatus.Applied, written: true)]);
        SetupRun Undo(ConfigImportStatus status) => SetupRun.Create("2", "config-restore", null, "2026-12-23T00:01:00Z", "2026-12-23T00:01:01Z", [], [Outcome(status, written: true)], undoOf: "1");

        Assert.Contains("1", UndoHistory.PutBack([import, Undo(ConfigImportStatus.Applied)]));
        Assert.DoesNotContain("1", UndoHistory.PutBack([import, Undo(ConfigImportStatus.SkippedAppRunning)]));
        Assert.DoesNotContain("1", UndoHistory.PutBack([import, Undo(ConfigImportStatus.Failed)]));
    }
}
