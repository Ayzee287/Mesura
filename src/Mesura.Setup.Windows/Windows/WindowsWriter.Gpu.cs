using Mesura.Core.GpuControl;
using Mesura.Core.Windows;
using Mesura.Setup.Windows.Gpu;

namespace Mesura.Setup.Windows.Windows;

public sealed partial class WindowsWriter
{
    /// <summary>The AMD writer the GPU switches go through in this process; set in tests with one over a fake driver. Without it the command line itself writes directly and every other host (the window) asks the command line.</summary>
    internal Func<AmdGpuChanger>? GpuChanger { get; init; }

    private bool WritesInProcess => GpuChanger is not null || Mesura.Platform.Windows.Gpu.AmdCommandLine.IsCommandLine;

    private AmdGpuChanger Changer() => GpuChanger?.Invoke() ?? new AmdGpuChanger(GpuRecords?.Invoke() ?? new SetupStore());

    /// <summary>1.0 F3 (F3-05): where the GPU writers' records are read; set in tests that take the window's route (no <see cref="GpuChanger"/>) over a temporary history. Production: the data folder.</summary>
    internal Func<SetupStore>? GpuRecords { get; init; }

    /// <summary>
    /// Turns the original AMD Anti-Lag on or off through <see cref="AmdGpuChanger"/>, which has proven the four steps on a real RX 9070 XT (record first, write, an independent session reads it,
    /// rollback), keeping its record under the engine's <paramref name="changeId"/> (1.0 P2: the engine journaled it before this call). Anything but a confirmed result throws a
    /// <see cref="GpuWriteException"/>, after putting back whatever the driver may have changed, saying whether anything remains.
    /// </summary>
    public GpuWriteResult SetGpuFeature(string vendor, string feature, int gpuIndex, bool enabled, string changeId)
    {
        if (!GpuSetting.IsAllowed(vendor, feature))
        {
            throw new ArgumentException($"'{vendor} {feature}' is not a GPU switch Mesura writes.", nameof(feature));
        }

        if (!GpuChangeId.IsValid(changeId))
        {
            throw new ArgumentException($"'{changeId}' is not a GPU change id.", nameof(changeId));
        }

        if (!WritesInProcess)
        {
            // The window never calls AMD's library in its own process: the command line writes and the change is read back and undone through it (GpuCommandLineRunner).
            return GpuCommandLineRunner.SetAntiLag(gpuIndex, enabled, changeId);
        }

        var changer = Changer();
        var outcome = changer.Apply(new AmdChange(Mesura.Core.GpuControl.GpuFeature.AntiLag, gpuIndex, null, enabled), changeId);
        if (outcome.Status == GpuChangeStatus.Applied && outcome.Record is { } record)
        {
            return new GpuWriteResult(record.Id, outcome.Message);
        }

        // No record, or a refusal before the write: nothing was touched. A record that was written is put back from itself; only a put-back a new session confirmed leaves nothing.
        var nothingLeft = outcome.Record is null || outcome.Status == GpuChangeStatus.NotWritten;
        var putBack = string.Empty;
        if (!nothingLeft)
        {
            var undo = changer.Revert(outcome.Record!.Id, apply: true);
            nothingLeft = undo.Status is GpuChangeStatus.Reverted or GpuChangeStatus.NotWritten;
            putBack = nothingLeft ? " What the driver changed was put back." : $" Putting it back did not finish ({undo.Message}); mesura gpu amd undo {outcome.Record.Id} --apply tries again.";
        }

        throw new GpuWriteException($"{outcome.Message}{putBack}", nothingLeft);
    }

    /// <summary>The NVIDIA writer used in this process; set in tests with one over a fake NVAPI.</summary>
    internal Func<NvidiaDrsWriter>? DrsWriter { get; init; }

    private bool NvidiaInProcess => DrsWriter is not null || Mesura.Platform.Windows.Gpu.AmdCommandLine.IsCommandLine;

    private NvidiaDrsWriter Drs() => DrsWriter?.Invoke() ?? new NvidiaDrsWriter(new SetupStore());

