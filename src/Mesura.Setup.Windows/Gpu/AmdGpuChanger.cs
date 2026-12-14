using System.Globalization;
using Mesura.Core.GpuControl;
using Mesura.Platform.Windows.Gpu;
using Mesura.Platform.Windows.Gpu.Adlx;

namespace Mesura.Setup.Windows.Gpu;

/// <summary>One requested change: which switch, on which GPU (and display, for FreeSync), to on or off, and (frame rate target only, 1.0 P4) the target in frames per second.</summary>
public sealed record AmdChange(GpuFeature Feature, int GpuIndex, int? DisplayIndex, bool Enable, int? Fps = null);

/// <summary>How a request ended, in words, with the preview it was based on and the record that was kept.</summary>
public sealed record AmdChangeOutcome(GpuChangeStatus Status, string Message, GpuChangePreview? Preview, GpuChangeRecord? Record);

/// <summary>
/// Changes AMD GPU switches through ADLX (0.6): Anti-Lag (the original, level 0), SmartAccess Memory and FreeSync on one display. This is the only place Mesura calls an ADLX setter; ADLX is
/// read in Platform, which has no write call. Every change has the same four steps:
/// <list type="number">
/// <item><b>Preview</b>: fresh readings, what would be written and what the driver does beside it, and what blocks it. Nothing is written.</item>
/// <item><b>Record first</b>: the state from before, kept on disk, then the write.</item>
/// <item><b>Independent read-back</b>: ADLX is closed and opened again and the switch is read by the new session; "applied" is said only when that reading shows the requested state. A driver that answers
/// success but leaves the state alone is "not confirmed".</item>
/// <item><b>Rollback</b>: from the record, the target and everything the driver changed beside it (Chill, Boost and, since 1.0 F3, the frame rate target with its value and Enhanced Sync) go
/// back, and a new session reads them again.</item>
/// </list>
/// Anti-Lag Next (level 1) and Anti-Lag+ are never enabled or selected: a request that finds level 1 is refused, and no level setter exists in this class. The command line runs it only with <c>--apply</c>. Since 0.6.0 the profile engine reaches it, for the original Anti-Lag only,
/// through <c>WindowsWriter</c> (in the command line directly; from the window through <c>GpuCommandLineRunner</c>, so a crash inside AMD's library never ends the window).
/// </summary>
public sealed class AmdGpuChanger
{
    // Slots of the setters in the C interface structs of ADLX 1.5 and 2.0; tools\check-adlx-abi.ps1 checks them together with the readers' slots.
    private const int SetEnabledSlot = 5;
    private const int ChillSetEnabledSlot = 8;
    private const int BoostSetEnabledSlot = 7;

    // IADLX3DFrameRateTargetControl (1.0 P4, I3DSettings.h): GetFPSRange 5, GetFPS 6, SetEnabled 7, SetFPS 8. IADLX3DEnhancedSync: SetEnabled 5 (used only to put it back).
    private const int FrtcRangeSlot = 5;
    private const int FrtcFpsSlot = 6;
    private const int FrtcSetEnabledSlot = 7;
    private const int FrtcSetFpsSlot = 8;
    private const int EnhancedSyncSetEnabledSlot = 5;

    private readonly SetupStore _store;
    private readonly Func<AdlxEntryPoints?> _entry;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<GpuRoleAssessment>? _roles;
    private readonly Func<GpuFeature, bool>? _heldBack;

    /// <summary>
    /// The production writer. F5-02 (owner decision D1): every write it is asked for is checked against the AMD hold-back (<see cref="GraphicsValidation.AmdWriteHeldBack"/>) before ADLX is loaded or a
    /// record is kept, whichever route asked for it (the command line, the profile engine in the command line). Undo is never held back.
    /// </summary>
    public AmdGpuChanger(SetupStore store)
        : this(store, static () => AdlxEntryPoints.LoadSystemLibrary(out _), null, GpuRoleReader.Read, GraphicsValidation.AmdWriteHeldBack)
    {
    }

    /// <param name="roles">
    /// The PC's GPU roles (1.0 P4): a write is made only to the GPU games run on, recognised by its PCI identity in the very session that writes. Production always passes
    /// <see cref="GpuRoleReader.Read"/>; <c>null</c> (no role check) is for the 0.6 tests of the writer's own steps only.
    /// </param>
    /// <param name="heldBack">
    /// F5-02: which writes are held back now. Production always passes <see cref="GraphicsValidation.AmdWriteHeldBack"/>; <c>null</c> (no hold-back check) is for the tests of the writer's own steps
    /// against a fake driver only, as <paramref name="roles"/> is.
    /// </param>
    internal AmdGpuChanger(SetupStore store, Func<AdlxEntryPoints?> entry, Func<DateTimeOffset>? now, Func<GpuRoleAssessment>? roles = null, Func<GpuFeature, bool>? heldBack = null)
    {
        _store = store;
        _entry = entry;
        _now = now ?? (static () => DateTimeOffset.UtcNow);
        _roles = roles;
        _heldBack = heldBack;
    }

    /// <summary>The refusal of a held-back write (F5-02, D1): nothing loaded, nothing recorded, nothing written.</summary>
    internal static string HeldBackMessage(GpuFeature feature) =>
        $"Writing {feature} is held back in this build until it is validated on a real Radeon (OD-5, owner decision D1); nothing was changed. Reading and the undo of a change made earlier are not held back.";

    /// <summary>
    /// 1.0 F3 (F3-05): whether this writer's record of a change is still open for undo: <c>false</c> once it says Reverted or NotWritten, <c>true</c> for any other status, <c>null</c> when there is no
    /// readable record that this writer could have made under that id. Reads the record file only; ADLX is not loaded.
    /// </summary>
    public bool? RecordOpen(string recordId)
    {
        var record = _store.ReadGpuChange(recordId) is { } json ? GpuChangeRecord.FromJson(json) : null;
        if (record is null || Untrustworthy(record, recordId) is not null)
        {
            return null;
        }

        return record.Status is not (GpuChangeStatus.Reverted or GpuChangeStatus.NotWritten);
    }

    // ---- preview ---------------------------------------------------------------------------------------------------------------------------------------------

