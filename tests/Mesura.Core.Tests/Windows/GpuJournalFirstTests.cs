using Mesura.Core.Setup;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Windows;

/// <summary>
/// 1.0 P2, journal-first for the GPU switch (research 06-G.3/G.4, 12 §4.2 A1 and A7): the engine makes the change's id, the change is in the journal before the driver is touched, the writer gets that
/// id, a failure leaves exactly what is true (nothing when the writer and a fresh reading agree nothing remains, otherwise the change with its undo), and a run that dies at any point is recovered
/// from the journal. Against the in-memory Windows and journal; the driver is a stand-in, so this is model validation, not a hardware test.
/// </summary>
public sealed class GpuJournalFirstTests
{
    private static WindowsOperation Op => WindowsCatalog.Full.ById("gpu.amd-anti-lag-on")!;

    private static FakeWindows Pc() => new() { Gpu = new GpuFeatureReading(GpuAvailability.Available, "AMD Radeon RX 9070 XT", 0, true, false, 0, null, GpuTarget.Gaming) };

    private static SetupRun? Recover(FakeWindows pc, MemoryJournal journal, out RunJournalFindings findings) =>
        RunJournal.Recover(RunJournal.Parse(journal.Text)!, HeldBackEngine.Unguarded(pc, pc).Check, null, "2026-11-27T02:00:00.0000000Z", out findings);

    [Fact]
    public void The_change_is_in_the_journal_with_its_id_before_the_writer_is_called_and_the_writer_gets_that_id()
    {
        var pc = Pc();
        var events = new List<string>();
        pc.Events = events;
        var engine = HeldBackEngine.Unguarded(pc, pc);
        var stateWhenJournaled = new List<ChangeState>();
        var journal = new MemoryJournal { OnRecord = c => { events.Add($"journal {c.Path}"); stateWhenJournaled.Add(engine.Check(c)); } };

        var outcome = engine.Apply([Op], TestContext.Current.CancellationToken, journal).Single();

        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        var id = Assert.Single(outcome.Changes).Path!;
        Assert.True(GpuChangeId.IsValid(id), id);
        Assert.Equal([$"journal {id}", $"write {id}"], events);       // the order, not just both
        Assert.Equal([ChangeState.NotMade], stateWhenJournaled);       // when it was journaled the driver still showed the state from before
        Assert.Equal(id, Assert.Single(RunJournal.Parse(journal.Text)!.Entries).Change.Path);
    }

    [Fact]
    public void A_journal_that_cannot_keep_the_change_stops_the_write()
    {
        var pc = Pc();
        var journal = new MemoryJournal { FailAt = 1 };

        var outcome = HeldBackEngine.Unguarded(pc, pc).Apply([Op], TestContext.Current.CancellationToken, journal).Single();

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Contains("undo information", outcome.Detail, StringComparison.Ordinal);
        Assert.Empty(pc.GpuChangeIds);   // the driver was never asked
        Assert.Empty(outcome.Changes);
        Assert.False(pc.Gpu!.Enabled);
    }