    /// <summary>
    /// 1.0 P6: one GPU setting with a value, through the P3 NVIDIA writer (the Base Profile; V-Sync only inside the variable-refresh set, which the writer checks again itself) or the P4 AMD writer
    /// (the frame rate target, SAM, FreeSync), keeping its record under the engine's <paramref name="changeId"/>. In the window it goes through the command line, as Anti-Lag does. Anything but a
    /// confirmed result throws a <see cref="GpuWriteException"/> after putting back what the record says.
    /// </summary>
    public GpuWriteResult SetGpuValue(GpuWriteRequest request, string changeId)
    {
        ArgumentNullException.ThrowIfNull(request);
        var setting = GpuSetting.Allowed.FirstOrDefault(a => a.Vendor.Equals(request.Vendor, StringComparison.OrdinalIgnoreCase) && a.Feature.Equals(request.Feature, StringComparison.OrdinalIgnoreCase) && !a.IsAntiLag);
        if (setting is null)
        {
            throw new ArgumentException($"'{request.Vendor} {request.Feature}' is not a GPU setting this path writes.", nameof(request));
        }

        if (!GpuChangeId.IsValid(changeId) || !changeId.EndsWith("-gpu-" + Mesura.Core.Windows.WindowsConfigurator.IdWord(setting), StringComparison.Ordinal))
        {
            throw new ArgumentException($"'{changeId}' is not a change id of {setting.Target}.", nameof(changeId));
        }

        if (setting.IsNvidia)
        {
            if (!NvidiaInProcess)
            {
                return GpuCommandLineRunner.SetValue(request, changeId);
            }

            var definition = DrsSettings.ByKey(request.Feature)!;
            var drs = Drs();
            var applied = drs.Apply(new NvidiaChange(definition, request.Value ?? throw new ArgumentException("An NVIDIA setting needs its value.", nameof(request)), request.VrrRefreshHz), changeId);
            if (applied.Status == GpuChangeStatus.Applied && applied.Record is { } kept)
            {
                return new GpuWriteResult(kept.Id, applied.Message);
            }

            // The NVIDIA writer puts back what it changed itself when the result isn't confirmed; only a record that says so (or none) leaves nothing.
            var nvidiaNothingLeft = applied.Record is null || applied.Record.Status is GpuChangeStatus.NotWritten or GpuChangeStatus.Reverted
                || (applied.Status == GpuChangeStatus.NotConfirmed && applied.Record.Status != GpuChangeStatus.RevertIncomplete)
                || applied.Record.Status == GpuChangeStatus.Failed;
            throw new GpuWriteException(applied.Message, nvidiaNothingLeft);
        }

        if (!WritesInProcess)
        {
            return GpuCommandLineRunner.SetValue(request, changeId);
        }

        var feature = request.Feature.ToLowerInvariant() switch
        {
            GpuSetting.FrameRateTarget => Mesura.Core.GpuControl.GpuFeature.FrameRateTarget,
            GpuSetting.SmartAccessMemory => Mesura.Core.GpuControl.GpuFeature.SmartAccessMemory,
            _ => Mesura.Core.GpuControl.GpuFeature.FreeSync,
        };
        var changer = Changer();
        var outcome = changer.Apply(new AmdChange(feature, request.GpuIndex, request.DisplayIndex, request.Enabled, feature == Mesura.Core.GpuControl.GpuFeature.FrameRateTarget ? (int?)request.Value : null), changeId);
        if (outcome.Status == GpuChangeStatus.Applied && outcome.Record is { } record)
        {
            return new GpuWriteResult(record.Id, outcome.Message);
        }

        if (outcome.Status == GpuChangeStatus.RestartNeeded && outcome.Record is { } pending)
        {
            // SAM: the driver took it and needs a restart (ADLX_RESET_NEEDED). Kept with its record and undo; the engine reports a restart needed, not "in effect".
            return new GpuWriteResult(pending.Id, outcome.Message, RestartNeeded: true);
        }

        var nothingLeft = outcome.Record is null || outcome.Status == GpuChangeStatus.NotWritten;
        var putBack = string.Empty;
        if (!nothingLeft)
        {
            var undo = changer.Revert(outcome.Record!.Id, apply: true);
            nothingLeft = undo.Status is GpuChangeStatus.Reverted or GpuChangeStatus.NotWritten;
            putBack = nothingLeft ? " What the driver changed was put back." : $" Putting it back did not finish ({undo.Message}); mesura gpu amd undo {outcome.Record.Id} --apply tries again.";
        }

        throw new GpuWriteException($"{outcome.Message}{putBack}", nothingLeft);
    }

