using Mesura.Core.GpuControl;
using Mesura.Core.Windows;
using Mesura.Platform.Tests.Gpu;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Gpu;
using Mesura.Setup.Windows.Windows;

namespace Mesura.Setup.Tests.Gpu;

/// <summary>
/// 1.0 F5-02 (owner decision D1): no AMD write is applied until it is validated on a real Radeon in this version. Anti-Lag (HW-A1), SmartAccess Memory (HW-A3), FreeSync (HW-A5) and the frame rate
/// target (HW-A4) are refused by the AMD writer itself, the production one, before ADLX is loaded or a record is kept, whichever route asks: the command line (GpuVerbConsistencyTests) and the
/// engine's writer in process. Each test proves that nothing was written, not that a button is missing. Undo of a change recorded earlier is never held back. Against the fake ADLX with the real
/// ABI; nothing here touches a real Radeon, and nothing here is a hardware validation (OD-5).
/// </summary>
[Collection("fake-adlx")]
public sealed class AmdD1WriterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-amd-d1-").FullName;
    private long _tick;
    private int _loads;

    public void Dispose()
    {
        FakeAdlx.BeforeWrite = null;
        Directory.Delete(_dir, recursive: true);
    }

    private SetupStore Store => new(_dir, legacyRoot: null);

    private static GpuRoleAssessment RadeonDesktop() =>
        GpuRoles.Assess([new GpuAdapterFact("A", "AMD Radeon RX 9070 XT", 0x1002, 0x7550, 0xC0, false, true, "32.0.21025.1001", 0)], null, ["A"]);

    private DateTimeOffset Now() => new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero).AddMilliseconds(++_tick);

    /// <summary>The writer as an earlier build had it (no hold-back): used only to make the record an earlier build kept.</summary>
    private AmdGpuChanger Earlier() => new(Store, static () => FakeAdlx.EntryPoints(), Now, static () => RadeonDesktop());

    /// <summary>The writer with this build's rule (<see cref="GraphicsValidation.AmdWriteHeldBack"/>, as the production constructor passes it) over the fake ADLX, counting each load of it.</summary>
    private AmdGpuChanger HeldBack() => new(Store, () => { _loads++; return FakeAdlx.EntryPoints(); }, Now, static () => RadeonDesktop(), GraphicsValidation.AmdWriteHeldBack);

    private static FakeGpu Radeon(bool antiLagOn = false)
    {
        var gpu = new FakeGpu { Name = "AMD Radeon RX 9070 XT", DeviceId = "7550", AntiLagLevel = 0, FrtcFps = 141 };
        gpu.Features["antilag"] = new FakeFeature(Enabled: antiLagOn);
        gpu.Features["chill"] = new FakeFeature(Enabled: true);
        gpu.Features["sam"] = new FakeFeature(Enabled: false);
        gpu.Features["frtc"] = new FakeFeature(Enabled: false);
        return gpu;
    }

    private static void Prepare(bool antiLagOn = false)
    {
        FakeAdlx.Reset(Radeon(antiLagOn));
        FakeAdlx.Displays[0].Features["freesync"] = new FakeFeature(Enabled: false);
    }

    public static TheoryData<GpuFeature, bool> Writes() => new()
    {
        { GpuFeature.AntiLag, true }, { GpuFeature.AntiLag, false },
        { GpuFeature.SmartAccessMemory, true }, { GpuFeature.SmartAccessMemory, false },
        { GpuFeature.FreeSync, true }, { GpuFeature.FreeSync, false },
        { GpuFeature.FrameRateTarget, true },
    };

    private static AmdChange Change(GpuFeature feature, bool on) =>
        new(feature, 0, feature == GpuFeature.FreeSync ? 0 : null, on, feature == GpuFeature.FrameRateTarget ? 138 : null);

    [Theory]
    [MemberData(nameof(Writes))]
    public void The_production_writer_refuses_every_amd_write_before_adlx_is_loaded_and_keeps_no_record(GpuFeature feature, bool on)
    {
        Assert.True(GraphicsValidation.AmdWriteHeldBack(feature));   // tests run with every experimental switch off

        // The public constructor is the one the command line and the engine use: its loader is the system's ADLX, so reaching it would fail loudly here; it is never reached.
        var production = new AmdGpuChanger(Store).Apply(Change(feature, on));

        Assert.Equal(GpuChangeStatus.NotWritten, production.Status);
        Assert.Equal(AmdGpuChanger.HeldBackMessage(feature), production.Message);
        Assert.Contains("held back in this build until it is validated on a real Radeon (OD-5, owner decision D1); nothing was changed.", production.Message, StringComparison.Ordinal);
        Assert.Null(production.Record);
        Assert.Null(production.Preview);
        Assert.Empty(Store.ListGpuChanges());
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public void A_held_back_write_with_the_engines_journaled_id_loads_nothing_writes_nothing_and_records_nothing(GpuFeature feature, bool on)
    {
        Prepare();
        var loadsBefore = FakeAdlx.LoadCount;
        var id = $"20261212T0900000000001Z-gpu-{feature.ToString().ToLowerInvariant()}";

        var outcome = HeldBack().Apply(Change(feature, on), id);

        Assert.Equal(GpuChangeStatus.NotWritten, outcome.Status);
        Assert.Null(outcome.Record);
        Assert.Equal(0, _loads);
        Assert.Equal(loadsBefore, FakeAdlx.LoadCount);
        Assert.Empty(FakeAdlx.Writes);
        Assert.Null(Store.ReadGpuChange(id));
        Assert.Empty(Store.ListGpuChanges());
    }

    [Fact]
    public void The_engines_writer_in_process_throws_for_anti_lag_with_nothing_left_so_the_engine_never_reports_it_applied()
    {
        Prepare();
        var writer = new WindowsWriter(new UserContext("S-1-5-21-1-1-1-1001", "PC-owner", "")) { GpuChanger = HeldBack };

        var error = Assert.Throws<GpuWriteException>(() => writer.SetGpuFeature("amd", "antilag", 0, enabled: true, "20261212T0900000000002Z-gpu-antilag"));

        Assert.True(error.NothingLeft);
        Assert.Contains("held back in this build", error.Message, StringComparison.Ordinal);
        Assert.Empty(FakeAdlx.Writes);
        Assert.Equal(0, _loads);
        Assert.Empty(Store.ListGpuChanges());
        Assert.False(FakeAdlx.Gpus[0].Features["antilag"].Enabled);
    }

    [Theory]
    [InlineData("sam", null, null, "smartaccessmemory")]
    [InlineData("freesync", null, 0, "freesync")]
    [InlineData("frtc", 138u, null, "frameratetarget")]
    public void The_engines_writer_in_process_throws_for_sam_freesync_and_the_frame_rate_target_with_nothing_left(string feature, uint? value, int? display, string idWord)
    {
        Prepare();
        var writer = new WindowsWriter(new UserContext("S-1-5-21-1-1-1-1001", "PC-owner", "")) { GpuChanger = HeldBack };
        var setting = GpuSetting.Allowed.Single(a => a.Vendor == GpuSetting.Amd && a.Feature == feature);
        Assert.Equal(idWord, WindowsConfigurator.IdWord(setting));

        var error = Assert.Throws<GpuWriteException>(() => writer.SetGpuValue(new GpuWriteRequest("amd", feature, 0, true, value, display, null), $"20261212T0900000000003Z-gpu-{idWord}"));

        Assert.True(error.NothingLeft);
        Assert.Contains("held back in this build", error.Message, StringComparison.Ordinal);
        Assert.Empty(FakeAdlx.Writes);
        Assert.Equal(0, _loads);
        Assert.Empty(Store.ListGpuChanges());
    }

    [Theory]
    [InlineData("antilag")]
    [InlineData("sam")]
    [InlineData("freesync")]
    public void In_the_window_the_engines_writer_reports_the_command_lines_hold_back_as_a_failure_with_nothing_left(string feature)
    {
        // The window never loads ADLX: it runs `mesura gpu amd set … --change <id> --apply`, which (GpuVerbConsistencyTests, a real process) exits 2 with the held-back sentence and records nothing.
        var asked = new List<IReadOnlyList<string>>();
        GpuCommandLineRunner.RunOverride = args =>
        {
            asked.Add(args);
            return args switch
            {
                ["gpu", "amd", "set", ..] => (2, "Writing this AMD setting is held back in this build until it is validated on real hardware (OD-5); nothing was changed."),
                ["gpu", "amd", "changes"] => (0, "No GPU changes are recorded."),
                _ => (2, "Usage"),
            };
        };
        try
        {
            var writer = new WindowsWriter(new UserContext("S-1-5-21-1-1-1-1001", "PC-owner", "")) { GpuRecords = () => Store };
            var error = feature == "antilag"
                ? Assert.Throws<GpuWriteException>(() => writer.SetGpuFeature("amd", "antilag", 0, enabled: true, "20261212T0900000000004Z-gpu-antilag"))
                : Assert.Throws<GpuWriteException>(() => writer.SetGpuValue(new GpuWriteRequest("amd", feature, 0, true, null, feature == "freesync" ? 0 : null, null),
                    $"20261212T0900000000004Z-gpu-{(feature == "sam" ? "smartaccessmemory" : feature)}"));

            Assert.True(error.NothingLeft);
            Assert.Contains("held back in this build", error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(asked, a => a.Contains("undo"));   // nothing was recorded, so nothing is put back
            Assert.Empty(Store.ListGpuChanges());
        }
        finally
        {
            GpuCommandLineRunner.RunOverride = null;
        }
    }

    [Fact]
    public void A_change_an_earlier_build_recorded_is_still_undone_exactly_while_every_new_write_is_refused()
    {
        Prepare();
        var earlier = Earlier().Apply(Change(GpuFeature.AntiLag, true));
        Assert.Equal(GpuChangeStatus.Applied, earlier.Status);
        Assert.True(FakeAdlx.Gpus[0].Features["antilag"].Enabled);
        FakeAdlx.Writes.Clear();

        var refused = HeldBack().Apply(Change(GpuFeature.AntiLag, false));
        Assert.Equal(GpuChangeStatus.NotWritten, refused.Status);
        Assert.Empty(FakeAdlx.Writes);
        Assert.Equal([earlier.Record!.Id], Store.ListGpuChanges());

        var preview = HeldBack().Preview(Change(GpuFeature.AntiLag, false));   // a preview is never held back: it reads, it never writes
        Assert.NotNull(preview.Preview);
        Assert.Empty(FakeAdlx.Writes);

        var undo = HeldBack().Revert(earlier.Record.Id, apply: true);

        Assert.Equal(GpuChangeStatus.Reverted, undo.Status);
        Assert.False(FakeAdlx.Gpus[0].Features["antilag"].Enabled);
        Assert.True(FakeAdlx.Gpus[0].Features["chill"].Enabled);   // the exact start: Chill as it was
        Assert.Equal(GpuChangeStatus.Reverted, GpuChangeRecord.FromJson(Store.ReadGpuChange(earlier.Record.Id)!)!.Status);
        Assert.Equal(FakeAdlx.LoadCount, FakeAdlx.UnloadCount);
        Assert.Equal(0, FakeAdlx.LiveReferences);
    }

    [Fact]
    public void The_operation_an_earlier_build_applied_still_finds_its_writer_for_undo_while_the_catalog_this_build_ships_leaves_it_out()
    {
        Assert.Null(WindowsCatalog.Default.ById("gpu.amd-anti-lag-on"));
        Assert.True(WindowsCatalog.IsHeldBack("gpu.amd-anti-lag-on"));
        var op = WindowsCatalog.WithheldById("gpu.amd-anti-lag-on");
        Assert.NotNull(op);
        Assert.Equal(new GpuSetting("amd", "antilag", true), Assert.Single(op!.GpuSettings));
    }
}