    public AmdChangeOutcome Preview(AmdChange change)
    {
        var entry = _entry();
        if (entry is null)
        {
            return new(GpuChangeStatus.Failed, "ADLX is not available on this PC (no AMD driver with ADLX).", null, null);
        }

        using var session = AdlxSession.TryOpen(entry, out var failure, out var result);
        if (session is null)
        {
            return new(GpuChangeStatus.Failed, $"ADLX would not start ({failure}, {result}).", null, null);
        }

        using var context = Context.Open(session, change.GpuIndex, null, change.DisplayIndex, change.Feature == GpuFeature.FreeSync, out var error);
        if (context is null)
        {
            return new(GpuChangeStatus.Failed, error ?? "The GPU could not be opened.", null, null);
        }

        var preview = BuildPreview(context, change, TargetProblem(context, change));
        return new(GpuChangeStatus.NotWritten, preview.CanApply ? preview.Plan : preview.Blockers.Count > 0 ? string.Join(" ", preview.Blockers) : "Already in that state; nothing to change.", preview, null);
    }

    /// <summary>
    /// Whether the GPU just opened is the one to change (1.0 P4, research 05 and 03-D.5): games run on it according to Windows (P1 roles), it is that adapter by PCI identity read from this
    /// very session, and, for FreeSync, the display is driven by it. Anything else, or anything that can't be established, blocks the write. <c>null</c> when the write may go ahead.
    /// </summary>
    private string? TargetProblem(Context context, AmdChange change)
    {
        if (_roles is null)
        {
            return null;
        }

        var roles = _roles();
        if (roles.Gaming is not { } gaming)
        {
            return $"Not changed: Mesura couldn't establish which graphics adapter games run on ({roles.Explanation}).";
        }

        if (gaming.Adapter.VendorId != GpuRoles.AmdVendorId)
        {
            return $"Not for this PC: games here run on {gaming.Adapter.Name ?? gaming.Adapter.PciIdentity ?? "another adapter"}, not on a Radeon GPU.";
        }

        var identity = AmdGpuIdentity.Of(context.VendorId, context.DeviceId, context.RevisionId, context.PnpString, out var unreadable);
        if (!AmdGpuIdentity.Matches(identity, gaming.Adapter))
        {
            return $"Not changed: {context.GpuName} ({identity?.ToString() ?? unreadable}) is not established as {gaming.Adapter.Name ?? "the adapter"} games run on ({gaming.Adapter.PciIdentity ?? "identity unread"}).";
        }

        if (context.ListedIdentities.Count(other => AmdGpuIdentity.Matches(other, gaming.Adapter)) > 1)
        {
            return $"Not changed: the AMD driver lists more than one GPU with the identity of {gaming.Adapter.Name ?? "the adapter"} games run on ({gaming.Adapter.PciIdentity}), so Mesura can't tell which one it is.";
        }

        if (change.Feature == GpuFeature.FreeSync && context.Display is not null && (context.DisplayGpuId is not { } owner || context.GpuId is not { } id || owner != id))
        {
            return "Not changed: that display is not driven by the GPU games run on (or the driver didn't say which GPU drives it).";
        }

        return null;
    }

    private static GpuChangePreview BuildPreview(Context context, AmdChange change, string? targetProblem)
    {
        var target = ReadTarget(context, change.Feature);
        var related = ReadRelated(context, change.Feature);
        var blockers = new List<string>();
        var effects = new List<string>();
        if (targetProblem is not null)
        {
            blockers.Add(targetProblem);
        }

        var name = Name(change.Feature);

        if (change.Feature == GpuFeature.FreeSync && context.Display is null)
        {
            blockers.Add("There is no display with that index.");
        }
        else if (target.Supported is not true)
        {
            blockers.Add(target.Supported is false
                ? $"The driver says {name} is not supported here." + (change.Feature == GpuFeature.FreeSync ? " The monitor may have Adaptive-Sync switched off in its own menu or not offer it; Mesura cannot change that." : change.Feature == GpuFeature.SmartAccessMemory ? " It also needs Above 4G Decoding and Re-Size BAR in the BIOS, which Mesura never changes." : string.Empty)
                : $"The driver does not offer {name} ({target.Note ?? "no answer"}).");
        }
        else if (target.Enabled is null)
        {
            blockers.Add($"The state of {name} could not be read ({target.Note ?? "no answer"}); nothing is written on a guess.");
        }

        if (change.Feature == GpuFeature.AntiLag && target.Supported is true && change.Enable)
        {
            if (target.Level is 1)
            {
                blockers.Add("Anti-Lag Next is the selected level; Mesura never enables or changes it.");
            }
            else if (target.Level is not null and not 0)
            {
                blockers.Add($"Anti-Lag reports an unknown level ({target.Level}); only the original (level 0) is ever enabled.");
            }
            else if (target.Level is null && target.Note is { } note && note.Contains("level:", StringComparison.Ordinal))
            {
                blockers.Add("The Anti-Lag level could not be read; nothing is written until it is known to be the original (0).");
            }

            if (related.TryGetValue("Chill", out var chill) && chill.Enabled is true)
            {
                effects.Add("Radeon Chill is on: the driver turns it off while Anti-Lag is on. Mesura records its state and puts it back on undo.");
            }

            if (related.TryGetValue("Boost", out var boost) && boost.Enabled is true)
            {
                effects.Add("Radeon Boost is on: the driver may change it too (it depends on Chill). Recorded and put back on undo.");
            }

            // 1.0 F3 (F3-01, research 12 §4.3, 03-D.5): whether the driver turns these off beside Anti-Lag is not known for every driver (R14), so their state is recorded before the write.
            if (related.TryGetValue(FrameRateTargetMember, out var frtc) && frtc.Enabled is true)
            {
                effects.Add(string.Create(CultureInfo.InvariantCulture, $"The frame rate target is on{(frtc.Value is { } fps ? $" at {fps} FPS" : string.Empty)}: if the driver turns it off or changes it when Anti-Lag goes on, Mesura has recorded it and puts it back on undo."));
            }

            if (related.TryGetValue("EnhancedSync", out var enhanced) && enhanced.Enabled is true)
            {
                effects.Add("Enhanced Sync is on: if the driver turns it off when Anti-Lag goes on, Mesura has recorded it and puts it back on undo.");
            }
        }

        if (change.Feature == GpuFeature.SmartAccessMemory && change.Enable)
        {
            effects.Add("The driver may need a restart before SmartAccess Memory is in effect; until then the read-back will not call it applied. The BIOS is not touched.");
        }

        if (change.Feature == GpuFeature.FrameRateTarget && target.Supported is true && change.Enable)
        {
            // 1.0 P4: the frame-rate target needs a value inside the driver's own range; policy 11 (OD-3) words what a manual limit means.
            var range = FrtcRange(context);
            if (change.Fps is not { } fps)
            {
                blockers.Add("A frame-rate target needs a value: give --fps N.");
            }
            else if (range is not { } r)
            {
                blockers.Add("The driver didn't give the frame-rate target's range, so no value is written on a guess.");
            }
            else if (fps < r.Min || fps > r.Max || (r.Step > 1 && (fps - r.Min) % r.Step != 0))
            {
                blockers.Add(string.Create(CultureInfo.InvariantCulture, $"{fps} is outside the driver's range for the frame-rate target ({r.Min}..{r.Max}, step {r.Step})."));
            }

            effects.Add("A frame-rate limit below the refresh rate without variable refresh (FreeSync active) repeats frames on a fixed-refresh display. Policy 11 sets it only in Maximum, with FreeSync active on the one display; this manual setting does not check that.");
            if (related.TryGetValue("AntiLag", out var antiLag) && antiLag.Enabled is true)
            {
                effects.Add("Anti-Lag is on. If the driver turns it off when the frame-rate target goes on, the frame-rate target is put back and Anti-Lag stays on.");
            }
        }

        // 1.0 F0 (F0-04): how far this setting's write is validated, worded from GraphicsValidation (the one source), never from a sentence of its own. 1.0 F3 (F3-03): the command line's own entry
        // for SmartAccess Memory and FreeSync, released before 1.0 and changed since.
        var setting = change.Feature switch
        {
            GpuFeature.AntiLag => Mesura.Core.Windows.GpuSetting.AntiLag,
            GpuFeature.SmartAccessMemory => Mesura.Core.Windows.GpuSetting.SmartAccessMemory,
            GpuFeature.FreeSync => Mesura.Core.Windows.GpuSetting.FreeSync,
            GpuFeature.FrameRateTarget => Mesura.Core.Windows.GpuSetting.FrameRateTarget,
            _ => null,
        };
        if (setting is not null && GraphicsValidation.ForCommandLine(Mesura.Core.Windows.GpuSetting.Amd, setting) is { } validation)
        {
            effects.Add(GraphicsValidation.Sentence(validation));
        }

        var already = blockers.Count == 0 && target.Enabled == change.Enable && (change.Feature != GpuFeature.FrameRateTarget || !change.Enable || target.Value == change.Fps);
        var plan = $"Turn {name} {(change.Enable ? "on" : "off")}{(change.Feature == GpuFeature.FrameRateTarget && change.Enable ? $" at {change.Fps} FPS" : string.Empty)} on {context.GpuName}{(context.DisplayName is { } d ? $", display '{d}'" : string.Empty)} (now {(target.Enabled is { } e ? e ? "on" : "off" : "unknown")}). "
            + "The state is recorded first, written, then read again by a new ADLX session.";
        return new(change.Feature, context.GpuName, context.DisplayName, change.Enable, target, related, plan, effects, blockers, already);
    }

