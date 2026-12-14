using Mesura.Core.GpuControl;
using Mesura.Core.Windows;
using Mesura.Setup.Windows.Gpu;

namespace Mesura.Setup.Tests.Gpu;

/// <summary>
/// 1.0 P6: the words the window hands the command line for a GPU setting with a value (fixed words, numbers and the engine's change id only), how an answer is read (applied, restart needed, anything
/// else settled from the writer's own record) and that an NVIDIA change goes back through NVIDIA's writer. The command line is a stand-in that records what it was asked: no driver is involved.
/// </summary>
[Collection("fake-adlx")]
public sealed class GpuCommandLineValueTests : IDisposable
{
    private readonly List<IReadOnlyList<string>> _asked = [];
    private Func<IReadOnlyList<string>, (int, string)?> _answer = _ => (0, "");

    public GpuCommandLineValueTests() => GpuCommandLineRunner.RunOverride = args =>
    {
        _asked.Add(args);
        return _answer(args);
    };

    public void Dispose() => GpuCommandLineRunner.RunOverride = null;

    private const string NvidiaId = "20261128T0100001234567Z-gpu-nvidia";
    private const string FrtcId = "20261128T0100001234567Z-gpu-frameratetarget";
    private const string SamId = "20261128T0100001234567Z-gpu-smartaccessmemory";

    [Fact]
    public void Vsync_never_goes_to_the_command_line_as_a_single_setting()
    {
        // 1.0 P7: V-Sync is written only inside the variable-refresh set (vrr-set); the single-setting words are never built for it.
        var e = Assert.Throws<GpuWriteException>(() => GpuCommandLineRunner.SetValue(new GpuWriteRequest("nvidia", "vsync", 0, true, DrsSettings.VerticalSync.Named["FORCEON"], null, 143.856), NvidiaId));
        Assert.True(e.NothingLeft);
        Assert.Empty(_asked);

        _answer = _ => (0, $"Change {NvidiaId}: Applied.");
        GpuCommandLineRunner.SetValue(new GpuWriteRequest("nvidia", "power-mode", 0, true, 1, null, null), NvidiaId);
        Assert.Equal(["gpu", "nvidia", "set", "power-mode", "1", "--change", NvidiaId, "--apply"], _asked.Single());
    }

    [Fact]
    public void The_amd_frame_rate_target_carries_its_fps_and_gpu_and_freesync_its_display()
    {
        _answer = _ => (0, $"Change {FrtcId}: Applied.");
        GpuCommandLineRunner.SetValue(new GpuWriteRequest("amd", "frtc", 1, true, 138, null, 144), FrtcId);
        Assert.Equal(["gpu", "amd", "set", "frtc", "on", "--gpu", "1", "--fps", "138", "--change", FrtcId, "--apply"], _asked.Single());

        const string FreeSyncId = "20261128T0100001234567Z-gpu-freesync";
        _answer = _ => (0, $"Change {FreeSyncId}: Applied.");
        GpuCommandLineRunner.SetValue(new GpuWriteRequest("amd", "freesync", 0, true, null, 2, null), FreeSyncId);
        Assert.Equal(["gpu", "amd", "set", "freesync", "on", "--gpu", "0", "--display", "2", "--change", FreeSyncId, "--apply"], _asked[^1]);
    }

    [Fact]
    public void A_restart_request_is_kept_and_said_and_never_called_applied()
    {
        _answer = _ => (0, $"The driver took the change but it needs a restart before it is in effect. Not confirmed.\nChange {SamId}: RestartNeeded.");
        var result = GpuCommandLineRunner.SetValue(new GpuWriteRequest("amd", "sam", 0, true, null, null, null), SamId);
        Assert.True(result.RestartNeeded);
        Assert.Single(_asked); // nothing put back
    }

