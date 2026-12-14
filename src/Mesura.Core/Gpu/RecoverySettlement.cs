using Mesura.Core.Windows;

namespace Mesura.Core.GpuControl;

/// <summary>What recovery did with one NVIDIA or AMD writer record (1.0 F0, F0-05).</summary>
public enum VendorSettlementOutcome
{
    /// <summary>The record said <see cref="GpuChangeStatus.Written"/> (outcome unknown); a fresh reading showed the state from before, so it now says <see cref="GpuChangeStatus.NotWritten"/>.</summary>
    Settled,

    /// <summary>The record already says the change isn't there (<see cref="GpuChangeStatus.NotWritten"/> or <see cref="GpuChangeStatus.Reverted"/>): nothing to do. A second recovery lands here.</summary>
    AlreadySettled,

    /// <summary>The record holds a finished outcome (applied, failed, not confirmed…): it is history and is kept as recorded.</summary>
    KeptStatus,

    /// <summary>There is no record under the journal's id: the writer stopped before it kept one, so it never touched the driver.</summary>
    NoRecord,

    /// <summary>
    /// The record stays <see cref="GpuChangeStatus.Written"/>: recovery's reading covers only the switch itself, and this change can move more than that (AMD Anti-Lag's Chill and Boost, the frame
    /// rate target's value and the switches beside it). Only the writer's own undo reads all of it. Since 1.0 F3 (F3-05) recovery also keeps the change in the interrupted run's record,
    /// marked <see cref="RecordedChange.LeftForUndo"/>, so the window's Undo reaches that undo too.
    /// </summary>
    LeftForUndo,

    /// <summary>The record can't be read, or isn't one Mesura can stand behind: it is left as it is.</summary>
    Unreadable,

    /// <summary>The record names another setting than the journal entry with its id: it is left as it is.</summary>
    Mismatch,
}

/// <summary>One writer record and what recovery did with it.</summary>
/// <param name="Json">The record to write back, only for <see cref="VendorSettlementOutcome.Settled"/>; otherwise <c>null</c> and the file is not touched.</param>
public sealed record VendorSettlement(string RecordId, string Vendor, VendorSettlementOutcome Outcome, string Note, string? Json = null);

/// <summary>
/// 1.0 F0 (F0-05; P7 D5): settles the NVIDIA or AMD writer's own record of a GPU change that recovery found never made. Before, recovery dropped such a change from the run's history while the
/// writer's record still said <see cref="GpuChangeStatus.Written"/> (outcome unknown) until an undo by its id settled it. Pure: the record's text comes in, the text to write back goes out.
/// <para>
/// The only transition is <see cref="GpuChangeStatus.Written"/> → <see cref="GpuChangeStatus.NotWritten"/>, and only when the engine's fresh reading found the state from before
/// (<see cref="ChangeState.NotMade"/>; an unreadable value is never that) and the record is one this writer could have made, for the same setting as the journal entry. A record that can't be
/// read, names something else, already holds a finished outcome, or covers more than the reading did is left exactly as it is: a failed or unverified restoration is never marked settled.
/// Nothing here touches a driver.
/// </para>
/// </summary>
public static class RecoverySettlement
{
    /// <summary>Settles the writer record of one never-made GPU change (<paramref name="change"/>: a <see cref="ChangeKind.GpuFeature"/> journal entry; its <c>Path</c> is the record's id).</summary>
    /// <param name="json">The record's text, or <c>null</c> when there is no record under that id.</param>
    /// <param name="recoveredUtc">When recovery read the PC, for the record's detail.</param>
    public static VendorSettlement Settle(RecordedChange change, string? json, string recoveredUtc)
    {
        ArgumentNullException.ThrowIfNull(change);
        var id = change.Path ?? string.Empty;
        var nvidia = IsNvidia(id);
        var vendor = nvidia ? "NVIDIA" : "AMD";
        if (change.Kind != ChangeKind.GpuFeature || !GpuChangeId.IsValid(id))
        {
            return new(id, vendor, VendorSettlementOutcome.Unreadable, "The journal entry doesn't name a GPU change record.");
        }

        if (json is null)
        {
            return new(id, vendor, VendorSettlementOutcome.NoRecord, "The writer kept no record under this id, so it never reached the driver.");
        }

        return nvidia ? Nvidia(change, id, json, recoveredUtc) : Amd(change, id, json, recoveredUtc);
    }

    /// <summary>Whether a change id is an NVIDIA writer's (<c>…-gpu-nvidia</c>); every other GPU change id is AMD's.</summary>
    public static bool IsNvidia(string id) => id.EndsWith("-gpu-" + GpuSetting.Nvidia, StringComparison.Ordinal);