    // ---- apply -----------------------------------------------------------------------------------------------------------------------------------------------

    /// <param name="recordId">
    /// The id the record is kept under (1.0 P2: the profile engine makes it before the write and has it in its journal already); <c>null</c> makes one here, as before 1.0 (the command line's own
    /// <c>gpu amd set</c>). An id that isn't a GPU change id for this switch, or one a record already has, is refused before anything is written: a record is never overwritten.
    /// </param>
    public AmdChangeOutcome Apply(AmdChange change, string? recordId = null)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (_heldBack?.Invoke(change.Feature) == true)
        {
            return new(GpuChangeStatus.NotWritten, HeldBackMessage(change.Feature), null, null);
        }

        var expectedSuffix = "-gpu-" + change.Feature.ToString().ToLowerInvariant();
        if (recordId is not null && (!Mesura.Core.Windows.GpuChangeId.IsValid(recordId) || !recordId.EndsWith(expectedSuffix, StringComparison.Ordinal)))
        {
            return new(GpuChangeStatus.Failed, $"'{recordId}' is not a change id for {change.Feature}; nothing was written.", null, null);
        }

        if (recordId is not null && _store.ReadGpuChange(recordId) is not null)
        {
            return new(GpuChangeStatus.Failed, $"A GPU change {recordId} is already recorded; nothing was written (a record is never overwritten).", null, null);
        }

        var entry = _entry();
        if (entry is null)
        {
            return new(GpuChangeStatus.Failed, "ADLX is not available on this PC (no AMD driver with ADLX).", null, null);
        }

        GpuChangePreview preview;
        GpuChangeRecord record;
        AdlxResult written;
        using (var session = AdlxSession.TryOpen(entry, out var failure, out var result))
        {
            if (session is null)
            {
                return new(GpuChangeStatus.Failed, $"ADLX would not start ({failure}, {result}).", null, null);
            }

            using var context = Context.Open(session, change.GpuIndex, null, change.DisplayIndex, change.Feature == GpuFeature.FreeSync, out var error);
            if (context is null)
            {
                return new(GpuChangeStatus.Failed, error ?? "The GPU could not be opened.", null, null);
            }

            preview = BuildPreview(context, change, TargetProblem(context, change));
            if (!preview.CanApply)
            {
                return new(GpuChangeStatus.NotWritten, preview.Blockers.Count > 0 ? string.Join(" ", preview.Blockers) : "Already in that state; nothing was written.", preview, null);
            }

            var id = recordId ?? $"{_now():yyyyMMdd'T'HHmmssfff'Z'}-gpu-{change.Feature.ToString().ToLowerInvariant()}";
            record = new GpuChangeRecord(id, _now(), "AMD", change.Feature, context.GpuName, context.GpuId, context.DisplayName, change.DisplayIndex, change.Enable, preview.Current, preview.Related,
                GpuChangeStatus.Written, "Recorded before the write.", null, null, change.Feature == GpuFeature.FrameRateTarget && change.Enable ? change.Fps : null);
            _store.WriteGpuChange(id, record.ToJson());   // before the driver is touched

            var toggle = TargetToggle(context, change.Feature);
            if (toggle.Value is null)
            {
                return Finish(record with { Status = GpuChangeStatus.Failed, Detail = $"The switch could not be obtained for writing: {toggle.Result}." }, preview);
            }

            using (toggle.Value)
            {
                if (change.Feature == GpuFeature.FrameRateTarget)
                {
                    // The value first, then on (or only off): a refused value leaves the switch as it was. A write that stops between the two is put back from the record below.
                    written = change.Enable ? SetInt(toggle.Value, FrtcSetFpsSlot, change.Fps!.Value) : AdlxResult.Ok;
                    if (written is AdlxResult.Ok or AdlxResult.AlreadyEnabled)
                    {
                        written = SetEnabled(toggle.Value, FrtcSetEnabledSlot, change.Enable);
                    }
                }
                else
                {
                    written = SetEnabled(toggle.Value, SetEnabledSlot, change.Enable);
                }
            }
        }