    [Fact]
    public void A_failed_nvidia_write_is_settled_by_nvidias_own_record()
    {
        _answer = args => args[2] switch
        {
            "set" => (1, "The driver refused the change (INVALID_USER_PRIVILEGE)."),
            "changes" => (0, $"{NvidiaId}  Failed  power-mode = PREFER_MAX (1)"),
            _ => (0, $"Change {NvidiaId}: NotWritten."),
        };

        var e = Assert.Throws<GpuWriteException>(() => GpuCommandLineRunner.SetValue(new GpuWriteRequest("nvidia", "power-mode", 0, true, 1, null, null), NvidiaId));

        Assert.True(e.NothingLeft);
        Assert.Equal(["gpu", "nvidia", "changes"], _asked[1]);
        Assert.Equal(["gpu", "nvidia", "undo", NvidiaId, "--apply"], _asked[2]);
    }

    [Fact]
    public void An_nvidia_change_is_undone_by_nvidias_writer_and_an_amd_one_by_amds()
    {
        _answer = args => (0, $"Change {args[3]}: Reverted.");
        GpuCommandLineRunner.UndoChange(NvidiaId);
        GpuCommandLineRunner.UndoChange(FrtcId);
        Assert.Equal(["gpu", "nvidia", "undo", NvidiaId, "--apply"], _asked[0]);
        Assert.Equal(["gpu", "amd", "undo", FrtcId, "--apply"], _asked[1]);
    }

    [Fact]
    public void A_value_the_header_doesnt_allow_never_reaches_the_command_line()
    {
        var e = Assert.Throws<GpuWriteException>(() => GpuCommandLineRunner.SetValue(new GpuWriteRequest("nvidia", "power-mode", 0, true, 99, null, null), NvidiaId));
        Assert.True(e.NothingLeft);
        Assert.Empty(_asked);
    }

    private const string LimitId = "20261202T0100001234567Z-gpu-nvidia";
    private const string VsyncId = "20261202T0100001234568Z-gpu-nvidia";

    private static readonly (GpuWriteRequest, string)[] TheSet =
    [
        (new GpuWriteRequest("nvidia", "frame-limit", 0, true, 138, null, 144), LimitId),
        (new GpuWriteRequest("nvidia", "vsync", 0, true, DrsSettings.VerticalSync.Named["FORCEON"], null, 144), VsyncId),
    ];

    [Fact]
    public void The_set_goes_to_the_command_line_as_one_call_and_is_applied_only_when_both_halves_are()
    {
        _answer = _ => (0, $"Change {LimitId}: Applied.\nChange {VsyncId}: Applied.");
        GpuCommandLineRunner.SetNvidiaSet(TheSet);
        Assert.Equal(["gpu", "nvidia", "vrr-set", "--refresh", "144", "--limit", "138", "--limit-change", LimitId, "--vsync-change", VsyncId, "--apply"], _asked.Single());
    }

    [Fact]
    public void A_set_not_applied_as_a_whole_is_put_back_half_by_half_newest_first()
    {
        _answer = args => args[2] switch
        {
            "vrr-set" => (1, $"The set was not confirmed as a whole.\nChange {LimitId}: NotConfirmed.\nChange {VsyncId}: NotConfirmed."),
            "changes" => (0, $"{LimitId}  NotConfirmed\n{VsyncId}  NotConfirmed"),
            _ => (0, $"Change {args[3]}: Reverted."),
        };

        var e = Assert.Throws<GpuWriteException>(() => GpuCommandLineRunner.SetNvidiaSet(TheSet));

        Assert.True(e.NothingLeft);
        Assert.Equal(["gpu", "nvidia", "undo", VsyncId, "--apply"], _asked[2]);
        Assert.Equal(["gpu", "nvidia", "undo", LimitId, "--apply"], _asked[3]);
    }

    [Fact]
    public void A_command_line_that_never_answers_is_settled_from_the_records_it_kept()
    {
        _answer = args => args[2] switch
        {
            "vrr-set" => (-1, ""),                                    // died after its records
            "changes" => (0, $"{LimitId}  Written"),                    // only the first half was recorded
            _ => (0, $"Change {args[3]}: NotWritten."),
        };

        var e = Assert.Throws<GpuWriteException>(() => GpuCommandLineRunner.SetNvidiaSet(TheSet));

        Assert.True(e.NothingLeft);
        Assert.DoesNotContain(_asked, a => a.Contains(VsyncId) && a[2] == "undo"); // no record, nothing to settle
        Assert.Contains(_asked, a => a[2] == "undo" && a[3] == LimitId);
    }
}