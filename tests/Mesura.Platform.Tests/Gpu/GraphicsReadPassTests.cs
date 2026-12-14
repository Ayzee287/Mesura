using Mesura.Core.GpuControl;
using Mesura.Core.Windows;
using Mesura.Platform.Windows.Gpu;
using Mesura.Platform.Windows.Windows;

namespace Mesura.Platform.Tests.Gpu;

/// <summary>
/// 1.0 F0 (F0-02): one evaluation pass reads each driver's report, the GPU roles and the display facts once, however many settings it judges; a setting that can't be read keeps its own reason;
/// the plain reader (what the engine's checks before and after a write use) reads afresh every time. Counts are of calls into the sources, not timings. Models only: no driver is called.
/// </summary>
public sealed class GraphicsReadPassTests
{
    private sealed class Counts
    {
        public int Roles;
        public int AmdPresent;
        public int Amd;
        public int Nvidia;
        public int Vrr;
        public int Displays;
    }

    private static GpuRoleAssessment NvidiaRoles() =>
        GpuRoles.Assess([new GpuAdapterFact("N", "NVIDIA GeForce RTX 3080", GpuRoles.NvidiaVendorId, 0x2206, 0xA1, false, true, "1.0", 10UL << 30)], null, ["N"]);

    private static NvidiaReport Report(uint power = 1) =>
        new(NvidiaAvailability.Available, "591.00", "r590", [new NvidiaGpuReport(0, "NVIDIA GeForce RTX 3080", [])],
            [
                new NvidiaProfileReport("base", null, [new NvidiaSettingReading("0x1057EB71", "Power management mode", true, power, "Base Profile", "OK")], null),
                new NvidiaProfileReport("currentGlobal", true, [], null),
            ], null);

    private static GraphicsReadSources Sources(Counts n, bool? amdPresent = true, Func<AmdAdlxReport?>? amd = null, Func<NvidiaReport?>? nvidia = null, Func<GpuRoleAssessment>? roles = null) => new(
        () => { n.Roles++; return roles is null ? NvidiaRoles() : roles(); },
        () => { n.AmdPresent++; return amdPresent; },
        () => { n.Amd++; return amd?.Invoke(); },
        () => { n.Nvidia++; return nvidia is null ? Report() : nvidia(); },
        () => { n.Vrr++; return (null, "not read in this test"); },
        () => { n.Displays++; return ([], null); },
        "ADLX could not be read.",
        "NVAPI could not be read.");

    [Fact]
    public void A_pass_reads_each_report_and_the_roles_once_for_every_setting_it_judges()
    {
        var n = new Counts();
        var pass = new GraphicsReadPass(Sources(n));

        foreach (var setting in GpuSetting.Allowed)
        {
            pass.ReadGpuFeature(setting.Vendor, setting.Feature);
            pass.ReadGpuFeature(setting.Vendor, setting.Feature);
        }

        _ = pass.DisplaySync;
        _ = pass.DisplaySync;

        Assert.True(GpuSetting.Allowed.Count >= 8);
        Assert.Equal(1, n.Nvidia);
        Assert.Equal(1, n.Amd);
        Assert.Equal(1, n.AmdPresent);
        Assert.Equal(1, n.Roles);       // the GPU settings and the display facts share one role reading: nothing mixes two moments
        Assert.Equal(1, n.Displays);
        Assert.Equal(1, n.Vrr);
    }

    [Fact]
    public void A_report_that_cant_be_read_fails_only_its_own_makers_settings_each_with_its_reason()
    {
        var n = new Counts();
        var pass = new GraphicsReadPass(Sources(n, amd: () => null));

        var amd = pass.ReadGpuFeature(GpuSetting.Amd, GpuSetting.SmartAccessMemory)!;
        var antiLag = pass.ReadGpuFeature(GpuSetting.Amd, GpuSetting.AntiLag)!;
        var nvidia = pass.ReadGpuFeature(GpuSetting.Nvidia, "power-mode")!;

        Assert.Equal(GpuAvailability.Unreadable, amd.Availability);
        Assert.Equal("ADLX could not be read.", amd.Note);
        Assert.Equal(GpuAvailability.Unreadable, antiLag.Availability);
        Assert.Null(amd.State);
        Assert.Equal(GpuAvailability.Available, nvidia.Availability);
        Assert.Equal("user:1", nvidia.State);
        Assert.Equal(1, n.Amd); // a failed read isn't repeated within the pass either

        var noNvidia = new GraphicsReadPass(Sources(new Counts(), nvidia: () => null)).ReadGpuFeature(GpuSetting.Nvidia, "power-mode")!;
        Assert.Equal(GpuAvailability.Unreadable, noNvidia.Availability);
        Assert.Equal("NVAPI could not be read.", noNvidia.Note);
    }

    [Fact]
    public void Without_an_nvidia_adapter_nvidias_report_is_never_asked_and_the_setting_says_no_adapter_as_the_command_line_does()
    {
        // 1.0 F0 (F0-01): seen on screen on this Intel-only PC. The window's command line printed no NVIDIA report, so Activity said "couldn't be read" while history show said "no NVIDIA adapter".
        var intelOnly = GpuRoles.Assess([new GpuAdapterFact("I", "Intel(R) UHD Graphics", GpuRoles.IntelVendorId, 0x9BC4, 0x05, true, true, "31.0.101.2111", 512UL << 20)], null, ["I"]);
        var n = new Counts();
        var reading = new GraphicsReadPass(Sources(n, nvidia: () => null, roles: () => intelOnly)).ReadGpuFeature(GpuSetting.Nvidia, "power-mode")!;

        Assert.Equal(GpuAvailability.NoAdapter, reading.Availability);
        Assert.Equal(0, n.Nvidia);
        Assert.Equal(GpuAvailability.NoAdapter, GpuFeatureReader.FromNvidia(new NvidiaReport(NvidiaAvailability.NoDriver, null, null, [], [], "nvapi64.dll not found"), intelOnly, "power-mode").Availability);

        // Adapters that can't be listed are not "no adapter": the report is still asked, and its absence stays "unreadable".
        var unlisted = new GraphicsReadPass(Sources(new Counts(), nvidia: () => null, roles: () => GpuRoles.Assess(null, null, null))).ReadGpuFeature(GpuSetting.Nvidia, "power-mode")!;
        Assert.Equal(GpuAvailability.Unreadable, unlisted.Availability);
    }