    [Fact]
    public void A_refusal_that_left_nothing_and_a_reading_that_agrees_drops_the_change_without_an_undo()
    {
        var pc = Pc();
        pc.GpuWriterRefuses = true;

        var outcome = HeldBackEngine.Unguarded(pc, pc).Apply([Op], TestContext.Current.CancellationToken, new MemoryJournal()).Single();

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Empty(outcome.Changes);                                       // no change that never happened, no false "couldn't be put back"
        Assert.DoesNotContain(pc.Writes, w => w.StartsWith("gpu undo", StringComparison.Ordinal));
        Assert.DoesNotContain("couldn't be put back", outcome.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_writer_that_left_the_change_or_claims_nothing_is_left_while_the_driver_shows_it_keeps_the_change_and_undoes_it(bool claimsNothingLeft)
    {
        // The writer's word alone isn't enough (A7): the engine's own fresh reading must show the state from before too.
        var pc = Pc();
        pc.GpuWriterLeavesItChanged = true;
        pc.GpuWriterClaimsNothingLeft = claimsNothingLeft;

        var outcome = HeldBackEngine.Unguarded(pc, pc).Apply([Op], TestContext.Current.CancellationToken, new MemoryJournal()).Single();

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Contains($"gpu undo {Assert.Single(pc.GpuChangeIds)}", pc.Writes);   // put back from the writer's record, under the engine's id
        Assert.False(pc.Gpu!.Enabled);
        Assert.Empty(outcome.Changes);                                                 // undone, so nothing is kept as stuck
        Assert.DoesNotContain("couldn't be put back", outcome.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_failure_after_the_write_is_never_reported_as_success_and_the_change_is_put_back()
    {
        var pc = Pc();
        pc.GpuIgnoresWrites = true;   // the driver answers success and keeps the old state

        var outcome = HeldBackEngine.Unguarded(pc, pc).Apply([Op], TestContext.Current.CancellationToken, new MemoryJournal()).Single();

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.False(outcome.Ok);
        Assert.Contains($"gpu undo {Assert.Single(pc.GpuChangeIds)}", pc.Writes);
    }

    [Fact]
    public void A_run_that_dies_before_the_driver_is_touched_recovers_as_not_made_and_one_that_dies_after_recovers_as_in_place_with_its_undo()
    {
        // Dies at the GPU write call itself (after the journal, before the driver): the next start finds the entry and the switch at its state from before.
        var before = Pc();
        before.CrashAtWrite = 1;
        var journalBefore = new MemoryJournal();
        Assert.Throws<SimulatedCrash>(() => HeldBackEngine.Unguarded(before, before).Apply([Op], TestContext.Current.CancellationToken, journalBefore));
        before.CrashAtWrite = null;
        Assert.Single(RunJournal.Parse(journalBefore.Text)!.Entries);
        var notMade = Recover(before, journalBefore, out var none);
        Assert.Equal(0, none.InPlace);
        Assert.True(notMade is null || notMade.WindowsSteps.All(o => o.Changes.Count == 0));

        // Dies after the driver took it (the engine's read-back never ran): the entry is in place, and its undo goes through the writer's record under the same id.
        var after = Pc();
        var journalAfter = new MemoryJournal();
        after.GpuReadHook = (n, gpu) => after.GpuChangeIds.Count > 0 ? throw new SimulatedCrash(99) : gpu;
        Assert.Throws<SimulatedCrash>(() => HeldBackEngine.Unguarded(after, after).Apply([Op], TestContext.Current.CancellationToken, journalAfter));
        after.GpuReadHook = null;
        Assert.True(after.Gpu!.Enabled);
        var made = Recover(after, journalAfter, out var found);
        Assert.Equal(1, found.InPlace);
        var recorded = made!.WindowsSteps.SelectMany(o => o.Changes).Single();
        Assert.Equal(Assert.Single(after.GpuChangeIds), recorded.Path);

        var undo = HeldBackEngine.Unguarded(after, after).Revert(made.WindowsSteps).Single();
        Assert.Equal(WindowsOpStatus.Reverted, undo.Status);
        Assert.False(after.Gpu!.Enabled);
    }

    [Fact]
    public void A_record_made_by_0_9_with_the_writers_own_id_still_undoes_and_recovers()
    {
        // 0.6 to 0.9 recorded the change after the write, under the writer's id (milliseconds). The engine reads and undoes it the same way.
        var pc = Pc();
        pc.Gpu = pc.Gpu! with { Enabled = true };
        var old = new RecordedChange(ChangeKind.GpuFeature, "AMD Radeon RX 9070 XT: Anti-Lag", null, "20261104T000000000Z-gpu-antilag", "amd antilag", null, "off", "on");
        var engine = HeldBackEngine.Unguarded(pc, pc);

        Assert.Equal(ChangeState.InPlace, engine.Check(old));
        var undo = engine.Revert([new WindowsOpOutcome(Op.Id, Op.Name, WindowsOpStatus.Applied, "Applied.", Activation.Immediate, [old])]).Single();

        Assert.Equal(WindowsOpStatus.Reverted, undo.Status);
        Assert.Equal("gpu undo 20261104T000000000Z-gpu-antilag", pc.Writes[^1]);
    }

    [Fact]
    public void Change_ids_are_the_writers_form_unique_to_the_tick_and_nothing_else_is_one()
    {
        var at = new DateTimeOffset(2026, 11, 27, 1, 30, 0, TimeSpan.Zero).AddTicks(1234567);

        Assert.Equal("20261127T0130001234567Z-gpu-antilag", GpuChangeId.New("antilag", at));
        Assert.NotEqual(GpuChangeId.New("antilag", at), GpuChangeId.New("antilag", at.AddTicks(1)));
        Assert.True(GpuChangeId.IsValid("20261104T000000000Z-gpu-antilag"));   // 0.6 to 0.9 ids stay valid
        foreach (var bad in new[] { null, "", "x", "20261127T013000Z-gpu-antilag --gpu 1", "../20261127T013000Z-gpu-antilag", "20261127T013000Z-gpu-Anti" })
        {
            Assert.False(GpuChangeId.IsValid(bad), bad);
        }

        Assert.Throws<ArgumentException>(() => GpuChangeId.New("anti lag", at));
    }
}
