using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Windows;

/// <summary>
/// Windows can fail to answer when it is asked for its power plans; the system reader then reports no active plan and an empty list. An empty list is not evidence that a plan is gone:
/// a plan Mesura made is never called deleted, and an undo is never called done, until a reading that worked shows it.
/// </summary>
public sealed class UnreadablePowerPlansTests
{
    private const string Balanced = "381b4222-f694-41f0-9685-ff5bb260df2e";
    private const string BalancedMesura = "b71ddbcf-9d21-46ea-9def-6f2a2378e65a";
    private const string HighPerformance = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    /// <summary>More readings than any apply or undo here makes, so every one of them fails once.</summary>
    private const int MoreThanEveryReading = 14;

    private static WindowsOperation Plan => WindowsCatalog.Default.ById("power.mesura-balanced-plan")!;

    public static TheoryData<int, bool> EveryReading()
    {
        var data = new TheoryData<int, bool>();
        for (var reading = 1; reading <= MoreThanEveryReading; reading++)
        {
            data.Add(reading, false);
            data.Add(reading, true);
        }

        return data;
    }

    private static (FakeWindows Pc, WindowsConfigurator Engine) Pc()
    {
        var pc = new FakeWindows();
        foreach (var value in Plan.PowerPlan!.PlanValues)
        {
            pc.PowerSettings[$"{Balanced}|{value.Setting}"] = value.Ac == 0 ? 7u : 0u;
        }

        return (pc, new WindowsConfigurator(pc, pc, WindowsCatalog.Default));
    }

    /// <summary>The given reading of the power plans from now on fails, or that one and every later one.</summary>
    private static void FailReading(FakeWindows pc, int number, bool andLater)
    {
        var reading = 0;
        pc.PowerUnreadable = () => ++reading == number || (andLater && reading > number);
    }

    private static RecordedChange CreatedPlan(IEnumerable<WindowsOpOutcome> run) =>
        Assert.Single(run.SelectMany(o => o.Changes), c => c.Kind == ChangeKind.PowerSchemeCreated);

    [Fact]
    public void An_undo_that_cannot_read_the_power_plans_leaves_them_says_so_and_works_when_run_again()
    {
        var (pc, engine) = Pc();
        var applied = engine.Apply([Plan], TestContext.Current.CancellationToken);
        Assert.Equal(WindowsOpStatus.Applied, applied.Single().Status);
        pc.Writes.Clear();
        pc.PowerUnreadable = () => true;

        var undo = engine.Revert(applied).Single();

        Assert.Equal(WindowsOpStatus.RevertSkipped, undo.Status);
        Assert.Empty(pc.Writes);
        Assert.Equal(2, undo.Left!.Count);
        Assert.All(undo.Left, left => Assert.Equal(LeftReason.Unreadable, left.Why)); // neither "already as before" nor "changed since"

        pc.PowerUnreadable = null;
        Assert.Equal(WindowsOpStatus.Reverted, engine.Revert(applied).Single().Status);
        Assert.DoesNotContain(BalancedMesura, pc.Schemes);
        Assert.Equal(Balanced, pc.Active);
    }

    [Theory]
    [MemberData(nameof(EveryReading))]
    public void Whichever_reading_fails_an_undo_is_called_done_only_when_the_plan_is_gone_and_can_be_finished_later(int number, bool andLater)
    {
        var (pc, engine) = Pc();
        var applied = engine.Apply([Plan], TestContext.Current.CancellationToken);
        FailReading(pc, number, andLater);

        var undo = engine.Revert(applied).Single();

        var putBack = !pc.Schemes.Contains(BalancedMesura) && pc.Active == Balanced;
        var saysDone = undo.Ok && (undo.Left ?? []).All(left => left.Why == LeftReason.AlreadyBack);
        Assert.True(putBack || !saysDone, $"{undo.Status}: {undo.Detail}");
        Assert.DoesNotContain(undo.Left ?? [], left => left.Why == LeftReason.Changed); // nobody else changed anything

        pc.PowerUnreadable = null;
        engine.Revert(applied);
        Assert.DoesNotContain(BalancedMesura, pc.Schemes);
        Assert.Equal(Balanced, pc.Active);
    }

    [Fact]
    public void A_plan_deleted_but_not_read_again_is_not_called_restored()
    {
        var (pc, engine) = Pc();
        var applied = engine.Apply([Plan], TestContext.Current.CancellationToken);
        pc.PowerUnreadable = () => pc.Writes.Contains("delete scheme " + BalancedMesura);

        var undo = engine.Revert(applied).Single();

        Assert.Equal(WindowsOpStatus.Unknown, undo.Status);
        Assert.Contains("couldn't be read again to confirm", undo.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(EveryReading))]
    public void Whichever_reading_fails_an_apply_never_loses_the_record_of_a_plan_it_made(int number, bool andLater)
    {
        var (pc, engine) = Pc();
        FailReading(pc, number, andLater);

        var run = engine.Apply([Plan], TestContext.Current.CancellationToken);

        pc.PowerUnreadable = null;
        if (pc.Schemes.Contains(BalancedMesura))
        {
            Assert.Equal(BalancedMesura, CreatedPlan(run).After);
        }

        engine.Revert(run);
        Assert.DoesNotContain(BalancedMesura, pc.Schemes);
        Assert.Equal(Balanced, pc.Active);
    }

    [Theory]
    [MemberData(nameof(EveryReading))]
    public void Whichever_reading_fails_a_switch_to_windows_own_plan_never_records_that_plan_as_made_by_mesura(int number, bool andLater)
    {
        var (pc, engine) = Pc();
        pc.Schemes.Add(HighPerformance);
        pc.Active = HighPerformance;
        FailReading(pc, number, andLater);

        var run = engine.Apply([WindowsCatalog.Default.Operations.Single(o => o.PowerPlan is { SchemeGuid: Balanced })], TestContext.Current.CancellationToken);

        Assert.DoesNotContain(run.Single().Changes, c => c.Kind == ChangeKind.PowerSchemeCreated); // its undo would delete Windows' own plan
        Assert.DoesNotContain(pc.Writes, w => w.StartsWith("create", StringComparison.Ordinal) || w.StartsWith("delete", StringComparison.Ordinal));
        pc.PowerUnreadable = null;
        engine.Revert(run);
        Assert.Contains(Balanced, pc.Schemes);
        Assert.Equal(HighPerformance, pc.Active);
    }

    [Fact]
    public void After_an_interrupted_run_a_plan_that_cannot_be_read_is_neither_never_made_nor_deleted()
    {
        var (pc, engine) = Pc();
        var made = CreatedPlan(engine.Apply([Plan], TestContext.Current.CancellationToken));
        var deleted = made with { Before = made.After, After = null }; // as an undo records it
        pc.PowerUnreadable = () => true;

        Assert.Equal(ChangeState.Other, engine.Check(made));
        Assert.Equal(ChangeState.Other, engine.Check(deleted));

        pc.PowerUnreadable = null;
        pc.Active = Balanced;
        pc.Schemes.Remove(BalancedMesura);
        Assert.Equal(ChangeState.NotMade, engine.Check(made));
        Assert.Equal(ChangeState.InPlace, engine.Check(deleted));
    }
}