    /// <summary>
    /// 1.0 P7: NVIDIA's variable-refresh set as one transaction (<see cref="NvidiaDrsWriter.ApplySet"/>): one DRS session, one save, each half recorded first under the engine's id. In the window it
    /// goes through the command line (<c>gpu nvidia vrr-set</c>), as every NVIDIA write does.
    /// </summary>
    public void SetGpuSet(IReadOnlyList<(GpuWriteRequest Request, string ChangeId)> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count is < 1 or > 2 || items.Any(i => !i.Request.Vendor.Equals(GpuSetting.Nvidia, StringComparison.OrdinalIgnoreCase)
            || i.Request.Feature is not ("frame-limit" or "vsync") || i.Request.Value is null || i.Request.VrrRefreshHz is null
            || !GpuChangeId.IsValid(i.ChangeId) || !i.ChangeId.EndsWith("-gpu-nvidia", StringComparison.Ordinal)))
        {
            throw new ArgumentException("Only NVIDIA's variable-refresh set (the frame limit and V-Sync, with NVIDIA change ids) is written as a set.", nameof(items));
        }

        if (!NvidiaInProcess)
        {
            GpuCommandLineRunner.SetNvidiaSet(items);
            return;
        }

        var outcome = Drs().ApplySet([.. items.Select(i => (new NvidiaChange(DrsSettings.ByKey(i.Request.Feature)!, i.Request.Value!.Value, i.Request.VrrRefreshHz), i.ChangeId))]);
        if (outcome.Status == GpuChangeStatus.Applied)
        {
            return;
        }

        // Nothing remains when nothing was recorded, or every record says it wrote nothing or was put back; an unfinished put-back leaves something, which the engine's undo retries.
        var nothingLeft = outcome.Status != GpuChangeStatus.RevertIncomplete
            && outcome.Records.All(r => r.Status is GpuChangeStatus.NotWritten or GpuChangeStatus.Failed or GpuChangeStatus.NotConfirmed or GpuChangeStatus.Reverted);
        throw new GpuWriteException(outcome.Message, nothingLeft);
    }

    public void UndoGpuChange(string changeId)
    {
        if (changeId.EndsWith("-gpu-nvidia", StringComparison.Ordinal))
        {
            // 1.0 P6: an NVIDIA change goes back through NVIDIA's writer, which validates its record before NVAPI is loaded (P3 V-1).
            if (!NvidiaInProcess)
            {
                GpuCommandLineRunner.UndoChange(changeId);
                return;
            }

            var reverted = Drs().Revert(changeId, apply: true);
            if (reverted.Status is not (GpuChangeStatus.Reverted or GpuChangeStatus.NotWritten))
            {
                throw new InvalidOperationException($"The NVIDIA change {changeId} was not put back: {reverted.Message}");
            }

            return;
        }

        if (!WritesInProcess)
        {
            GpuCommandLineRunner.UndoChange(changeId);
            return;
        }

        var outcome = Changer().Revert(changeId, apply: true);
        if (outcome.Status is not (GpuChangeStatus.Reverted or GpuChangeStatus.NotWritten))
        {
            throw new InvalidOperationException($"The GPU change {changeId} was not put back: {outcome.Message}");
        }
    }

    /// <summary>
    /// 1.0 F3 (F3-05): whether the AMD writer's record of this change is still open for undo, read from the record file only (no driver library is loaded, in any process). An NVIDIA id, a missing or
    /// unreadable record, or one that isn't this change's, can't tell (<c>null</c>): the undo then goes to the writer, which checks the record itself before it touches the driver.
    /// </summary>
    public bool? GpuChangeOpen(string changeId) =>
        changeId.EndsWith("-gpu-nvidia", StringComparison.Ordinal) || !GpuChangeId.IsValid(changeId) ? null : Changer().RecordOpen(changeId);
}
