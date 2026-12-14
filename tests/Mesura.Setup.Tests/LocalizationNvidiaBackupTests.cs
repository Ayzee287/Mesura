using Mesura.Core.Setup;
using Mesura.Setup.Windows.Workflow;

namespace Mesura.Setup.Tests;

/// <summary>
/// 2026-12-12: why a backup wasn't kept or put back where only administrators can change it is said in both languages in Activity, and a step recorded before this (no code in its value)
/// reads exactly as it did.
/// </summary>
public sealed partial class LocalizationTests
{
    private static readonly string[] BackupCodes =
        [SetupWorkflowRunner.BackupNotProtected, SetupWorkflowRunner.RestoreNotVerified, SetupWorkflowRunner.RestoreLegacy, SetupWorkflowRunner.RestoreNotElevated];

    [Fact]
    public void Every_reason_a_backup_was_not_kept_or_put_back_exists_in_english_and_russian()
    {
        var en = Strings("en");
        var ru = Strings("ru");
        Assert.All(BackupCodes, code =>
        {
            var key = "Activity.NvidiaBackup." + code;
            Assert.False(string.IsNullOrWhiteSpace(en.GetValueOrDefault(key)), key);
            Assert.False(string.IsNullOrWhiteSpace(ru.GetValueOrDefault(key)), key);
            Assert.NotEqual(en[key], ru[key]);
        });
    }

    [Fact]
    public void Activity_names_the_reason_from_the_steps_code_and_leaves_every_older_step_line_as_it_was()
    {
        // The window isn't referenced by the tests: its source is read. The coded case is the only addition, matched on the four codes and a failed backup or restore.
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Mesura.App", "RunActions.cs"));
        Assert.Contains("Loc.Get($\"Activity.NvidiaBackup.{code}\")", source, StringComparison.Ordinal);
        Assert.Contains("{ Kind: StepKind.NvidiaBackup or StepKind.NvidiaRestore, State: StepState.Failed, Value: { } code } when NvidiaBackupCodes.Contains(code)", source, StringComparison.Ordinal);
        Assert.All(BackupCodes, c => Assert.Contains(c switch
        {
            SetupWorkflowRunner.BackupNotProtected => "SetupWorkflowRunner.BackupNotProtected",
            SetupWorkflowRunner.RestoreNotVerified => "SetupWorkflowRunner.RestoreNotVerified",
            SetupWorkflowRunner.RestoreLegacy => "SetupWorkflowRunner.RestoreLegacy",
            _ => "SetupWorkflowRunner.RestoreNotElevated",
        }, source, StringComparison.Ordinal));

        // A record an earlier Mesura wrote (a done backup naming its file, a failed restore with no value) reads back unchanged and with the same status as before.
        var older = SetupRun.Create("20261101T120000Z-setup", "setup", null, "2026-11-01T12:00:00Z", "2026-11-01T12:30:00Z", [], [], null,
            [new SetupStepOutcome(StepKind.NvidiaBackup, StepState.Done, "Backed up 3 setting(s) in 1 profile(s).", SetupWorkflowRunner.BackupFile),
             new SetupStepOutcome(StepKind.NvidiaRestore, StepState.Failed, "1 setting(s) aren't in place after the import: Some Game: 0x00AC8497.", null)]);
        var read = SetupRun.FromJson(older.ToJson());
        Assert.Equal(older.SetupSteps, read.SetupSteps);
        var coded = SetupRun.Create("20261212T120000Z-setup", "setup", null, "2026-12-12T12:00:00Z", "2026-12-12T12:30:00Z", [], [], null,
            [new SetupStepOutcome(StepKind.NvidiaBackup, StepState.Done, "Backed up.", SetupWorkflowRunner.BackupFile),
             new SetupStepOutcome(StepKind.NvidiaRestore, StepState.Failed, "refused", SetupWorkflowRunner.RestoreNotVerified)]);
        Assert.Equal(RunFollowUp.Status(read), RunFollowUp.Status(SetupRun.FromJson(coded.ToJson())));
    }
}
