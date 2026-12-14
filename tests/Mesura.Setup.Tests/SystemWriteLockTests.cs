using System.Diagnostics;
using System.Reflection;
using Mesura.Core.Setup;
using Mesura.Core.Windows;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Windows;

namespace Mesura.Setup.Tests;

/// <summary>
/// 1.0 F0 (F0-03): the cross-process write lock, with real separate processes (<see cref="WriteLockProbe"/>: this test executable started again). Every test uses a mutex of its own unique name, so
/// nothing here touches the lock a real Mesura uses, and nothing is written to the PC: the engine's writer is a stand-in that fails on any write, and recovery works in a temporary folder.
/// </summary>
public sealed class SystemWriteLockTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly string _name = $@"Global\Mesura.Test.{Guid.NewGuid():N}";
    private readonly List<Process> _probes = [];
    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-lock-").FullName;

    public void Dispose()
    {
        foreach (var probe in _probes)
        {
            try
            {
                if (!probe.HasExited)
                {
                    probe.Kill();
                    probe.WaitForExit(Patience);
                }
            }
            catch (InvalidOperationException)
            {
                // already gone
            }

            probe.Dispose();
        }

        Directory.Delete(_dir, recursive: true);
    }

    private Process Probe(string mode, string? inheritToken = null, params string[] rest)
    {
        var host = Environment.ProcessPath!;
        var info = new ProcessStartInfo(host) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            info.ArgumentList.Add(typeof(WriteLockProbe).Assembly.Location);
        }

        info.Environment[WriteLockProbe.Variable] = string.Join('|', new[] { mode, _name }.Concat(rest));
        info.Environment.Remove(SystemWriteLock.InheritVariable);
        if (inheritToken is not null)
        {
            info.Environment[SystemWriteLock.InheritVariable] = inheritToken;
        }

        var process = Process.Start(info)!;
        _probes.Add(process);
        return process;
    }

    private static string Line(Process probe)
    {
        var read = probe.StandardOutput.ReadLineAsync();
        Assert.True(read.Wait(Patience), "the probe said nothing in time");
        return read.Result ?? "<ended>";
    }

    private static void Release(Process probe)
    {
        probe.StandardInput.WriteLine("release");
        probe.StandardInput.Flush();
    }

    private static int Exit(Process probe)
    {
        Assert.True(probe.WaitForExit(Patience), "the probe didn't end in time");
        return probe.ExitCode;
    }

    private Process Holding(string purpose = "apply")
    {
        var holder = Probe("hold", null, purpose);
        Assert.StartsWith("acquired", Line(holder), StringComparison.Ordinal);
        return holder;
    }

    [Fact]
    public void Two_processes_asking_at_once_get_it_one_at_a_time()
    {
        var go = Path.Combine(_dir, "go");
        var a = Probe("race", null, go, "3000");
        var b = Probe("race", null, go, "3000");
        Thread.Sleep(500); // both are waiting for the signal
        File.WriteAllText(go, "");

        var answers = new[] { Line(a), Line(b) };
        Assert.Single(answers, s => s.StartsWith("acquired", StringComparison.Ordinal));
        Assert.Single(answers, s => s.StartsWith("busy", StringComparison.Ordinal));
        Assert.Equal(0, Exit(a));
        Assert.Equal(0, Exit(b));
    }

    [Fact]
    public void A_held_lock_turns_a_second_process_away_after_its_timeout_and_never_steals_it()
    {
        var holder = Holding();
        var writeLock = new SystemWriteLock(_name);

        var clock = Stopwatch.StartNew();
        using (var busy = writeLock.TryAcquire("apply", TimeSpan.FromMilliseconds(400)))
        {
            clock.Stop();
            Assert.False(busy.Acquired);
            Assert.True(WriteLease.IsBusy(WriteLease.BusyDetail(busy)));
            Assert.InRange(clock.Elapsed, TimeSpan.FromMilliseconds(350), TimeSpan.FromSeconds(10)); // it waited its timeout, then gave up
        }

        var other = Probe("try", null, "0");
        Assert.StartsWith("busy", Line(other), StringComparison.Ordinal);
        Assert.Equal(1, Exit(other));
        Assert.False(holder.HasExited); // the holder still has it

        // A waiter gets it as soon as the holder lets go.
        var waiter = Probe("try", null, "20000");
        Thread.Sleep(300);
        Release(holder);
        Assert.Equal("released", Line(holder));
        Assert.StartsWith("acquired", Line(waiter), StringComparison.Ordinal);
        Assert.Equal(0, Exit(waiter));
    }

    [Fact]
    public void A_process_killed_while_holding_it_does_not_leave_it_locked()
    {
        // Killed with a waiter: Windows hands the waiter the abandoned lock, and it says so (the unfinished run is the next recovery's), never hidden.
        var holder = Holding();

        // 1.0 F1 fix of a timing assumption: the waiter used to be given 300 ms to reach its wait before the kill. Under load it sometimes hadn't, so the mutex died with the holder and the waiter
        // took a fresh one (no note). The test now keeps a handle of its own open, so the kill always abandons the mutex, whenever the waiter reaches its wait.
        using var keepOpen = Mutex.OpenExisting(_name);
        var waiter = Probe("try", null, "20000");
        holder.Kill();
        Assert.True(holder.WaitForExit(Patience));
        Assert.Equal("acquired the previous holder ended without releasing it; an unfinished run is found by the next recovery", Line(waiter));
        Assert.Equal(0, Exit(waiter));

        // Killed with nobody else holding the lock open: the lock is simply gone with the process, and the next one takes it at once.
        var lonely = Holding();
        lonely.Kill();
        Assert.True(lonely.WaitForExit(Patience));
        using var lease = new SystemWriteLock(_name).TryAcquire("apply", TimeSpan.Zero);
        Assert.True(lease.Acquired);
    }

    [Fact]
    public void An_exception_inside_the_transaction_releases_it_while_the_process_lives_on()
    {
        var thrower = Probe("throw");
        Assert.StartsWith("acquired", Line(thrower), StringComparison.Ordinal);
        Assert.Equal("thrown", Line(thrower));

        var other = Probe("try", null, "2000");
        Assert.StartsWith("acquired", Line(other), StringComparison.Ordinal);
        Assert.Equal(0, Exit(other));
        Assert.False(thrower.HasExited);
        Release(thrower);
        Assert.Equal(0, Exit(thrower));
    }

    [Fact]
    public void The_window_and_the_command_line_share_one_lock_through_the_writer()
    {
        var holder = Holding("the command line, apply");
        var writer = new WindowsWriter(new UserContext("S-1-5-21-1-1-1-1001", "x", "", ProcessIsUser: true), null, null, new SystemWriteLock(_name));

        using (var lease = writer.BeginWrites("apply"))
        {
            Assert.False(lease.Acquired);
        }

        Release(holder);
        Assert.Equal("released", Line(holder));
        using var free = writer.BeginWrites("apply");
        Assert.True(free.Acquired);

        // While this process holds it (through the writer), a command line started separately is turned away.
        var cli = Probe("try", null, "0");
        Assert.StartsWith("busy", Line(cli), StringComparison.Ordinal);
    }

    [Fact]
    public void A_command_line_started_by_the_holder_works_under_its_lock_and_a_made_up_token_does_not()
    {
        var writeLock = new SystemWriteLock(_name);
        using var lease = writeLock.TryAcquire("windows apply", TimeSpan.Zero);
        Assert.True(lease.Acquired);
        var token = writeLock.HolderToken!;
        Assert.Matches("^[0-9a-f]{32}$", token);

        var child = Probe("try", token, "0");
        Assert.Equal("acquired held by the Mesura window that started this command", Line(child));
        Assert.Equal(0, Exit(child));

        var forged = Probe("try", new string('a', 32), "0");
        Assert.StartsWith("busy", Line(forged), StringComparison.Ordinal);
        var none = Probe("try", null, "0");
        Assert.StartsWith("busy", Line(none), StringComparison.Ordinal);
    }

    [Fact]
    public void Within_one_process_it_is_reentrant_and_released_with_the_last_lease()
    {
        var writeLock = new SystemWriteLock(_name);
        var outer = writeLock.TryAcquire("apply", TimeSpan.Zero);
        var inner = writeLock.TryAcquire("restore point", TimeSpan.Zero);
        Assert.True(outer.Acquired && inner.Acquired);

        inner.Dispose();
        inner.Dispose(); // twice is harmless
        var still = Probe("try", null, "0");
        Assert.StartsWith("busy", Line(still), StringComparison.Ordinal);

        outer.Dispose();
        Assert.Null(writeLock.HolderToken);
        var after = Probe("try", null, "0");
        Assert.StartsWith("acquired", Line(after), StringComparison.Ordinal);
    }

    // The engine and recovery while another process holds it: nothing is written, nothing recovered, and each says so.

    /// <summary>Records every call; the writer's lease comes from the named lock and any write fails the test.</summary>
    public class Recorder : DispatchProxy
    {
        public List<string> Calls { get; } = [];

        public Func<MethodInfo, object?[]?, object?> Answer { get; set; } = (m, _) => throw new InvalidOperationException("unexpected call: " + m.Name);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Calls.Add(targetMethod!.Name);
            return Answer(targetMethod, args);
        }
    }

    private (IWindowsWriter Writer, Recorder Writes, ISystemReader Reader, Recorder Reads) Engine()
    {
        var writeLock = new SystemWriteLock(_name);
        var writer = DispatchProxy.Create<IWindowsWriter, Recorder>();
        var writes = (Recorder)(object)writer;
        writes.Answer = (m, a) => m.Name == nameof(IWindowsWriter.BeginWrites)
            ? writeLock.TryAcquire((string)a![0]!, TimeSpan.FromMilliseconds(200))
            : throw new InvalidOperationException("a write was attempted: " + m.Name);
        var reader = DispatchProxy.Create<ISystemReader, Recorder>();
        return (writer, writes, reader, (Recorder)(object)reader);
    }

    private static WindowsOperation Operation() => WindowsCatalog.Parse("""
        { "kind": "Mesura.WindowsCatalog", "schemaVersion": 5, "operations": [ {
          "id": "test.value", "name": "Test value", "description": "x", "risk": "userPreference",
          "registry": [ { "hive": "HKCU", "path": "Software\\MesuraLockTest", "name": "V", "type": "dword", "value": "1" } ] } ] }
        """).Operations.Single();

    [Fact]
    public void An_apply_while_another_process_holds_the_lock_reads_and_writes_nothing()
    {
        var holder = Holding();
        var (writer, writes, reader, reads) = Engine();
        var journal = new RunJournalFile(new SetupStore(_dir), "20261202T120000Z-windows-apply", "windows-apply", DateTimeOffset.UtcNow);

        var outcome = new WindowsConfigurator(reader, writer).Apply([Operation()], TestContext.Current.CancellationToken, journal).Single();

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.True(WriteLease.IsBusy(outcome.Detail), outcome.Detail);
        Assert.Equal([nameof(IWindowsWriter.BeginWrites)], writes.Calls);
        Assert.Empty(reads.Calls);
        Assert.False(new SetupStore(_dir).HasJournal("20261202T120000Z-windows-apply")); // nothing journaled either
        Assert.False(holder.HasExited);
    }

    [Fact]
    public void An_undo_while_an_apply_holds_the_lock_writes_nothing()
    {
        Holding("apply");
        var (writer, writes, reader, reads) = Engine();
        var recorded = new WindowsOpOutcome("test.value", "Test value", WindowsOpStatus.Applied, "", Activation.Immediate,
            [new RecordedChange(ChangeKind.Registry, @"HKCU\Software\MesuraLockTest\V", "HKCU", @"Software\MesuraLockTest", "V", RegistryKind.DWord, null, "1", RegistryKind.DWord)]);
        var journal = new RunJournalFile(new SetupStore(_dir), "20261202T120001Z-windows-revert", "windows-revert", DateTimeOffset.UtcNow);

        var undo = new WindowsConfigurator(reader, writer).Revert([recorded], journal).Single();

        Assert.Equal(WindowsOpStatus.Failed, undo.Status);
        Assert.True(WriteLease.IsBusy(undo.Detail), undo.Detail);
        Assert.Empty(undo.Changes);
        Assert.Equal([nameof(IWindowsWriter.BeginWrites)], writes.Calls);
        Assert.Empty(reads.Calls);
    }

    [Fact]
    public void Recovery_while_an_apply_holds_the_lock_is_deferred_and_leaves_the_journal_alone()
    {
        var store = new SetupStore(_dir);
        const string id = "20261202T120000Z-windows-apply";
        new RunJournalFile(store, id, "windows-apply", DateTimeOffset.UtcNow).Record("op.a", "A", Activation.Immediate,
            new RecordedChange(ChangeKind.Registry, @"HKLM\SOFTWARE\Test\A", "HKLM", @"SOFTWARE\Test", "A", RegistryKind.DWord, "0", "1", RegistryKind.DWord));
        var holder = Holding("apply");
        var checks = 0;

        var report = RunRecovery.Recover(store, _ => { checks++; return ChangeState.InPlace; }, (_, _) => false, () => DateTimeOffset.UtcNow, new SystemWriteLock(_name));

        Assert.NotNull(report.Deferred);
        Assert.Empty(report.Recovered);
        Assert.Equal(0, checks);
        Assert.True(store.HasJournal(id));

        Release(holder);
        Assert.Equal("released", Line(holder));
        var later = RunRecovery.Recover(store, _ => { checks++; return ChangeState.InPlace; }, (_, _) => false, () => DateTimeOffset.UtcNow, new SystemWriteLock(_name));
        Assert.Null(later.Deferred);
        Assert.Single(later.Recovered);
        Assert.False(store.HasJournal(id));
    }

    // 1.0 F0 (F0-05): settling a vendor record is part of recovery, so it happens only under the lock, never beside another process's change.

    private static string NvidiaWritten(SetupStore store, string runId, string recordId)
    {
        new RunJournalFile(store, runId, "windows-apply", DateTimeOffset.UtcNow).Record("gpu.nvidia-power-max", "NVIDIA power", Activation.Immediate,
            new RecordedChange(ChangeKind.GpuFeature, "NVIDIA: power", null, recordId, "nvidia power-mode", null, "absent", "user:1"));
        store.WriteNvidiaChange(recordId, new Mesura.Core.GpuControl.NvidiaChangeRecord(recordId, DateTimeOffset.UtcNow, "power-mode", 0x1057EB71, Mesura.Core.GpuControl.NvidiaChangeRecord.BaseProfile,
            "NVIDIA GeForce RTX 3080", 1, Mesura.Core.GpuControl.DrsSettingState.Absent, Mesura.Core.GpuControl.GpuChangeStatus.Written, "Recorded before the write.", null).ToJson());
        return recordId;
    }

    private static Mesura.Core.GpuControl.GpuChangeStatus StatusOf(SetupStore store, string recordId) => Mesura.Core.GpuControl.NvidiaChangeRecord.FromJson(store.ReadNvidiaChange(recordId)!)!.Status;

    [Fact]
    public void A_vendor_record_is_not_settled_while_another_process_holds_the_lock_and_is_settled_after()
    {
        var store = new SetupStore(_dir);
        const string run = "20261202T121000Z-windows-apply";
        var record = NvidiaWritten(store, run, "20261202T1210000000001Z-gpu-nvidia");
        var holder = Holding("apply");

        var busy = RunRecovery.Recover(store, _ => ChangeState.NotMade, (_, _) => false, () => DateTimeOffset.UtcNow, new SystemWriteLock(_name));

        Assert.NotNull(busy.Deferred);
        Assert.Equal(Mesura.Core.GpuControl.GpuChangeStatus.Written, StatusOf(store, record)); // nothing marked while another change runs
        Assert.True(store.HasJournal(run));

        Release(holder);
        Assert.Equal("released", Line(holder));
        var after = RunRecovery.Recover(store, _ => ChangeState.NotMade, (_, _) => false, () => DateTimeOffset.UtcNow, new SystemWriteLock(_name));
        Assert.Equal(1, Assert.Single(after.Recovered).VendorSettled);
        Assert.Equal(Mesura.Core.GpuControl.GpuChangeStatus.NotWritten, StatusOf(store, record));
    }

    [Fact]
    public void Recovery_holds_the_lock_against_another_process_while_it_reads_and_settles_and_lets_go_after()
    {
        var store = new SetupStore(_dir);
        var record = NvidiaWritten(store, "20261202T122000Z-windows-apply", "20261202T1220000000001Z-gpu-nvidia");
        string? during = null;

        var report = RunRecovery.Recover(store, _ =>
        {
            during ??= Line(Probe("try", null, "0")); // another Mesura process tries to start a change mid-recovery
            return ChangeState.NotMade;
        }, (_, _) => false, () => DateTimeOffset.UtcNow, new SystemWriteLock(_name));

        Assert.StartsWith("busy", during, StringComparison.Ordinal);
        Assert.Equal(1, Assert.Single(report.Recovered).VendorSettled);
        Assert.Equal(Mesura.Core.GpuControl.GpuChangeStatus.NotWritten, StatusOf(store, record));
        Assert.StartsWith("acquired", Line(Probe("try", null, "0")), StringComparison.Ordinal);
    }
}
