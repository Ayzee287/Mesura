using Mesura.Core.Setup;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Windows;

/// <summary>
/// Product quality Phase 1 (MQ-06, MQ-07): an undo or a rollback counts as done only when a new reading shows the value from before; what wasn't put back is
/// named and stays offered to Undo; a failure keeps its cause (a code the app can word, and Windows' own text for the technical details).
/// </summary>
public sealed class OperationResultTests
{
    private const string Theme = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string Apps = $@"{Theme}\AppsUseLightTheme";
    private const string SystemKey = $@"{Theme}\SystemUsesLightTheme";

    private static WindowsOperation Op(string id) => EngineFixtures.Op(id);

    /// <summary>A PC in light mode where dark mode was applied: AppsUseLightTheme 1 -> 0, SystemUsesLightTheme absent -> 0.</summary>
    private static (FakeWindows Pc, WindowsConfigurator Configurator, IReadOnlyList<WindowsOpOutcome> Applied) DarkModeApplied()
    {
        var pc = new FakeWindows();
        pc.Registry[Apps] = (RegistryKind.DWord, "1");
        var configurator = new WindowsConfigurator(pc, pc);
        var applied = configurator.Apply([Op("appearance.dark-mode")], TestContext.Current.CancellationToken);
        Assert.Equal(WindowsOpStatus.Applied, applied.Single().Status);
        return (pc, configurator, applied);
    }

    // ---- Undo (Activity) -----------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void An_undo_whose_values_read_as_before_is_reverted_and_says_a_new_reading_confirms_it()
    {
        var (pc, configurator, applied) = DarkModeApplied();

        var undo = configurator.Revert(applied).Single();

        Assert.Equal(WindowsOpStatus.Reverted, undo.Status);
        Assert.Null(undo.Failure);
        Assert.Contains("a new reading shows them as before", undo.Detail, StringComparison.Ordinal);
        Assert.Equal("1", pc.Registry[Apps].Value);
        Assert.False(pc.Registry.ContainsKey(SystemKey));
    }

