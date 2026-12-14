using Mesura.Core.GpuControl;
using Mesura.Core.Profiles;
using Mesura.Core.Windows;
using Mesura.Platform.Windows.Gpu;
using Mesura.Platform.Windows.Windows;

namespace Mesura.Platform.Tests.Gpu;

/// <summary>
/// 1.0 P6: what the engine is told about the AMD settings of Maximum (from the fake ADLX with the real ABI) and about NVIDIA's Base Profile settings (from NVIDIA's report), for the GPU games run on,
/// in the state words the engine compares. Models only.
/// </summary>
[Collection("fake-adlx")]
public sealed class GpuFeatureReaderP6Tests
{
    private static GpuFeatureReading Amd(string feature, FakeGpu gpu, int displays = 1)
    {
        FakeAdlx.Reset(gpu);
        for (var i = 1; i < displays; i++)
        {
            FakeAdlx.Displays.Add(new FakeDisplay());
        }

        return GpuFeatureReader.FromReport(AmdGpuReader.Read(FakeAdlx.EntryPoints()), GpuFeatureReaderTests.RadeonDesktop(), feature);
    }

    [Theory]
    [InlineData(true, 138, "on:138")]
    [InlineData(false, 120, "off")]
    public void The_frame_rate_target_reads_as_on_with_its_fps_or_off(bool on, int fps, string state)
    {
        var gpu = new FakeGpu { FrtcFps = fps };
        gpu.Features["frtc"] = new FakeFeature(Enabled: on);

        var reading = Amd(GpuSetting.FrameRateTarget, gpu);

        Assert.Equal(GpuTarget.Gaming, reading.Target);
        Assert.True(reading.Supported);
        Assert.Equal(state, reading.State);
    }

    [Fact]
    public void Sam_and_freesync_read_for_the_gaming_gpu_and_its_one_display()
    {
        Assert.Equal("on", Amd(GpuSetting.SmartAccessMemory, new FakeGpu()).State);

        var freesync = Amd(GpuSetting.FreeSync, new FakeGpu());
        Assert.Equal("on", freesync.State);
        Assert.Equal(0, freesync.DisplayIndex);

        // Two displays on the gaming GPU: which one isn't decided on a guess.
        var two = Amd(GpuSetting.FreeSync, new FakeGpu(), displays: 2);
        Assert.Null(two.State);
        Assert.Null(two.Supported);
    }

    private static NvidiaReport Report(string? source = "Base Profile", bool? set = true, uint? value = 1, bool? sameAsBase = true, string? problem = null) =>
        new(NvidiaAvailability.Available, "591.00", "r590", [new NvidiaGpuReport(0, "NVIDIA GeForce RTX 3080", [])],
            [
                new NvidiaProfileReport("base", null, [new NvidiaSettingReading("0x1057EB71", "Power management mode", set, set == true ? value : null, set == true ? source : null, "OK")], problem),
                new NvidiaProfileReport("currentGlobal", sameAsBase, [], null),
            ], null);

    private static GpuRoleAssessment Nvidia() =>
        GpuRoles.Assess([new GpuAdapterFact("N", "NVIDIA GeForce RTX 3080", GpuRoles.NvidiaVendorId, 0x2206, 0xA1, false, true, "1.0", 10UL << 30)], null, ["N"]);

    [Theory]
    [InlineData("Base Profile", true, "user:1")]
    [InlineData("this profile", true, "user:1")]
    [InlineData("Base Profile (predefined)", true, "predefined:1")]
    [InlineData("global profile", true, "inherited:1")]
    [InlineData("driver default profile", true, "inherited:1")]
    [InlineData(null, false, "absent")]
    public void An_nvidia_setting_reads_in_the_writers_four_states(string? source, bool set, string state)
    {
        var reading = GpuFeatureReader.FromNvidia(Report(source, set), Nvidia(), "power-mode");
        Assert.Equal(GpuAvailability.Available, reading.Availability);
        Assert.Equal(GpuTarget.Gaming, reading.Target);
        Assert.True(reading.Supported);
        Assert.Equal(state, reading.State);
    }

    [Fact]
    public void Another_global_profile_is_a_reason_and_unreadable_answers_are_unknown()
    {
        var other = GpuFeatureReader.FromNvidia(Report(sameAsBase: false), Nvidia(), "power-mode");
        Assert.Equal(PlanReason.NvidiaGlobalNotBase, other.ReasonCode);
        Assert.Null(other.State);

        Assert.Null(GpuFeatureReader.FromNvidia(Report(sameAsBase: null), Nvidia(), "power-mode").Supported);
        Assert.Null(GpuFeatureReader.FromNvidia(Report(set: null), Nvidia(), "power-mode").State);
        Assert.Null(GpuFeatureReader.FromNvidia(Report(problem: "DRS load: ERROR"), Nvidia(), "power-mode").State);
    }

    [Fact]
    public void An_nvidia_setting_is_for_the_gaming_gpu_only_and_needs_an_nvidia_adapter_and_driver()
    {
        var hybrid = GpuRoles.Assess(
            [new GpuAdapterFact("A", "AMD Radeon RX 9070 XT", GpuRoles.AmdVendorId, 0x7550, 0xC0, false, true, "1.0", 16UL << 30),
             new GpuAdapterFact("N", "NVIDIA GeForce GT 1030", GpuRoles.NvidiaVendorId, 0x1D01, 0xA1, false, true, "1.0", 2UL << 30)], ["A", "N"], ["A"]);
        Assert.Equal(GpuTarget.NotGaming, GpuFeatureReader.FromNvidia(Report(), hybrid, "power-mode").Target);

        var radeonOnly = GpuFeatureReaderTests.RadeonDesktop();
        Assert.Equal(GpuAvailability.NoAdapter, GpuFeatureReader.FromNvidia(Report(), radeonOnly, "power-mode").Availability);

        var noDriver = new NvidiaReport(NvidiaAvailability.NoDriver, null, null, [], [], "nvapi64.dll missing");
        Assert.Equal(GpuAvailability.NoDriver, GpuFeatureReader.FromNvidia(noDriver, Nvidia(), "power-mode").Availability);
        Assert.Equal(GpuAvailability.Unreadable, GpuFeatureReader.FromNvidia(Report(), Nvidia(), "dlss").Availability);
    }
}
