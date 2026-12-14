using Mesura.Core.GpuControl;
using Mesura.Core.Windows;
using Mesura.Platform.Tests.Gpu;
using Mesura.Platform.Windows.Gpu;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Gpu;
using Mesura.Setup.Windows.Windows;

namespace Mesura.Setup.Tests.Gpu;

/// <summary>
/// The window's way to the AMD driver (0.6): it never calls <c>amdadlx64.dll</c> in its own process, it asks Mesura's own command line. Here the command line is a stand-in that does what <c>GpuCli</c> does,
/// over the fake ADLX with the real ABI (the same reader, the same AMD writer, the same printed words): the reading comes back through the printed report, a write returns the id of the writer's record,
/// a command line that dies after the write is found by its record and put back, and a command line that is missing or prints nonsense is "could not be run", never a guess. Synthetic: no real GPU.
/// </summary>
[Collection("fake-adlx")]
public sealed class GpuCommandLineRunnerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-cli-gpu-").FullName;
    private bool _crashAfterWrite;
    private bool _crashBeforeRecord;

    /// <summary>The id the engine made and journaled before handing the write over (1.0 P2).</summary>
    private const string Id = "20261127T0130001234567Z-gpu-antilag";

    /// <summary>The PC's roles as the window would read them from Windows: a desktop whose only GPU is the Radeon the fake ADLX lists (1002:7550 rev C0). A model, not this host.</summary>
    private static readonly GpuRoleAssessment RadeonDesktop = GpuRoles.Assess(
        [new GpuAdapterFact("A", "AMD Radeon RX 9070 XT", 0x1002, 0x7550, 0xC0, Integrated: false, Hardware: true, "1.0", 16UL << 30)], null, ["A"]);

    public GpuCommandLineRunnerTests()
    {
        GpuCommandLineRunner.RunOverride = Cli;
        GpuRoleReader.ReadOverride = () => RadeonDesktop;
    }

    public void Dispose()
    {
        GpuCommandLineRunner.RunOverride = null;
        GpuRoleReader.ReadOverride = null;
        Directory.Delete(_dir, recursive: true);
    }

    private SetupStore Store => new(_dir, legacyRoot: null);

    private AmdGpuChanger Changer() => new(Store, static () => FakeAdlx.EntryPoints(), static () => new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero));

    private static FakeGpu Radeon(bool antiLagOn = false, FakeFeature? antiLag = null)
    {
        var gpu = new FakeGpu { AntiLagLevel = 0 };
        gpu.Features["antilag"] = antiLag ?? new FakeFeature(Enabled: antiLagOn);
        gpu.Features["chill"] = new FakeFeature(Enabled: true);
        return gpu;
    }

    private WindowsWriter Writer() => new(new UserContext("S-1-5-21-1-1-1-1001", "PC-owner", ""));   // no AMD writer handed in, and this host is not the command line: the window's route

    /// <summary>What <c>mesura gpu amd ...</c> prints, from the same reader and writer.</summary>
    private (int Exit, string Text)? Cli(IReadOnlyList<string> args)
    {
        if (args is not ["gpu", "amd", ..])
        {
            return (2, "Usage");
        }

        switch (args.Skip(2).ToArray())
        {
            case ["--json"]:
                return (0, "Windows catalog: built-in.\n" + AmdCommandLine.ToJson(AmdGpuReader.Read(FakeAdlx.EntryPoints())));
            case ["changes"]:
                return (0, Store.ListGpuChanges().Count == 0 ? "No GPU changes recorded yet." : string.Join("\n", Store.ListGpuChanges().Select(id => $"{id}  Written  AntiLag on  AMD")));
            case ["set", "antilag", var word, "--gpu", var gpu, "--change", var changeId, "--apply"]:
                if (_crashBeforeRecord)
                {
                    return (-1073741819, "Fatal error.\n0xC0000005");   // died before the writer kept its record: nothing reached the driver
                }

                var outcome = Changer().Apply(new AmdChange(GpuFeature.AntiLag, int.Parse(gpu, System.Globalization.CultureInfo.InvariantCulture), null, word == "on"), changeId);
                if (_crashAfterWrite)
                {
                    return (-1073741819, "Fatal error.\n0xC0000005");   // the process died: no "Change" line was printed
                }

                return (outcome.Status is GpuChangeStatus.Failed or GpuChangeStatus.NotConfirmed ? 1 : 0, Print(outcome));
            case ["undo", var id, "--apply"]:
                return (0, Print(Changer().Revert(id, apply: true)));
            default:
                return (2, "Usage");
        }
    }

    private static string Print(AmdChangeOutcome outcome) => outcome.Message + (outcome.Record is { } r ? $"\nChange {r.Id}: {r.Status}." : string.Empty);

    [Fact]
    public void The_reading_comes_back_through_the_printed_report_and_equals_the_direct_one()
    {
        FakeAdlx.Reset(Radeon(antiLagOn: true));

        var viaCommandLine = GpuCommandLineRunner.ReadAntiLag();

        Assert.Equal(GpuAvailability.Available, viaCommandLine!.Availability);
        Assert.True(viaCommandLine.Enabled);
        Assert.Equal(0, viaCommandLine.Level);
        Assert.Equal(Mesura.Platform.Windows.Windows.GpuFeatureReader.FromReport(AmdGpuReader.Read(FakeAdlx.EntryPoints()), RadeonDesktop), viaCommandLine);
        Assert.Equal(GpuTarget.Gaming, viaCommandLine.Target);
    }

    [Fact]
    public void G01_through_the_command_line_the_window_reads_the_roles_itself_and_a_radeon_igpu_beside_an_nvidia_card_is_not_the_gaming_gpu()
    {
        FakeAdlx.Reset(Radeon(antiLagOn: true));
        GpuRoleReader.ReadOverride = () => GpuRoles.Assess(
            [new GpuAdapterFact("I", "AMD Radeon(TM) Graphics", 0x1002, 0x7550, 0xC0, Integrated: true, Hardware: true, "31.0.21921.1000", 512UL << 20),
             new GpuAdapterFact("N", "NVIDIA GeForce RTX 3060 Laptop GPU", 0x10DE, 0x2560, 0xA1, Integrated: false, Hardware: true, "32.0.15.6094", 6UL << 30)],
            ["N", "I"], ["I"]);

        var reading = GpuCommandLineRunner.ReadAntiLag()!;

        Assert.Equal(GpuAvailability.Available, reading.Availability);
        Assert.Equal(GpuTarget.NotGaming, reading.Target);
        Assert.Contains("RTX 3060", reading.TargetNote, StringComparison.Ordinal);
    }

    [Fact]
    public void Variable_refresh_is_read_through_the_command_line_with_fixed_words_and_comes_back_as_printed()
    {
        var asked = new List<IReadOnlyList<string>>();
        var printed = new
        {
            assessment = DisplayVrr.Assess([new VrrDisplayFact("NVIDIA", 0, "Test Monitor", @"\\.\DISPLAY1", 165, true, false, null)]),
            notes = new[] { "AMD: NoDriver." },
        };
        GpuCommandLineRunner.RunOverride = args =>
        {
            asked.Add(args);
            return (0, "Windows catalog: built-in.\n" + System.Text.Json.JsonSerializer.Serialize(printed,
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }));
        };

        var vrr = GpuCommandLineRunner.ReadVrr(out var notes);

        Assert.Equal(["gpu", "vrr", "--json"], Assert.Single(asked));
        var display = Assert.Single(vrr!.Displays);
        Assert.Equal(VrrState.CanEnable, display.State);
        Assert.Equal("Test Monitor", display.Fact.Name);
        Assert.Equal(["AMD: NoDriver."], notes);
    }

    [Fact]
    public void The_amd_report_for_the_graphics_page_comes_back_through_the_command_line_with_the_frame_rate_target()
    {
        FakeAdlx.Reset(Radeon());

        var report = GpuCommandLineRunner.ReadAmd();

        Assert.Equal(AmdAvailability.Available, report!.Availability);
        Assert.Equal(120, Assert.Single(report.Gpus).FrameRateTargetFps);
        GpuCommandLineRunner.RunOverride = static _ => null;
        Assert.Null(GpuCommandLineRunner.ReadAmd());
    }

    [Fact]
    public void The_nvidia_report_is_read_through_the_command_line_with_fixed_words_and_nothing_else_is_taken_for_it()
    {
        var asked = new List<IReadOnlyList<string>>();
        var printed = new NvidiaReport(NvidiaAvailability.Available, "610.88", "r610_85", [],
            [new NvidiaProfileReport("base", null, [new NvidiaSettingReading("0x1057EB71", "Power management mode", true, 1, "Base Profile", "OK")], null)], null);
        GpuCommandLineRunner.RunOverride = args =>
        {
            asked.Add(args);
            return (0, System.Text.Json.JsonSerializer.Serialize(printed, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }));
        };

        var report = GpuCommandLineRunner.ReadNvidia();

        Assert.Equal(["gpu", "nvidia", "--json"], Assert.Single(asked));
        Assert.Equal(1u, Assert.Single(Assert.Single(report!.Profiles).Settings).Value);

        GpuCommandLineRunner.RunOverride = static _ => null;
        Assert.Null(GpuCommandLineRunner.ReadNvidia());
        GpuCommandLineRunner.RunOverride = static _ => (0, "no report here");
        Assert.Null(GpuCommandLineRunner.ReadNvidia());
    }

    [Fact]
    public void Variable_refresh_that_cannot_be_run_or_is_not_the_report_is_unread_with_a_reason_never_an_empty_list()
    {
        GpuCommandLineRunner.RunOverride = static _ => null;
        Assert.Null(GpuCommandLineRunner.ReadVrr(out var notRun));
        Assert.Contains("could not be run", Assert.Single(notRun), StringComparison.Ordinal);

        GpuCommandLineRunner.RunOverride = static _ => (0, "{ \"something\": 1 }");
        Assert.Null(GpuCommandLineRunner.ReadVrr(out var other));
        Assert.Contains("did not print", Assert.Single(other), StringComparison.Ordinal);

        GpuCommandLineRunner.RunOverride = static _ => (0, "not json");
        Assert.Null(GpuCommandLineRunner.ReadVrr(out _));
    }

    [Fact]
    public void A_write_through_the_command_line_returns_the_writers_record_and_the_undo_puts_it_back_with_chill()
    {
        FakeAdlx.Reset(Radeon());

        var result = Writer().SetGpuFeature("amd", "antilag", 0, enabled: true, Id);

        Assert.EndsWith("-gpu-antilag", result.ChangeId, StringComparison.Ordinal);
        Assert.Equal(["antilag=True"], FakeAdlx.Writes);

        Writer().UndoGpuChange(result.ChangeId);

        Assert.Equal(["antilag=True", "antilag=False", "chill=True"], FakeAdlx.Writes);
        Assert.Equal(GpuChangeStatus.Reverted, GpuChangeRecord.FromJson(Store.ReadGpuChange(result.ChangeId)!)!.Status);
    }

    [Fact]
    public void A_command_line_that_dies_after_the_write_is_found_by_its_record_and_the_change_is_put_back()
    {
        FakeAdlx.Reset(Radeon());
        _crashAfterWrite = true;

        var error = Assert.Throws<GpuWriteException>(() => Writer().SetGpuFeature("amd", "antilag", 0, enabled: true, Id));

        Assert.Contains("Fatal error", error.Message, StringComparison.Ordinal);
        Assert.Contains("put back", error.Message, StringComparison.Ordinal);
        Assert.Equal(["antilag=True", "antilag=False", "chill=True"], FakeAdlx.Writes);   // written by the dead process, put back by the next one
        var id = Assert.Single(Store.ListGpuChanges());
        Assert.Equal(GpuChangeStatus.Reverted, GpuChangeRecord.FromJson(Store.ReadGpuChange(id)!)!.Status);
    }

    [Fact]
    public void The_command_line_is_given_the_engines_id_and_keeps_its_record_under_it()
    {
        FakeAdlx.Reset(Radeon());
        var asked = new List<IReadOnlyList<string>>();
        GpuCommandLineRunner.RunOverride = args => { asked.Add(args); return Cli(args); };

        var result = Writer().SetGpuFeature("amd", "antilag", 0, enabled: true, Id);

        Assert.Equal(Id, result.ChangeId);
        Assert.Equal(["gpu", "amd", "set", "antilag", "on", "--gpu", "0", "--change", Id, "--apply"], Assert.Single(asked));
        Assert.Equal([Id], Store.ListGpuChanges());
    }

    [Fact]
    public void A_dead_command_line_after_its_record_leaves_something_unless_the_undo_confirms_and_before_its_record_leaves_nothing()
    {
        // After the write: put back from the record under the engine's id, confirmed by a new session: nothing left.
        FakeAdlx.Reset(Radeon());
        _crashAfterWrite = true;
        var afterWrite = Assert.Throws<GpuWriteException>(() => Writer().SetGpuFeature("amd", "antilag", 0, enabled: true, Id));
        Assert.True(afterWrite.NothingLeft);
        Assert.Equal(GpuChangeStatus.Reverted, GpuChangeRecord.FromJson(Store.ReadGpuChange(Id)!)!.Status);

        // Before the record: no record under the id, so the writer never reached the driver.
        _crashAfterWrite = false;
        _crashBeforeRecord = true;
        FakeAdlx.Reset(Radeon());
        const string other = "20261127T0130009999999Z-gpu-antilag";
        var beforeRecord = Assert.Throws<GpuWriteException>(() => Writer().SetGpuFeature("amd", "antilag", 0, enabled: true, other));
        Assert.True(beforeRecord.NothingLeft);
        Assert.Empty(FakeAdlx.Writes);
        Assert.Null(Store.ReadGpuChange(other));
    }

    [Fact]
    public void When_the_put_back_cannot_be_confirmed_or_the_records_cannot_be_listed_the_writer_does_not_say_nothing_is_left()
    {
        FakeAdlx.Reset(Radeon());
        _crashAfterWrite = true;
        GpuCommandLineRunner.RunOverride = args => args is [_, _, "undo", ..] ? (1, "Putting it back failed.") : Cli(args);

        Assert.False(Assert.Throws<GpuWriteException>(() => Writer().SetGpuFeature("amd", "antilag", 0, enabled: true, Id)).NothingLeft);

        // The command line died before its record, and the list of records can't be read: whether a record exists is unknown, so nothing is claimed.
        FakeAdlx.Reset(Radeon());
        _crashAfterWrite = false;
        _crashBeforeRecord = true;
        GpuCommandLineRunner.RunOverride = args => args is [_, _, "changes"] ? null : Cli(args);
        const string other = "20261127T0130009999999Z-gpu-antilag";
        Assert.False(Assert.Throws<GpuWriteException>(() => Writer().SetGpuFeature("amd", "antilag", 0, enabled: true, other)).NothingLeft);
    }

    [Fact]
    public void A_refusing_driver_is_reported_with_its_words_and_leaves_nothing_changed()
    {
        FakeAdlx.Reset(Radeon(antiLag: new FakeFeature(Enabled: false, WriteResult: Mesura.Platform.Windows.Gpu.Adlx.AdlxResult.Fail)));

        var error = Assert.Throws<GpuWriteException>(() => Writer().SetGpuFeature("amd", "antilag", 0, enabled: true, Id));

        Assert.Contains("refused", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_command_line_that_cannot_be_run_is_could_not_be_run_and_never_a_state()
    {
        GpuCommandLineRunner.RunOverride = static _ => null;

        var reading = GpuCommandLineRunner.ReadAntiLag();
        Assert.Equal(GpuAvailability.Unreadable, reading!.Availability);
        Assert.Null(reading.Enabled);
        Assert.Throws<GpuWriteException>(() => Writer().SetGpuFeature("amd", "antilag", 0, enabled: true, Id));
        Assert.Throws<InvalidOperationException>(() => Writer().UndoGpuChange("20261104T000000000Z-gpu-antilag"));
    }

    [Fact]
    public void Text_that_is_not_the_report_is_unreadable()
    {
        GpuCommandLineRunner.RunOverride = static _ => (0, "something else entirely");

        Assert.Equal(GpuAvailability.Unreadable, GpuCommandLineRunner.ReadAntiLag()!.Availability);
    }

    [Fact]
    public void Only_an_id_the_writer_made_is_passed_to_the_command_line()
    {
        Assert.Throws<ArgumentException>(() => GpuCommandLineRunner.UndoChange("../../x --apply"));
        Assert.Throws<ArgumentException>(() => GpuCommandLineRunner.UndoChange("20261104T000000000Z-gpu-antilag --gpu 1"));
    }
}