    [Fact]
    public void An_undo_where_one_value_does_not_take_fails_names_it_and_leaves_it_to_a_later_undo()
    {
        var (pc, configurator, applied) = DarkModeApplied();
        pc.Protected.Add(Apps); // a policy now owns the value: the write "succeeds" and Windows keeps 0

        var undo = configurator.Revert(applied).Single();

        Assert.Equal(WindowsOpStatus.Failed, undo.Status);
        Assert.False(undo.Ok);
        Assert.Equal(WindowsFailure.NotKept, undo.Failure);
        Assert.Contains("AppsUseLightTheme: put back, but it reads '0', not '1'", undo.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(undo.Changes, c => c.Target.EndsWith("AppsUseLightTheme", StringComparison.Ordinal)); // not in the undo's record as restored
        Assert.Contains(undo.Changes, c => c.Target.EndsWith("SystemUsesLightTheme", StringComparison.Ordinal));     // the other value was, and is recorded

        // The run's own record is untouched, so Undo can try again: once the value can be written, the next undo restores it and leaves the other one alone.
        pc.Protected.Remove(Apps);
        var retry = configurator.Revert(applied).Single();
        Assert.Equal(WindowsOpStatus.Reverted, retry.Status);
        Assert.Equal("1", pc.Registry[Apps].Value);
        Assert.Single(retry.Changes);
    }

    [Fact]
    public void An_undo_whose_value_cannot_be_read_back_is_unconfirmed_never_called_restored()
    {
        var (pc, configurator, applied) = DarkModeApplied();
        pc.AfterRegistryWrite = key =>
        {
            if (string.Equals(key, Apps, StringComparison.OrdinalIgnoreCase))
            {
                pc.Unreadable.Add(Apps); // access to the value is lost right after the write
            }
        };

        var undo = configurator.Revert(applied).Single();

        Assert.Equal(WindowsOpStatus.Unknown, undo.Status);
        Assert.False(undo.Ok);
        Assert.Null(undo.Failure);
        Assert.Contains("couldn't be read again to confirm", undo.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("reads '", undo.Detail, StringComparison.Ordinal); // no value is claimed for what couldn't be read
        Assert.Contains("1 setting(s) restored, and a new reading shows them as before", undo.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void An_undo_refused_by_windows_is_a_failure_with_its_cause()
    {
        var (pc, configurator, applied) = DarkModeApplied();
        pc.RefuseWrite.Add(Apps);

        var undo = configurator.Revert(applied).Single();

        Assert.Equal(WindowsOpStatus.Failed, undo.Status);
        Assert.Equal(WindowsFailure.AccessDenied, undo.Failure);
        Assert.Equal("0", pc.Registry[Apps].Value);
    }

    // ---- Rollback inside a failed apply --------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_rollback_that_reads_back_as_before_says_so_and_keeps_nothing()
    {
        var pc = new FakeWindows();
        pc.Registry[Apps] = (RegistryKind.DWord, "1");
        pc.Protected.Add(SystemKey); // the second value doesn't take: the operation fails

        var outcome = new WindowsConfigurator(pc, pc).Apply([Op("appearance.dark-mode")], TestContext.Current.CancellationToken).Single();

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Equal(WindowsFailure.NotKept, outcome.Failure);
        Assert.Contains("was put back, and a new reading shows it as before", outcome.Detail, StringComparison.Ordinal);
        Assert.Empty(outcome.Changes);
        Assert.Equal("1", pc.Registry[Apps].Value);
    }

    [Fact]
    public void A_rollback_whose_put_back_does_not_take_keeps_that_change_in_the_record_and_says_undo_can_retry_it()
    {
        var pc = new FakeWindows();
        pc.Registry[Apps] = (RegistryKind.DWord, "1");
        pc.Protected.Add(SystemKey);
        pc.AfterRegistryWrite = key =>
        {
            if (string.Equals(key, Apps, StringComparison.OrdinalIgnoreCase))
            {
                pc.Protected.Add(Apps); // after the first write, a policy holds the value: the put-back is silently refused
            }
        };

        var outcome = new WindowsConfigurator(pc, pc).Apply([Op("appearance.dark-mode")], TestContext.Current.CancellationToken).Single();

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Equal("0", pc.Registry[Apps].Value);
        var stuck = Assert.Single(outcome.Changes);
        Assert.EndsWith("AppsUseLightTheme", stuck.Target, StringComparison.Ordinal);
        Assert.Contains("couldn't be put back or don't read as before", outcome.Detail, StringComparison.Ordinal);
        Assert.Contains("Undo can retry", outcome.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("a new reading shows", outcome.Detail, StringComparison.Ordinal);

        // Undo from the record retries it once Windows lets it.
        pc.AfterRegistryWrite = null;
        pc.Protected.Remove(Apps);
        Assert.Equal(WindowsOpStatus.Reverted, new WindowsConfigurator(pc, pc).Revert([outcome]).Single().Status);
        Assert.Equal("1", pc.Registry[Apps].Value);
    }

    [Fact]
    public void A_partial_rollback_counts_what_was_put_back_and_keeps_only_what_was_not()
    {
        var pc = new FakeWindows();
        pc.Registry[Apps] = (RegistryKind.DWord, "1");
        pc.FailAfterWrite.Add(SystemKey); // the second write takes effect, then the call fails: both changes are made and both must be put back
        pc.AfterRegistryWrite = key =>
        {
            if (string.Equals(key, Apps, StringComparison.OrdinalIgnoreCase))
            {
                pc.Protected.Add(Apps);
            }
        };

        var outcome = new WindowsConfigurator(pc, pc).Apply([Op("appearance.dark-mode")], TestContext.Current.CancellationToken).Single();

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.False(pc.Registry.ContainsKey(SystemKey));                 // put back (it was absent) and confirmed
        var stuck = Assert.Single(outcome.Changes);                     // only the one that wasn't
        Assert.EndsWith("AppsUseLightTheme", stuck.Target, StringComparison.Ordinal);
        Assert.Contains("1 of the 2 settings", outcome.Detail, StringComparison.Ordinal);
    }

    // ---- Causes ----------------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_failure_code_survives_the_record_and_an_older_record_reads_without_one()
    {
        var step = new WindowsOpOutcome("appearance.dark-mode", "Dark mode", WindowsOpStatus.Failed, "x", Activation.SignOut, [], WindowsFailure.AccessDenied);
        var run = SetupRun.Create("20261215T000000Z-windows-apply", "windows-apply", null, "a", "b", [], [], [step]);

        Assert.Equal(WindowsFailure.AccessDenied, SetupRun.FromJson(run.ToJson()).WindowsSteps.Single().Failure);

        var older = SetupRun.Create("20261215T000001Z-windows-apply", "windows-apply", null, "a", "b", [], [], [step with { Failure = null }]);
        Assert.DoesNotContain("failure", older.ToJson(), StringComparison.OrdinalIgnoreCase); // not written when there is none: older readers see the same record
        Assert.Null(SetupRun.FromJson(older.ToJson()).WindowsSteps.Single().Failure);
    }

    [Fact]
    public void A_refused_registry_write_is_access_denied()
    {
        var pc = new FakeWindows();
        pc.RefuseWrite.Add(Apps);

        var outcome = new WindowsConfigurator(pc, pc).Apply([Op("appearance.dark-mode")], TestContext.Current.CancellationToken).Single();

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Equal(WindowsFailure.AccessDenied, outcome.Failure);
    }
}