        // The independent reading: a new session.
        var (after, relatedAfter, readProblem) = ReadFresh(record);
        var status = Classify(written, after, record, change);
        var detail = $"The driver answered {written} to the write. " + (readProblem ?? $"A new session reads {Describe(after)}.");
        var kept = record with { Status = status, Detail = detail, After = after, RelatedAfter = relatedAfter };
        _store.WriteGpuChange(record.Id, kept.ToJson());

        if (change.Feature == GpuFeature.FrameRateTarget)
        {
            return FinishFrameRateTarget(change, preview, kept, status, written, relatedAfter);
        }

        // A change that did not take must not leave what the driver changed beside it (Chill) altered: put that back.
        if (status is GpuChangeStatus.Failed or GpuChangeStatus.NotConfirmed && relatedAfter is not null && RelatedDiffers(record.RelatedBefore, relatedAfter))
        {
            var restored = RestoreRelated(kept);
            kept = kept with { Detail = kept.Detail + " " + restored };
            _store.WriteGpuChange(record.Id, kept.ToJson());
        }

        return new(status, StatusWords(status, change, written), preview, kept);
    }

    /// <summary>
    /// The end of a frame-rate target write (1.0 P4). Two setter calls can leave half a change, so anything but a confirmed result is put back whole from the record (value, switch and the 3D group).
    /// A confirmed result that cost Anti-Lag is put back too: policy 11 §5 and R14, Anti-Lag has priority because it is already released.
    /// </summary>
    private AmdChangeOutcome FinishFrameRateTarget(AmdChange change, GpuChangePreview preview, GpuChangeRecord kept, GpuChangeStatus status, AdlxResult written,
        IReadOnlyDictionary<string, GpuFeatureState>? relatedAfter)
    {
        var lostAntiLag = status == GpuChangeStatus.Applied && change.Enable && kept.RelatedBefore.TryGetValue("AntiLag", out var antiLagBefore) && antiLagBefore.Enabled is true
            && relatedAfter is not null && relatedAfter.TryGetValue("AntiLag", out var antiLagAfter) && antiLagAfter.Enabled is false;
        if (status == GpuChangeStatus.Applied && !lostAntiLag)
        {
            return new(status, StatusWords(status, change, written), preview, kept);
        }

        var undo = Revert(kept.Id, apply: true);
        var why = lostAntiLag
            ? "The driver turned Anti-Lag off when the frame-rate target went on (they exclude each other on this driver), so the frame-rate target was put back and Anti-Lag stays on."
            : StatusWords(status, change, written);
        var final = (undo.Record ?? kept) with { Detail = $"{why} {undo.Message}" };
        var ended = lostAntiLag ? GpuChangeStatus.Failed : status;
        final = final with { Status = undo.Status == GpuChangeStatus.Reverted ? (lostAntiLag ? GpuChangeStatus.Reverted : final.Status) : GpuChangeStatus.RevertIncomplete };
        _store.WriteGpuChange(kept.Id, final.ToJson());
        return new(undo.Status == GpuChangeStatus.Reverted ? ended : GpuChangeStatus.RevertIncomplete, $"{why} {undo.Message}", preview, final);
    }

    /// <summary>Why a record can't drive an undo, or <c>null</c> when it can (checked before ADLX is loaded).</summary>
    private static string? Untrustworthy(GpuChangeRecord record, string recordId)
    {
        if (!string.Equals(record.Id, recordId, StringComparison.Ordinal))
        {
            return "its id differs from its file";
        }

        if (!Enum.IsDefined(record.Feature) || !Enum.IsDefined(record.Status) || record.Before is null)
        {
            return "it names a switch or a status that doesn't exist";
        }

        if (!Mesura.Core.Windows.GpuChangeId.IsValid(record.Id) || !record.Id.EndsWith("-gpu-" + record.Feature.ToString().ToLowerInvariant(), StringComparison.Ordinal))
        {
            return "its id is not this switch's change id";
        }

        if (!string.Equals(record.Vendor, "AMD", StringComparison.Ordinal))
        {
            return "it is not an AMD change";
        }

        if (record.Feature != GpuFeature.FrameRateTarget && (record.Before.Value is not null || record.RequestedValue is not null))
        {
            return "only the frame rate target carries a value";
        }

        if (record.Feature == GpuFeature.FrameRateTarget && ((record.Before.Value is { } before && before <= 0) || (record.RequestedValue is { } requested && requested <= 0)))
        {
            return "its frame-rate values are not frame rates";
        }

        return record.Feature == GpuFeature.FreeSync && record.DisplayIndex is null ? "a FreeSync change names no display" : null;
    }

    private AmdChangeOutcome Finish(GpuChangeRecord record, GpuChangePreview preview)
    {
        _store.WriteGpuChange(record.Id, record.ToJson());
        return new(record.Status, record.Detail ?? string.Empty, preview, record);
    }

    private static GpuChangeStatus Classify(AdlxResult written, GpuFeatureState? after, GpuChangeRecord record, AmdChange change)
    {
        if (after is null)
        {
            return GpuChangeStatus.NotConfirmed;
        }

        if (written is not (AdlxResult.Ok or AdlxResult.AlreadyEnabled or AdlxResult.ResetNeeded))
        {
            return GpuChangeStatus.Failed;
        }

        var levelKept = change.Feature != GpuFeature.AntiLag || after.Level == record.Before.Level;
        var valueKept = change.Feature != GpuFeature.FrameRateTarget || !change.Enable || after.Value == change.Fps;
        if (after.Enabled == change.Enable && levelKept && valueKept)
        {
            return GpuChangeStatus.Applied;
        }

        return written == AdlxResult.ResetNeeded ? GpuChangeStatus.RestartNeeded : GpuChangeStatus.NotConfirmed;
    }

    private static string StatusWords(GpuChangeStatus status, AmdChange change, AdlxResult written) => status switch
    {
        GpuChangeStatus.Applied => $"{change.Feature} is {(change.Enable ? "on" : "off")}: a new ADLX session reads it.",
        GpuChangeStatus.RestartNeeded => "The driver took the change but it needs a restart before it is in effect. Not confirmed.",
        GpuChangeStatus.NotConfirmed => $"The driver answered {written} but the independent reading does not show the requested state. Not reported as applied.",
        GpuChangeStatus.Failed => $"The driver refused the change ({written}).",
        _ => status.ToString(),
    };

    // ---- revert ----------------------------------------------------------------------------------------------------------------------------------------------

    public AmdChangeOutcome Revert(string recordId, bool apply)
    {
        var record = _store.ReadGpuChange(recordId) is { } json ? GpuChangeRecord.FromJson(json) : null;
        if (record is null)
        {
            return new(GpuChangeStatus.Failed, $"No readable GPU change '{recordId}'.", null, null);
        }

        // 1.0 P4 (and the P3 audit's rule, V-1): a record is a file in the user's folder and an undo may run elevated, so it must be one this writer could have made before the driver is
        // touched: its own id for its own switch, AMD, a defined switch and status, and a frame-rate value only for the frame rate target. A refused record is left as it is.
        if (Untrustworthy(record, recordId) is { } untrusted)
        {
            return new(GpuChangeStatus.Failed, $"The GPU change '{recordId}' is not one Mesura can stand behind ({untrusted}); nothing was changed and the record is left as it is.", null, null);
        }

        if (record.Status is GpuChangeStatus.Reverted or GpuChangeStatus.NotWritten)
        {
            return new(record.Status, $"Nothing to undo: that change is {record.Status}.", null, record);
        }

        var entry = _entry();
        if (entry is null)
        {
            return new(GpuChangeStatus.Failed, "ADLX is not available on this PC (no AMD driver with ADLX).", null, record);
        }

        var pending = false;
        AdlxResult? withdrawn = null;
        using (var session = AdlxSession.TryOpen(entry, out var failure, out var result))
        {
            if (session is null)
            {
                return new(GpuChangeStatus.Failed, $"ADLX would not start ({failure}, {result}).", null, record);
            }

            using var context = Context.Open(session, -1, record.GpuUniqueId, record.DisplayIndex, record.Feature == GpuFeature.FreeSync, out var error, record.DisplayName);
            if (context is null)
            {
                return new(GpuChangeStatus.Failed, error ?? "The GPU of that change was not found.", null, record);
            }

            var now = ReadTarget(context, record.Feature);
            var relatedNow = ReadGroup(context, record.RelatedBefore.Keys);
            var steps = new List<string>();
            var valueBack = record.Feature == GpuFeature.FrameRateTarget && record.Before.Value is { } wasFps && now.Value is { } isFps && wasFps != isFps ? record.Before.Value : null;
            if (valueBack is not null && record.RequestedValue is { } written && now.Value != written)
            {
                // The frame-rate target was set to a third value after Mesura wrote it (Adrenalin, another tool): the later choice stays (06-G.5, as RevertTrust does for Windows).
                return new(GpuChangeStatus.NotWritten, string.Create(CultureInfo.InvariantCulture, $"The frame-rate target was changed after Mesura wrote it (now {now.Value} FPS, Mesura wrote {written}); it is left as it is."), null, record);
            }
            if (valueBack is { } outOfRange && FrtcRange(context) is { } range && (outOfRange < range.Min || outOfRange > range.Max))
            {
                // The value to put back is outside what this driver offers: never written on the strength of a file.
                return new(GpuChangeStatus.Failed, string.Create(CultureInfo.InvariantCulture, $"The frame-rate target to put back ({outOfRange}) is outside the driver's range ({range.Min}..{range.Max}); nothing was changed."), null, record);
            }

            if (valueBack is { } fpsBack)
            {
                steps.Add($"set the frame-rate target back to {fpsBack.ToString(CultureInfo.InvariantCulture)} FPS");
            }

            if (now.Enabled is not null && now.Enabled != record.Before.Enabled && record.Before.Enabled is { } wasOn)
            {
                steps.Add($"turn {record.Feature} {(wasOn ? "on" : "off")}");
            }

            // 1.0 F3 (F3-04, P7 D4): SmartAccess Memory the driver took but applies only at the next restart still reads as before. That is Mesura's change waiting, not one made by
            // someone else: the state from before is written again so the waiting change is withdrawn, and the undo says so.
            pending = PendingRestart(record, now);
            if (pending)
            {
                steps.Add($"withdraw the change that waits for a restart (write {record.Feature} {(record.Before.Enabled == true ? "on" : "off")} again)");
            }

            foreach (var (name, before) in record.RelatedBefore)
            {
                if (relatedNow.TryGetValue(name, out var current) && before.Value is { } wasValue && current.Value is { } isValue && wasValue != isValue)
                {
                    steps.Add(string.Create(CultureInfo.InvariantCulture, $"set {name} back to {wasValue} FPS"));
                }

                if (relatedNow.TryGetValue(name, out current) && before.Enabled is { } was && current.Enabled is { } isNow && was != isNow)
                {
                    steps.Add($"put {name} back {(was ? "on" : "off")}");
                }
            }

            var plan = steps.Count == 0 ? "The state already equals the state from before; nothing to write." : "Would " + string.Join(", then ", steps) + ", and read it again in a new session.";
            if (!apply)
            {
                return new(GpuChangeStatus.NotWritten, plan, null, record);
            }

            if (steps.Count > 0)
            {
                var toggle = TargetToggle(context, record.Feature);
                if (toggle.Value is not null)
                {
                    using (toggle.Value)
                    {
                        if (valueBack is { } fps)
                        {
                            _ = SetInt(toggle.Value, FrtcSetFpsSlot, fps);
                        }

                        if ((pending || (now.Enabled is not null && now.Enabled != record.Before.Enabled)) && record.Before.Enabled is { } on)
                        {
                            withdrawn = SetEnabled(toggle.Value, record.Feature == GpuFeature.FrameRateTarget ? FrtcSetEnabledSlot : SetEnabledSlot, on);
                        }
                    }
                }

                RestoreRelatedIn(context, record.RelatedBefore);
            }
        }

        var (after, relatedAfter, readProblem) = ReadFresh(record);
        var restored = after is not null && after.Enabled == record.Before.Enabled && (record.Feature != GpuFeature.AntiLag || after.Level == record.Before.Level)
            && (record.Feature != GpuFeature.FrameRateTarget || record.Before.Value is null || after.Value == record.Before.Value)
            && relatedAfter is not null && RelatedConfirmed(record.RelatedBefore, relatedAfter);
        // 1.0 F3 (F3-04): a withdrawn change that waited for a restart is put back only if the driver took the withdrawal; what a reading can show is the state from before either way.
        var readsAsBefore = restored;
        restored = restored && (!pending || withdrawn is AdlxResult.Ok or AdlxResult.AlreadyEnabled or AdlxResult.ResetNeeded);
        var status = restored ? GpuChangeStatus.Reverted : GpuChangeStatus.RevertIncomplete;
        var pendingWords = !pending ? string.Empty
            : restored ? " The change was waiting for a restart (the driver still read the state from before); it was withdrawn, so the state from before stays after the restart" + (withdrawn == AdlxResult.ResetNeeded ? ", which the driver says it needs to drop the waiting change." : ".")
            : $" The change was waiting for a restart and the driver did not take its withdrawal ({withdrawn?.ToString() ?? "no answer"}): it may still take effect at the next restart.";
        var kept = record with
        {
            Status = status,
            Detail = (restored ? "Put back; a new session reads the state from before."
                : pending && readsAsBefore ? "Not put back: a new session reads the state from before, but that doesn't show whether the waiting change was withdrawn."
                : "Put back, but a new reading differs from the state before.") + pendingWords + (readProblem is null ? $" Now: {Describe(after)}." : $" {readProblem}"),
            After = after,
            RelatedAfter = relatedAfter,
        };
        _store.WriteGpuChange(record.Id, kept.ToJson());
        return new(status, kept.Detail ?? string.Empty, null, kept);
    }

    // ---- shared ----------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The state in a NEW session: what the driver says now, independent of the session that wrote. The DLL is loaded again for it (<c>_entry()</c>): a session unloads the DLL when it ends, and
    /// initialising ADLX a second time on a DLL that stayed loaded crashed amdadlx64.dll on the real card.
    /// </summary>
    private (GpuFeatureState? Target, IReadOnlyDictionary<string, GpuFeatureState>? Related, string? Problem) ReadFresh(GpuChangeRecord record)
    {
        var entry = _entry();
        if (entry is null)
        {
            return (null, null, "ADLX could not be loaded again for the read-back.");
        }

        using var session = AdlxSession.TryOpen(entry, out var failure, out var result);
        if (session is null)
        {
            return (null, null, $"ADLX would not start again for the read-back ({failure}, {result}).");
        }

        using var context = Context.Open(session, -1, record.GpuUniqueId, record.DisplayIndex, record.Feature == GpuFeature.FreeSync, out var error, record.DisplayName);
        return context is null ? (null, null, $"The read-back could not open the GPU: {error}") : (ReadTarget(context, record.Feature), ReadRelated(context, record.Feature), null);
    }

    private string RestoreRelated(GpuChangeRecord record)
    {
        var names = string.Join(", ", record.RelatedBefore.Keys);
        var entry = _entry();
        if (entry is null)
        {
            return $"The settings beside the switch ({names}) could not be put back (ADLX could not be loaded again).";
        }

        using var session = AdlxSession.TryOpen(entry, out _, out _);
        if (session is null)
        {
            return $"The settings beside the switch ({names}) could not be put back (ADLX would not start).";
        }

        using var context = Context.Open(session, -1, record.GpuUniqueId, record.DisplayIndex, record.Feature == GpuFeature.FreeSync, out _, record.DisplayName);
        if (context is null)
        {
            return $"The settings beside the switch ({names}) could not be put back (the GPU was not found).";
        }

        RestoreRelatedIn(context, record.RelatedBefore);
        return $"What the driver changed beside the switch ({names}) was put back.";
    }

    /// <summary>
    /// Puts the recorded group back, member by member, only where a reading now and the record both give a value and they differ (a confirmed difference; an unread state is never written on a guess).
    /// The group is exactly the record's: Chill and Boost in a 0.6 to 0.9 Anti-Lag record, the frame rate target and Enhanced Sync too since 1.0 F3, and Anti-Lag and Enhanced Sync for the frame rate target
    /// (1.0 P4). The frame rate target's value goes back before its switch, and only inside the driver's range.
    /// </summary>
    private static void RestoreRelatedIn(Context context, IReadOnlyDictionary<string, GpuFeatureState> before)
    {
        var current = ReadGroup(context, before.Keys);
        foreach (var (name, state) in before)
        {
            if (!current.TryGetValue(name, out var now))
            {
                continue;
            }

            if (name == FrameRateTargetMember && state.Value is { } fps && now.Value is { } fpsNow && fps != fpsNow && FrtcRange(context) is { } range && fps >= range.Min && fps <= range.Max
                && context.S3d?.FrameRateTargetControl(context.Gpu) is { Value: { } frtc })
            {
                using (frtc)
                {
                    _ = SetInt(frtc, FrtcSetFpsSlot, fps);
                }
            }

            if (state.Enabled is not { } was || now.Enabled is not { } isNow || was == isNow)
            {
                continue;
            }

            var (found, slot) = name switch
            {
                "Chill" => (context.S3d?.Chill(context.Gpu), ChillSetEnabledSlot),
                "Boost" => (context.S3d?.Boost(context.Gpu), BoostSetEnabledSlot),
                "AntiLag" => (context.S3d?.AntiLag(context.Gpu), SetEnabledSlot),
                "EnhancedSync" => (context.S3d?.EnhancedSync(context.Gpu), EnhancedSyncSetEnabledSlot),
                FrameRateTargetMember => (context.S3d?.FrameRateTargetControl(context.Gpu), FrtcSetEnabledSlot),
                _ => (null, 0),
            };
            if (found?.Value is { } toggle)
            {
                using (toggle)
                {
                    _ = SetEnabled(toggle, slot, was);
                }
            }
        }
    }

    /// <summary>Whether a member of the group differs from its record: its switch, or (the frame rate target) its value, each only where both are known.</summary>
    private static bool RelatedDiffers(IReadOnlyDictionary<string, GpuFeatureState> before, IReadOnlyDictionary<string, GpuFeatureState> after) =>
        before.Any(b => after.TryGetValue(b.Key, out var a)
            && ((b.Value.Enabled is not null && a.Enabled is not null && a.Enabled != b.Value.Enabled) || (b.Value.Value is not null && a.Value is not null && a.Value != b.Value.Value)));

    /// <summary>
    /// 1.0 F3 (F3-01): whether a new reading confirms every member of the group whose state was recorded: its switch (and the frame rate target's value) reads, and reads as recorded. A member
    /// that can't be read now is not confirmed, so an undo is never reported as done on a reading that doesn't show it.
    /// </summary>
    private static bool RelatedConfirmed(IReadOnlyDictionary<string, GpuFeatureState> before, IReadOnlyDictionary<string, GpuFeatureState> after) =>
        before.All(b => (b.Value.Enabled is null || (after.TryGetValue(b.Key, out var a) && a.Enabled == b.Value.Enabled))
            && (b.Value.Value is null || (after.TryGetValue(b.Key, out var v) && v.Value == b.Value.Value)));

    /// <summary>
    /// 1.0 F3 (F3-04): a SmartAccess Memory change the driver took for the next restart (<see cref="GpuChangeStatus.RestartNeeded"/>) whose switch still reads as before: Mesura's change, waiting.
    /// </summary>
    private static bool PendingRestart(GpuChangeRecord record, GpuFeatureState now) =>
        record.Feature == GpuFeature.SmartAccessMemory && record.Status == GpuChangeStatus.RestartNeeded && now.Enabled is not null && now.Enabled == record.Before.Enabled;

    private static string Describe(GpuFeatureState? state) => state is null
        ? "nothing"
        : state.Enabled is { } e ? $"{(e ? "on" : "off")}{(state.Level is { } l ? $", level {l.ToString(CultureInfo.InvariantCulture)}" : string.Empty)}" : "unknown";

    private static string Name(GpuFeature feature) => feature switch
    {
        GpuFeature.AntiLag => "Anti-Lag",
        GpuFeature.SmartAccessMemory => "SmartAccess Memory",
        GpuFeature.FrameRateTarget => "Frame rate target control",
        _ => "FreeSync",
    };

    /// <summary>The frame-rate target's range as the driver gives it (GetFPSRange), or <c>null</c> when it isn't given.</summary>
    private static (int Min, int Max, int Step)? FrtcRange(Context context)
    {
        if (context.S3d?.FrameRateTargetControl(context.Gpu) is not { Value: { } toggle })
        {
            return null;
        }

        using (toggle)
        {
            var range = toggle.IntRange(FrtcRangeSlot);
            return range.Ok && range.Value.Min <= range.Value.Max ? range.Value : null;
        }
    }

    private static AdlxReading<AdlxToggle> TargetToggle(Context context, GpuFeature feature) => feature switch
    {
        GpuFeature.AntiLag => context.S3d is { } s ? s.AntiLag(context.Gpu) : new(AdlxResult.NotFound, null),
        GpuFeature.FrameRateTarget => context.S3d is { } f ? f.FrameRateTargetControl(context.Gpu) : new(AdlxResult.NotFound, null),
        GpuFeature.SmartAccessMemory => context.Tuning is { } t ? t.SmartAccessMemory(context.Gpu) : new(AdlxResult.NotFound, null),
        _ => context.DisplayServices is { } d && context.Display is { } display ? d.FreeSync(display) : new(AdlxResult.NotFound, null),
    };

    private static GpuFeatureState ReadTarget(Context context, GpuFeature feature)
    {
        var state = StateOf(TargetToggle(context, feature), feature == GpuFeature.AntiLag);
        if (feature != GpuFeature.FrameRateTarget || state.Supported is not true || context.S3d?.FrameRateTargetControl(context.Gpu) is not { Value: { } toggle })
        {
            return state;
        }

        using (toggle)
        {
            var fps = toggle.Int(FrtcFpsSlot);
            return fps.Ok ? state with { Value = fps.Value } : state with { Note = (state.Note is null ? string.Empty : state.Note + "; ") + $"GetFPS: {fps.Result}" };
        }
    }

    /// <summary>The frame rate target's name as a member of Anti-Lag's group (1.0 F3): its switch and its value.</summary>
    private const string FrameRateTargetMember = "FrameRateTarget";

    /// <summary>
    /// The 3D group read beside the target (research 03-D.2/D.5: the driver turns mutually exclusive features off by itself). Anti-Lag: Chill and Boost (0.6) and, since 1.0 F3 (research 12 §4.3,
    /// "the AMD group extends to every readable 3D feature"), the frame rate target with its value and Enhanced Sync. Frame rate target (1.0 P4): Anti-Lag, Chill, Boost and Enhanced Sync. A write
    /// that changes any of them is seen and put back.
    /// </summary>
    private static IReadOnlyDictionary<string, GpuFeatureState> ReadRelated(Context context, GpuFeature feature) => feature switch
    {
        GpuFeature.AntiLag => ReadGroup(context, ["Chill", "Boost", "EnhancedSync", FrameRateTargetMember]),
        GpuFeature.FrameRateTarget => ReadGroup(context, ["Chill", "Boost", "AntiLag", "EnhancedSync"]),
        _ => new Dictionary<string, GpuFeatureState>(),
    };

    /// <summary>The members named, as the driver says now; a name this writer doesn't know is left out (a record's group is read exactly as it was recorded).</summary>
    private static Dictionary<string, GpuFeatureState> ReadGroup(Context context, IEnumerable<string> names)
    {
        var group = new Dictionary<string, GpuFeatureState>();
        if (context.S3d is not { } s)
        {
            return group;
        }

        foreach (var name in names)
        {
            GpuFeatureState? state = name switch
            {
                "Chill" => StateOf(s.Chill(context.Gpu), false),
                "Boost" => StateOf(s.Boost(context.Gpu), false),
                "AntiLag" => StateOf(s.AntiLag(context.Gpu), false),
                "EnhancedSync" => StateOf(s.EnhancedSync(context.Gpu), false),
                FrameRateTargetMember => ReadTarget(context, GpuFeature.FrameRateTarget),
                _ => null,
            };
            if (state is not null)
            {
                group[name] = state;
            }
        }

        return group;
    }

    /// <summary>A switch as the driver says it now: supported, on, and Anti-Lag's level. A failed answer is unknown, never "off".</summary>
    private static GpuFeatureState StateOf(AdlxReading<AdlxToggle> found, bool withLevel)
    {
        if (found.Value is null)
        {
            return new(null, null, null, $"not offered ({found.Result})");
        }

        using var toggle = found.Value;
        var supportedReading = toggle.IsSupported();
        var supported = supportedReading.Known();
        if (supported is not true)
        {
            return new(supported, null, null, supportedReading.Ok ? null : $"IsSupported: {supportedReading.Result}");
        }

        var enabled = toggle.IsEnabled();
        var note = enabled.Ok ? null : $"IsEnabled: {enabled.Result}";
        int? level = null;
        if (withLevel)
        {
            var reading = toggle.AntiLagLevel();
            if (reading.Ok)
            {
                level = reading.Value;
            }
            else
            {
                note = (note is null ? string.Empty : note + "; ") + (reading.Result == AdlxResult.UnknownInterface ? "no level interface (the original Anti-Lag only)" : $"level: {reading.Result}");
            }
        }

        return new(true, enabled.Known(), level, note);
    }

    /// <summary>The ADLX setter call of Mesura: <c>SetEnabled(adlx_bool)</c> of a switch, in the slot given.</summary>
    private static unsafe AdlxResult SetEnabled(AdlxToggle toggle, int slot, bool enable) =>
        (AdlxResult)((delegate* unmanaged[Stdcall]<nint, byte, int>)AdlxSession.Slot(toggle.Pointer, slot))(toggle.Pointer, enable ? (byte)1 : (byte)0);

    /// <summary>The other ADLX setter call (1.0 P4): an <c>adlx_int</c> value in the slot given; only the frame rate target's <c>SetFPS</c> (slot 8).</summary>
    private static unsafe AdlxResult SetInt(AdlxToggle toggle, int slot, int value) =>
        (AdlxResult)((delegate* unmanaged[Stdcall]<nint, int, int>)AdlxSession.Slot(toggle.Pointer, slot))(toggle.Pointer, value);

    /// <summary>The objects one change needs: the GPU, the services, and the display for FreeSync. Released in order.</summary>
    private sealed class Context : IDisposable
    {
        private readonly List<IDisposable> _owned = [];

        public required AdlxGpu Gpu { get; init; }

        public string GpuName { get; private init; } = "unknown GPU";

        public int? GpuId { get; private init; }

        public Adlx3DServices? S3d { get; private init; }

        public AdlxTuningServices? Tuning { get; private init; }

        public AdlxDisplayServices? DisplayServices { get; private init; }

        public AdlxDisplay? Display { get; private init; }

        public string? DisplayName { get; private init; }

        /// <summary>The GPU's ids exactly as ADLX gives them in this session (1.0 P4: the target's identity is checked where it is written).</summary>
        public string? VendorId { get; private init; }

        public string? DeviceId { get; private init; }

        public string? RevisionId { get; private init; }

        public string? PnpString { get; private init; }

        /// <summary>The unique id of the GPU that drives the chosen display, as the driver says (FreeSync).</summary>
        public int? DisplayGpuId { get; private init; }

        /// <summary>The PCI identities of every GPU in the driver's list, as read in this session (1.0 P4: two GPUs with the gaming adapter's identity can't be told apart).</summary>
        public IReadOnlyList<AmdPciIdentity?> ListedIdentities { get; private init; } = [];

        public static Context? Open(AdlxSession session, int gpuIndex, int? gpuUniqueId, int? displayIndex, bool needDisplay, out string? error, string? expectedDisplayName = null)
        {
            error = null;
            var system = new AdlxSystem(session);
            var listed = system.Gpus();
            if (listed.Value is null)
            {
                error = $"The GPU list could not be read ({listed.Result}).";
                return null;
            }

            using var list = listed.Value;
            AdlxGpu? chosen = null;
            var identities = new List<AmdPciIdentity?>();
            for (uint i = 0; i < list.Size; i++)
            {
                var one = list.At(i);
                if (one.Value is null)
                {
                    continue;
                }

                identities.Add(AmdGpuIdentity.Of(one.Value.VendorId().KnownText(), one.Value.DeviceId().KnownText(), one.Value.RevisionId().KnownText(), one.Value.PnpString().KnownText(), out _));

                var matches = gpuUniqueId is { } id ? one.Value.UniqueId() is { Ok: true } u && u.Value == id : (int)i == gpuIndex;
                if (matches && chosen is null)
                {
                    chosen = one.Value;
                }
                else
                {
                    one.Value.Dispose();
                }
            }

            if (chosen is null)
            {
                error = gpuUniqueId is null ? $"There is no GPU with index {gpuIndex}." : "The GPU of that change is not present any more.";
                return null;
            }

            var owned = new List<IDisposable> { chosen };
            var name = chosen.Name() is { Ok: true } n ? n.Value ?? "unknown GPU" : "unknown GPU";
            var id2 = chosen.UniqueId().Known();
            var s3d = system.Services3D().Value;
            var tuning = system.Tuning().Value;
            AdlxDisplayServices? displayServices = null;
            AdlxDisplay? display = null;
            string? displayName = null;
            int? displayGpuId = null;
            if (needDisplay)
            {
                displayServices = system.Displays().Value;
                if (displayServices is not null && displayIndex is { } index)
                {
                    using var displays = displayServices.Displays().Value;
                    if (displays is not null && index >= 0 && index < displays.Size && displays.At((uint)index).Value is { } found)
                    {
                        display = found;
                        displayName = found.Name() is { Ok: true } dn ? dn.Value : null;
                        displayGpuId = found.GpuUniqueId().Known();
                        if (expectedDisplayName is not null && !string.Equals(displayName, expectedDisplayName, StringComparison.Ordinal))
                        {
                            found.Dispose();
                            display = null;
                            displayName = null;
                            error = "The display of that change is not at the same place any more (its name differs).";
                        }
                    }
                }
            }

            foreach (var o in new IDisposable?[] { s3d, tuning, displayServices, display })
            {
                if (o is not null)
                {
                    owned.Add(o);
                }
            }

            if (needDisplay && display is null)
            {
                foreach (var o in owned)
                {
                    o.Dispose();
                }

                error ??= "There is no display with that index.";
                return null;
            }

            return new Context
            {
                Gpu = chosen, GpuName = name, GpuId = id2, S3d = s3d, Tuning = tuning, DisplayServices = displayServices, Display = display, DisplayName = displayName, DisplayGpuId = displayGpuId,
                ListedIdentities = identities,
                VendorId = chosen.VendorId().KnownText(), DeviceId = chosen.DeviceId().KnownText(), RevisionId = chosen.RevisionId().KnownText(), PnpString = chosen.PnpString().KnownText(),
            }
                .Own(owned);
        }

        private Context Own(List<IDisposable> items)
        {
            _owned.AddRange(items);
            return this;
        }

        public void Dispose()
        {
            for (var i = _owned.Count - 1; i >= 0; i--)
            {
                _owned[i].Dispose();
            }

            _owned.Clear();
        }
    }
}
