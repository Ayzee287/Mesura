using System.Diagnostics;
using Mesura.Core.Setup;
using Mesura.Core.Windows;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Config;

namespace Mesura.Setup.Tests;

/// <summary>
/// A run's id is its start to the second, and its folder holds its record and the files from before. Two runs of a kind in one second (a script that calls the command line twice) must not
/// share it: the second would write over the first one's record and backups, and the first could never be undone.
/// </summary>
public sealed class RunIdTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 9, 0, 0, 200, TimeSpan.Zero);
    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-run-id-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Two_runs_in_one_second_keep_a_record_and_a_backup_each()
    {
        var store = new SetupStore(Path.Combine(_dir, "store"));
        var file = Path.Combine(_dir, "settings.json");
        File.WriteAllText(file, "original");

        string Run(DateTimeOffset at, string content)
        {
            var id = store.NewRunId(at, "config-import");
            store.ReplaceAppConfig(file, content, id, "app-main.json");
            store.WriteRunRecord(id, SetupRun.Create(id, "config-import", null, SetupRun.Stamp(at), SetupRun.Stamp(at), [], []).ToJson());
            return id;
        }

        var first = Run(Now, "first");
        var second = Run(Now.AddMilliseconds(600), "second");
        var third = Run(Now.AddMilliseconds(1100), "third"); // its own second is the one the run before moved to

        Assert.Equal(["20261224T090000Z-config-import", "20261224T090001Z-config-import", "20261224T090002Z-config-import"], new[] { first, second, third });
        Assert.Equal([third, second, first], store.ListRuns()); // newest first still holds
        Assert.Equal(["original", "first", "second"], new[] { first, second, third }.Select(id => store.ReadBackup(id, "app-main.json")));
    }

    [Fact]
    public void A_run_that_never_finished_keeps_its_folder_and_another_kind_of_run_isnt_moved()
    {
        var store = new SetupStore(_dir);
        new RunJournalFile(store, store.NewRunId(Now, "windows-apply"), "windows-apply", Now).Record("op.a", "A", Activation.Immediate,
            new RecordedChange(ChangeKind.Registry, @"HKCU\Software\X\A", "HKCU", @"Software\X", "A", RegistryKind.DWord, "0", "1"));

        Assert.Equal("20261224T090001Z-windows-apply", store.NewRunId(Now, "windows-apply"));
        Assert.Equal("20261224T090000Z-config-import", store.NewRunId(Now, "config-import"));
    }

    /// <summary>Two Windows runs started in one second: each is in the history with its own values from before, and undoing one leaves the other alone.</summary>
    [Fact]
    public void Two_windows_runs_in_one_second_are_undone_each_on_its_own()
    {
        var store = new SetupStore(Path.Combine(_dir, "store"));
        var pc = new MemoryRegistry();
        var engine = new WindowsConfigurator(pc, pc);
        WindowsOperation[] ops = [WindowsCatalog.Default.ById("explorer.show-extensions")!, WindowsCatalog.Default.ById("explorer.autoplay-off")!];
        foreach (var registry in ops.SelectMany(o => o.Registry))
        {
            pc.Values[MemoryRegistry.Key(registry)] = (registry.Kind, "7");
        }

        var original = pc.Copy();
        var runs = ops.Select(op =>
        {
            var id = store.NewRunId(Now, "windows-apply");
            var outcomes = engine.Apply([op], CancellationToken.None, new RunJournalFile(store, id, "windows-apply", Now));
            store.WriteRunRecord(id, SetupRun.Create(id, "windows-apply", null, SetupRun.Stamp(Now), SetupRun.Stamp(Now), [], [], outcomes).ToJson());
            return id;
        }).ToList();
        var both = pc.Copy();

        Assert.Equal(2, runs.Distinct().Count());
        Assert.Equal(2, store.ReadRuns().Count);

        void Undo(string id) => Assert.All(engine.Revert(SetupRun.FromJson(store.ReadRunRecord(id)!).WindowsSteps), o => Assert.Equal(WindowsOpStatus.Reverted, o.Status));

        Undo(runs[0]);
        Assert.Equal(ops[0].Registry.Select(MemoryRegistry.Key).Order(StringComparer.Ordinal), pc.NotAsIn(both)); // only its own
        Assert.Equal(ops[1].Registry.Select(MemoryRegistry.Key).Order(StringComparer.Ordinal), pc.NotAsIn(original));
        Undo(runs[1]);
        Assert.Empty(pc.NotAsIn(original));
    }

    /// <summary>
    /// Eight real Mesura processes that start a run of the same kind at the same moment (<see cref="RunIdProbe"/>): each run has a record and a backup of its own, and its Undo puts back its own
    /// file, byte for byte, and no other.
    /// </summary>
    [Fact]
    public async Task Eight_processes_that_start_a_run_in_the_same_second_lose_no_record_and_no_backup()
    {
        const int Processes = 8;
        for (var i = 0; i < Processes; i++)
        {
            File.WriteAllText(RunIdProbe.Settings(_dir, i), RunIdProbe.Before(i));
        }

        var probes = Enumerable.Range(0, Processes).Select(Start).ToList();
        try
        {
            foreach (var probe in probes)
            {
                Assert.Equal("ready", await Line(probe));
            }

            File.WriteAllText(Path.Combine(_dir, "go"), "");
            var said = await Task.WhenAll(probes.Select(Line));
            Assert.All(said, s => Assert.EndsWith(" Applied 1", s, StringComparison.Ordinal));
            Assert.Equal(Processes, said.Select(s => s.Split(' ')[0]).Distinct().Count());

            var store = new SetupStore(Path.Combine(_dir, "store"));
            var runs = store.ReadRuns();
            Assert.Equal(said.Select(s => s.Split(' ')[0]).Order(StringComparer.Ordinal), runs.Select(r => r.Id).Order(StringComparer.Ordinal));

            foreach (var (run, at) in runs.Select((r, i) => (r, i)))
            {
                var number = int.Parse(run.ProfileName!, System.Globalization.CultureInfo.InvariantCulture);
                var others = Enumerable.Range(0, Processes).Where(n => n != number).ToDictionary(n => n, n => File.ReadAllText(RunIdProbe.Settings(_dir, n)));
                Assert.NotEqual(RunIdProbe.Before(number), File.ReadAllText(RunIdProbe.Settings(_dir, number)));

                var undo = ConfigService.RestoreBackups(RunIdProbe.Discord, run.Id, run.Config.Single().Written, store, store.NewRunId(Now.AddMinutes(at + 1), "config-restore"), _ => RunIdProbe.Locate(_dir, number), _ => false);

                Assert.Equal(ConfigImportStatus.Applied, undo.Status);
                Assert.Equal(RunIdProbe.Before(number), File.ReadAllText(RunIdProbe.Settings(_dir, number)));
                Assert.All(others, o => Assert.Equal(o.Value, File.ReadAllText(RunIdProbe.Settings(_dir, o.Key))));
            }
        }
        finally
        {
            foreach (var probe in probes)
            {
                if (!probe.HasExited)
                {
                    probe.Kill();
                }

                await probe.WaitForExitAsync(TestContext.Current.CancellationToken);
                probe.Dispose();
            }
        }
    }

    private Process Start(int number)
    {
        var host = Environment.ProcessPath!;
        var info = new ProcessStartInfo(host) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            info.ArgumentList.Add(typeof(RunIdProbe).Assembly.Location);
        }

        info.Environment[RunIdProbe.Variable] = $"{_dir}|{number}";
        return Process.Start(info)!;
    }

    private static async Task<string> Line(Process probe) =>
        await probe.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken) ?? "<ended>";
}
