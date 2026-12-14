using Mesura.Core.GpuControl;
using Mesura.Core.Support;
using Mesura.Core.Windows;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Gpu;

namespace Mesura.Setup.Tests.Gpu;

/// <summary>
/// 1.0.0 Stable, the OD-5 audit before publication (2026-12-14): like the AMD writer since F5-02, the NVIDIA Base Profile writer refuses every write itself while the NVIDIA hold-back is on,
/// before NVAPI is loaded or a record is kept, whichever route asks (the command line checks the same rule first, GpuVerbConsistencyTests). The production constructor is used: its loader is the
/// system's NVAPI, and it is never reached, so nothing here touches a real NVIDIA driver. Undo of an earlier change is not held back (NvidiaDrsWriter.Revert has no such check).
/// </summary>
public sealed class NvidiaHeldBackWriterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mesura-nvidia-held-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private SetupStore Store => new(_dir, legacyRoot: null);

    private static bool SwitchesOff() => Experimental.Active().Count == 0;

    [Theory]
    [InlineData("power-mode")]
    [InlineData("low-latency")]
    [InlineData("shader-cache-size")]
    [InlineData("frame-limit")]
    public void The_production_writer_refuses_every_base_profile_write_before_nvapi_is_loaded_and_keeps_no_record(string key)
    {
        Assert.SkipUnless(SwitchesOff(), "experimental switches are on in this Debug run");
        Assert.True(GraphicsValidation.CommandLineWriteHeldBack(GpuSetting.Nvidia, key));

        var outcome = new NvidiaDrsWriter(Store).Apply(new NvidiaChange(DrsSettings.ByKey(key)!, 1), "20261214T1200000000001Z-gpu-nvidia");

        Assert.Equal(GpuChangeStatus.NotWritten, outcome.Status);
        Assert.Equal(NvidiaDrsWriter.HeldBackMessage, outcome.Message);
        Assert.Null(outcome.Record);
        Assert.Empty(Store.ListNvidiaChanges());
    }

    [Fact]
    public void The_production_writer_refuses_the_variable_refresh_set_before_nvapi_is_loaded_and_keeps_no_record()
    {
        Assert.SkipUnless(SwitchesOff(), "experimental switches are on in this Debug run");

        var outcome = new NvidiaDrsWriter(Store).ApplySet(
        [
            (new NvidiaChange(DrsSettings.FrameRateLimit, 138, 144), "20261214T1200000000002Z-gpu-nvidia"),
            (new NvidiaChange(DrsSettings.VerticalSync, DrsSettings.VerticalSync.Named["FORCEON"], 144), "20261214T1200000000003Z-gpu-nvidia"),
        ]);

        Assert.Equal(GpuChangeStatus.NotWritten, outcome.Status);
        Assert.Equal(NvidiaDrsWriter.HeldBackMessage, outcome.Message);
        Assert.Empty(outcome.Records);
        Assert.Empty(Store.ListNvidiaChanges());
    }
}