    private static VendorSettlement Nvidia(RecordedChange change, string id, string json, string recoveredUtc)
    {
        var record = NvidiaChangeRecord.FromJson(json);
        if (record is null)
        {
            return new(id, "NVIDIA", VendorSettlementOutcome.Unreadable, "The record can't be read; it is left as it is.");
        }

        if (record.Id != id)
        {
            return new(id, "NVIDIA", VendorSettlementOutcome.Unreadable, "The record isn't one Mesura can stand behind (its id differs from its file); it is left as it is.");
        }

        if (!DrsRules.IsTrustworthy(record, out _, out var problem))
        {
            return new(id, "NVIDIA", VendorSettlementOutcome.Unreadable, $"The record isn't one Mesura can stand behind ({problem}); it is left as it is.");
        }

        if (record.IsGame)
        {
            // 1.0 F2 (F2-03): a per-game change is a command-line write and is never journaled by the engine; a journal entry naming one is not the engine's.
            return new(id, "NVIDIA", VendorSettlementOutcome.Mismatch, $"The record is a change in the game profile \"{record.Profile}\", which no engine run makes; it is left as it is.");
        }

        if (!string.Equals(change.Name, $"{GpuSetting.Nvidia} {record.Setting}", StringComparison.OrdinalIgnoreCase))
        {
            return new(id, "NVIDIA", VendorSettlementOutcome.Mismatch, $"The record is for {record.Setting}, the journal entry for {change.Name}; it is left as it is.");
        }

        return Decide(id, "NVIDIA", record.Status, change, recoveredUtc, coversAll: true, detail => (record with { Status = GpuChangeStatus.NotWritten, Detail = detail }).ToJson());
    }

    private static VendorSettlement Amd(RecordedChange change, string id, string json, string recoveredUtc)
    {
        var record = GpuChangeRecord.FromJson(json);
        if (record is null || record.Before is null || record.Id != id || !string.Equals(record.Vendor, "AMD", StringComparison.Ordinal)
            || !Enum.IsDefined(record.Feature) || !Enum.IsDefined(record.Status))
        {
            return new(id, "AMD", VendorSettlementOutcome.Unreadable, "The record can't be read, or isn't an AMD change under this id; it is left as it is.");
        }

        var feature = FeatureOf(change.Name);
        if (feature is null || feature != record.Feature)
        {
            return new(id, "AMD", VendorSettlementOutcome.Mismatch, $"The record is for {record.Feature}, the journal entry for {change.Name}; it is left as it is.");
        }

        // Anti-Lag moves Chill and Boost beside it and, as recorded since 1.0 F3, possibly the frame rate target (its switch and value) and Enhanced Sync; the frame rate target writes its value
        // before its switch and moves Anti-Lag, Chill, Boost and Enhanced Sync. Recovery reads only the switch.
        var coversAll = record.Feature is not (GpuFeature.AntiLag or GpuFeature.FrameRateTarget);
        return Decide(id, "AMD", record.Status, change, recoveredUtc, coversAll, detail => (record with { Status = GpuChangeStatus.NotWritten, Detail = detail }).ToJson());
    }

    private static VendorSettlement Decide(string id, string vendor, GpuChangeStatus status, RecordedChange change, string recoveredUtc, bool coversAll, Func<string, string> settled)
    {
        if (status is GpuChangeStatus.NotWritten or GpuChangeStatus.Reverted)
        {
            return new(id, vendor, VendorSettlementOutcome.AlreadySettled, $"The record already says {status}; nothing to do.");
        }

        if (status != GpuChangeStatus.Written)
        {
            return new(id, vendor, VendorSettlementOutcome.KeptStatus, $"The record holds a finished outcome ({status}); it is kept as recorded.");
        }

        if (!coversAll)
        {
            return new(id, vendor, VendorSettlementOutcome.LeftForUndo,
                $"The switch reads as before, but this change can also move settings beside it that recovery doesn't read, so the record stays Written. 'mesura gpu amd undo {id} --apply' reads all of it and settles it; since 1.0 F3 the interrupted run's record keeps the change (marked left for undo), so Undo in Activity does the same.");
        }

        var detail = $"Settled by recovery ({recoveredUtc}): the run stopped after keeping this record, and a fresh reading showed the state from before ({change.Before}). The change wasn't made, or didn't last; recovery wrote nothing to the driver.";
        return new(id, vendor, VendorSettlementOutcome.Settled, detail, settled(detail));
    }

    private static GpuFeature? FeatureOf(string? name)
    {
        var parts = (name ?? string.Empty).Split(' ', 2);
        if (parts.Length != 2 || !parts[0].Equals(GpuSetting.Amd, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return parts[1].ToLowerInvariant() switch
        {
            GpuSetting.AntiLag => GpuFeature.AntiLag,
            GpuSetting.SmartAccessMemory => GpuFeature.SmartAccessMemory,
            GpuSetting.FreeSync => GpuFeature.FreeSync,
            GpuSetting.FrameRateTarget => GpuFeature.FrameRateTarget,
            _ => null,
        };
    }
}