    [Theory]
    [InlineData(false, GpuAvailability.NoAdapter)]
    [InlineData(null, GpuAvailability.Unreadable)]
    public void Without_an_amd_adapter_amds_library_is_never_asked(bool? present, GpuAvailability expected)
    {
        var n = new Counts();
        var pass = new GraphicsReadPass(Sources(n, amdPresent: present));

        Assert.Equal(expected, pass.ReadGpuFeature(GpuSetting.Amd, GpuSetting.FreeSync)!.Availability);
        Assert.Equal(expected, pass.ReadGpuFeature(GpuSetting.Amd, GpuSetting.AntiLag)!.Availability);
        Assert.Equal(0, n.Amd);
    }

    [Fact]
    public void A_setting_mesura_doesnt_read_is_null_and_reads_nothing()
    {
        var n = new Counts();
        Assert.Null(new GraphicsReadPass(Sources(n)).ReadGpuFeature("intel", "anything"));
        Assert.Equal(0, n.Nvidia + n.Amd + n.Roles);
    }

    /// <summary>The window's way: the command line hands each report over whole (<see cref="IGpuReportSource"/>), counted.</summary>
    private sealed class ReportTools : ISystemSettingSource, IGpuReportSource
    {
        public int Nvidia;
        public int Amd;
        public int Vrr;
        public NvidiaReport? ReadNvidiaReport()
        {
            Nvidia++;
            return Report();
        }

        public AmdAdlxReport? ReadAmdReport()
        {
            Amd++;
            return null;
        }

        public VrrAssessment? ReadVrrReport(out IReadOnlyList<string> notes)
        {
            Vrr++;
            notes = [];
            return null;
        }

        public GpuFeatureReading? ReadGpuFeature(string vendor, string feature) => throw new InvalidOperationException("a report source is never asked one setting at a time");

        public string? Read(string kind, string name) => null;

        public void Refresh()
        {
        }
    }

    [Fact]
    public void The_plain_reader_reads_afresh_every_time_and_a_pass_reader_once()
    {
        // Counts only: the GPU roles come from this PC's real (read-only) adapter list, so the states depend on the machine the tests run on. Since 1.0 F0 completion a PC whose adapters
        // include no NVIDIA one isn't asked for NVIDIA's report at all, so there each NVIDIA count is 0; the display report is counted on every PC.
        var perRead = GpuRoleReader.Read() is { Adapters.Count: > 0 } real && !real.Adapters.Any(a => a.Adapter.VendorId == GpuRoles.NvidiaVendorId) ? 0 : 1;
        var tools = new ReportTools();
        var reader = new SystemStateReader(tools);

        _ = reader.ReadGpuFeature(GpuSetting.Nvidia, "power-mode");
        _ = reader.ReadGpuFeature(GpuSetting.Nvidia, "power-mode");
        Assert.Equal(2 * perRead, tools.Nvidia); // what a write's own check sees: the PC now, every time
        _ = reader.ReadDisplaySync();
        _ = reader.ReadDisplaySync();
        Assert.Equal(2, tools.Vrr);
        Assert.IsNotAssignableFrom<IEvaluationPass>(reader);

        var pass = reader.ForEvaluationPass();
        Assert.IsAssignableFrom<IEvaluationPass>(pass);
        Assert.Same(pass, pass.ForEvaluationPass()); // a nested evaluation shares its pass
        foreach (var feature in new[] { "power-mode", "low-latency", "shader-cache-size", "frame-limit", "vsync", "power-mode" })
        {
            _ = pass.ReadGpuFeature(GpuSetting.Nvidia, feature);
        }

        _ = pass.ReadDisplaySync();
        _ = pass.ReadDisplaySync();
        Assert.Equal(3 * perRead, tools.Nvidia);
        Assert.Equal(3, tools.Vrr);

        _ = reader.ForEvaluationPass().ReadGpuFeature(GpuSetting.Nvidia, "power-mode"); // a new pass reads anew
        Assert.Equal(4 * perRead, tools.Nvidia);
        _ = reader.ForEvaluationPass().ReadDisplaySync();
        Assert.Equal(4, tools.Vrr);
    }

    [Fact]
    public void The_engine_refuses_a_pass_reader_so_a_write_is_never_authorised_by_one()
    {
        var reader = new SystemStateReader(new ReportTools());
        Assert.Throws<ArgumentException>(() => new WindowsConfigurator(reader.ForEvaluationPass(), NoWrites()));
        _ = new WindowsConfigurator(reader, NoWrites()); // the plain reader is accepted
    }

    /// <summary>A writer every call of which fails: these tests never write.</summary>
    public class ThrowingWriter : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args) => throw new InvalidOperationException("no write in this test");
    }

    private static IWindowsWriter NoWrites() => System.Reflection.DispatchProxy.Create<IWindowsWriter, ThrowingWriter>();
}
