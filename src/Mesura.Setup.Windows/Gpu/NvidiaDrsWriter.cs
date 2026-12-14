using System.Runtime.InteropServices;
using Mesura.Core.GpuControl;
using Mesura.Core.Windows;
using Mesura.Platform.Windows.Gpu;
using Mesura.Platform.Windows.Gpu.Nvapi;

namespace Mesura.Setup.Windows.Gpu;

/// <summary>One requested NVIDIA change: a core setting (<see cref="DrsSettings"/>) of the Base Profile to a value.</summary>
/// <param name="VrrSetRefreshHz">1.0 P6: set only by the engine for the variable-refresh set (policy 11): the refresh rate of the one display the frame limit was worked out for. V-Sync, read only
/// otherwise, is written only with it, only as <c>FORCEON</c>, and only while the Base Profile's frame limit holds that cap and NVIDIA reports one active display with variable refresh on.</param>
public sealed record NvidiaChange(DrsSettingDefinition Setting, uint Value, double? VrrSetRefreshHz = null)
{
    /// <summary>Whether this is the V-Sync half of the variable-refresh set.</summary>
    public bool IsVrrSetVsync => Setting.Id == DrsSettings.VerticalSync.Id && VrrSetRefreshHz is not null;
}

/// <summary>How the variable-refresh set ended (1.0 P7): one status for the whole set and each half's record (none when nothing was recorded).</summary>
public sealed record NvidiaSetOutcome(GpuChangeStatus Status, string Message, IReadOnlyList<NvidiaChangeRecord> Records);

/// <summary>1.0 F2 (F2-03): one per-game setting's state in a game's driver profile, or <c>null</c> with the reason when it could not be read cleanly.</summary>
public sealed record NvidiaGameSettingReading(DrsSettingDefinition Setting, DrsSettingState? State, string? Problem);

/// <summary>1.0 F2 (F2-03): the profile NVIDIA applies to a program and the per-game settings in it; <see cref="Failure"/> when NVAPI or the path did not allow a reading at all.</summary>
public sealed record NvidiaGameReading(NvidiaGameProfile? Profile, IReadOnlyList<NvidiaGameSettingReading> Settings, string? Failure);

/// <summary>How a request ended, in words, with the state it was based on and the record that was kept. <see cref="Notes"/> are what the user must be told before a write (OD-1, OD-6).</summary>
public sealed record NvidiaChangeOutcome(GpuChangeStatus Status, string Message, DrsSettingState? Current, NvidiaChangeRecord? Record, IReadOnlyList<string> Notes);

/// <summary>
/// The NVIDIA driver-settings writer (1.0 P3, research 02-C, 06-G): the only class that calls NVAPI's DRS write functions (<c>SetSetting</c>, <c>DeleteProfileSetting</c>, <c>SaveSettings</c>), on the
/// <b>Base Profile</b> only, for the core settings of <see cref="DrsSettings"/>. It never creates, deletes or resets a profile or an application (OD-1, OD-2): no such function is ever asked of NVAPI. Every
/// change has the same steps as the AMD writer:
/// <list type="number">
/// <item><b>Check</b>: the setting may be written, the value is one NVIDIA's header allows, games run on an NVIDIA GPU (P1 roles), the driver's current global profile is the Base Profile (else a write
/// to it would not apply, R-N5), and the setting's state reads cleanly (02-C.2).</item>
/// <item><b>Record first</b>: the exact state from before, durably on disk, under an id (the P2 rule), before the driver is touched.</item>
/// <item><b>Write and save</b>: <c>SetSetting</c> then <c>SaveSettings</c> in one DRS session.</item>
/// <item><b>Independent read-back</b>: a new NVAPI and DRS session reads the setting; "applied" only when it shows Mesura's value. Otherwise the change is put back from the record.</item>
/// </list>
/// Undo puts back exactly the state from before (a user value is written again; absent, predefined or inherited is restored by removing Mesura's value), and only while the setting still holds what Mesura
/// wrote: a value changed since (a later <c>.nip</c> import, NVIDIA Control Panel) is left alone. Like ADLX, a crash inside <c>nvapi64.dll</c> can't be caught by managed code, so the window never calls
/// this class in its own process: the command line runs it. Nothing here is proven on a real NVIDIA card yet (HW-N1, HW-N2, HW-N3, HW-N5).
/// </summary>
public sealed unsafe class NvidiaDrsWriter
{
    // DRS functions (nvapi_interface.h of github.com/NVIDIA/nvapi). The write ids appear only in this class (GpuWriteGuardTests).
    private const uint IdDrsCreate = 0x0694d52e;
    private const uint IdDrsDestroy = 0xdad9cff8;
    private const uint IdDrsLoad = 0x375dbd6b;
    private const uint IdDrsSave = 0xfcbc7e14;
    private const uint IdDrsBase = 0xda8466a0;
    private const uint IdDrsGlobal = 0x617bff9f;
    private const uint IdDrsGetSetting = 0x73bf8338;
    private const uint IdDrsSetSetting = 0x577dd202;
    private const uint IdDrsDeleteProfileSetting = 0xe4a26362;

    // 1.0 F2 (F2-03): the read functions that find the existing profile a program uses. No function that creates, deletes or resets a profile or an application is ever named (GpuWriteGuardTests).
    private const uint IdDrsFindApplicationByName = 0xeee566b2;
    private const uint IdDrsFindProfileByName = 0x7e4a9a0b;
    private const uint IdDrsGetProfileInfo = 0x61cd6fd6;
    private const uint IdDrsEnumApplications = 0x7fa2173a;

    // NVDRS_PROFILE_V1 (4116 bytes) and NVDRS_APPLICATION_V4 (20492 bytes), nvapi.h R590: version | sizeof; a name is NvAPI_UnicodeString, 2048 UTF-16 units.
    private const uint ProfileVersion = 0x00011014;
    private const int ProfileSize = 4116;
    private const int ProfileNameOffset = 4;
    private const int ProfileIsPredefinedOffset = 4104;
    private const int ProfileAppCountOffset = 4108;
    private const uint ApplicationVersion = 0x0004500C;
    private const int ApplicationSize = 20492;
    private const int ApplicationIsPredefinedOffset = 4;
    private const int ApplicationNameOffset = 8;
    private const int ApplicationFriendlyNameOffset = 4104;
    private const int UnicodeStringBytes = 4096;

    /// <summary>The most programs of one profile that are listed before a change (the profile's own count is said beside them).</summary>
    private const int MaxListedApplications = 32;

    // NVDRS_SETTING_V1 (nvapi.h): version, settingName[2048 UTF-16], settingId, settingType, settingLocation, isCurrentPredefined, isPredefinedValid, predefined value union, current value union.
    private const uint SettingVersion = 0x00013020;
    private const int SettingSize = 12320;
    private const int SettingIdOffset = 4100;
    private const int SettingTypeOffset = 4104;
    private const int SettingLocationOffset = 4108;
    private const int SettingIsPredefinedOffset = 4112;
    private const int SettingCurrentValueOffset = 8220;

    private const string IdFeature = "nvidia";

    private readonly SetupStore _store;
    private readonly Func<NvapiEntryPoints?> _entry;
    private readonly Func<GpuRoleAssessment> _roles;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<NvidiaReport> _displays;
    private readonly Func<string, bool>? _heldBack;

    /// <summary>
    /// The production writer. 1.0.0 Stable (OD-5), as the AMD writer since F5-02: every write it is asked for is checked against the NVIDIA hold-back
    /// (<see cref="GraphicsValidation.CommandLineWriteHeldBack"/>) before NVAPI is loaded or a record is kept, whichever route asked for it. Undo is never held back.
    /// </summary>
    public NvidiaDrsWriter(SetupStore store)
        : this(store, static () => NvapiEntryPoints.LoadSystemLibrary(out _), GpuRoleReader.Read, null, null, static key => GraphicsValidation.CommandLineWriteHeldBack(GpuSetting.Nvidia, key))
    {
    }

    /// <param name="displays">NVIDIA's display report, read for the V-Sync half of the variable-refresh set only (1.0 P6); <see cref="NvidiaGpuReader.Read"/> unless a test passes its own.</param>
    /// <param name="heldBack">
    /// Which writes are held back now, by setting key. Production always passes the NVIDIA hold-back; <c>null</c> (no check) is for the tests of the writer's own steps against a fake driver only.
    /// </param>
    internal NvidiaDrsWriter(SetupStore store, Func<NvapiEntryPoints?> entry, Func<GpuRoleAssessment> roles, Func<DateTimeOffset>? now, Func<NvidiaReport>? displays = null, Func<string, bool>? heldBack = null)
    {
        _store = store;
        _entry = entry;
        _roles = roles;
        _now = now ?? (static () => DateTimeOffset.UtcNow);
        _displays = displays ?? NvidiaGpuReader.Read;
        _heldBack = heldBack;
    }

    /// <summary>The refusal of a held-back write (OD-5): nothing loaded, nothing recorded, nothing written.</summary>
    internal const string HeldBackMessage =
        "Writing this NVIDIA setting is held back in this build until it is validated on real hardware (OD-5); nothing was changed. A change made earlier can still be undone.";

    /// <summary>What a change of this setting must say before it is made (OD-1: a value set outside Mesura is replaced; OD-6: power, heat and battery).</summary>
    public static IReadOnlyList<string> Disclosures(NvidiaChange change, DrsSettingState? before) => Disclosures(change, before, ownedByMesura: false, game: null);

    /// <summary>
    /// What a change must say before it is made. 1.0 F2 (F2-01): the OD-1 sentence only when the value from before is one set outside Mesura (a user value, or NVIDIA's predefined value in that
    /// profile) that differs from the new one; never for a setting that is not set or inherited, and never for a value Mesura itself wrote (<paramref name="ownedByMesura"/>). For a game's profile
    /// (F2-03) the profile is named, with its programs: the change acts on all of them.
    /// </summary>
    public static IReadOnlyList<string> Disclosures(NvidiaChange change, DrsSettingState? before, bool ownedByMesura, NvidiaGameProfile? game)
    {
        ArgumentNullException.ThrowIfNull(change);
        var notes = new List<string>();
        if (game is { ProfileName: { } profileName })
        {
            var apps = game.Applications.Select(a => a.FriendlyName is { Length: > 0 } f ? $"{f} ({a.Name})" : a.Name).ToList();
            notes.Add($"This changes the driver profile \"{profileName}\" ({(game.Predefined == true ? "NVIDIA's own" : "made outside Mesura")}), which the driver applies to {game.Path}"
                + (apps.Count > 1 ? $" and to every other program of the profile: {string.Join(", ", apps)}" : string.Empty)
                + (game.ApplicationCount is { } count && count > apps.Count ? $" ({count} programs in all; only {apps.Count} could be read)" : string.Empty)
                + ". Mesura created no profile and added no program. A game's own settings or Reflex may still decide what it does.");
        }

        if (!ownedByMesura && OutsideValue(before, change.Value))
        {
            notes.Add(before!.Kind == DrsStateKind.PredefinedHere
                ? $"This replaces NVIDIA's predefined value in this profile ({change.Setting.Describe(before.Value ?? 0)}). Undo removes Mesura's value, so NVIDIA's predefined value applies again."
                : $"This replaces a value set outside Mesura ({change.Setting.Describe(before.Value ?? 0)}: NVIDIA Control Panel, Profile Inspector, a .nip import or another tool). Undo puts that exact value back.");
        }

        if (change.Setting.Id == DrsSettings.PowerMode.Id && change.Value == 1)
        {
            notes.Add("Prefer maximum performance keeps the GPU's clocks up: more power use and heat, and on a laptop the battery drains faster. It is not switched for battery; no frame-rate or latency gain is promised.");
        }

        if (change.Setting.Id == DrsSettings.LowLatency.Id && change.Value == 1)
        {
            notes.Add("Low Latency On (1 pre-rendered frame) can cost frame rate when the processor is the limit, and Reflex in a game overrides it; no gain is promised.");
        }

        notes.Add(game is null
            ? "The Base Profile applies to every program that has no setting of its own; only this one setting changes, nothing else in the profile."
            : "Only this one setting changes in that profile; the profile is never reset and nothing else in it is touched.");
        if ((game is null ? GraphicsValidation.ForSetting(GpuSetting.Nvidia, change.Setting.Key) : GraphicsValidation.NvidiaPerGame) is { } validation)
        {
            notes.Add(GraphicsValidation.Sentence(validation)); // 1.0 F0 (F0-04): from the one source
        }
        return notes;
    }

    /// <summary>1.0 F2 (F2-01): whether the state from before is a value set outside the driver's defaults that the change would replace (a user value, or NVIDIA's predefined value here).</summary>
    public static bool OutsideValue(DrsSettingState? before, uint wanted) =>
        before is { Kind: DrsStateKind.UserValue or DrsStateKind.PredefinedHere, Value: { } was } && was != wanted;

    /// <summary>
    /// 1.0 F2 (F2-01): whether the value a setting holds now is Mesura's own: the newest record of Mesura's for that setting in that profile is applied, wrote exactly this value, and was not put
    /// back since. A record that can't be trusted counts for nothing.
    /// </summary>
    public bool OwnedByMesura(DrsSettingDefinition setting, string profile, DrsSettingState? now) =>
        now is { Kind: DrsStateKind.UserValue } && OutsideValues.OwnedByMesura(Records(), setting, profile, now);

    /// <summary>Mesura's NVIDIA change records as stored (an unreadable one is <c>null</c>).</summary>
    private List<NvidiaChangeRecord?> Records() => [.. _store.ListNvidiaChanges().Select(id => NvidiaChangeRecord.FromJson(_store.ReadNvidiaChange(id) ?? string.Empty))];

    // ---- preview and apply ------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>Everything the write would do, from fresh readings; nothing is written.</summary>
    public NvidiaChangeOutcome Preview(NvidiaChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (Refusal(change) is { } refused)
        {
            return refused;
        }

        using var drs = Drs.Open(this, out var failure);
        if (drs is null)
        {
            return new(GpuChangeStatus.Failed, failure!, null, null, []);
        }

        if (BeforeWrite(drs, change, out var before) is { } blocked)
        {
            return blocked;
        }

        return new(GpuChangeStatus.NotWritten, $"Would set {change.Setting.Label} in the Base Profile to {change.Setting.Describe(change.Value)} (now {before!.Describe(change.Setting)}); recorded first, written, then read again by a new session.",
            before, null, Disclosures(change, before, OwnedByMesura(change.Setting, NvidiaChangeRecord.BaseProfile, before), null));
    }

    // ---- 1.0 F2 (F2-03): per game, in an existing driver profile only (OD-2 = C) --------------------------------------------------------------------------------

    /// <summary>
    /// The driver profile NVIDIA applies to a program, and the per-game settings' states in it, read in one DRS session; nothing is written. A program without a profile is reported as such: Mesura
    /// never creates a profile or adds a program to one.
    /// </summary>
    public NvidiaGameReading ReadGame(string path)
    {
        if (!NvidiaGameProfiles.IsFullExePath(path))
        {
            return new(null, [], "Give the full path of the game's .exe (for example C:\\Games\\Game\\game.exe): only then does NVIDIA's driver say which profile it applies.");
        }

        using var drs = Drs.Open(this, out var failure);
        if (drs is null)
        {
            return new(null, [], failure);
        }

        var (game, handle) = drs.FindGame(path);
        if (!game.Usable)
        {
            return new(game, [], null);
        }

        var states = DrsSettings.PerGame.Select(s => (s, DrsRules.Classify(drs.Read(s.Id, handle), gameProfile: true, out var problem), problem)).ToList();
        return new(game, [.. states.Select(x => new NvidiaGameSettingReading(x.s, x.Item2, x.problem))], null);
    }

    // Owner decision Q-1 (2026-12-05, with OD-6): per game is read only. The per-game write of the 1.0 development builds (PreviewGame, ApplyGame) is withdrawn, so this writer has no way to write
    // a game's profile: what remains for a game is ReadGame above, and Revert below for a per-game change such a build recorded (its record is still validated before NVAPI is loaded).
    /// <param name="recordId">The id to keep the record under (a GPU change id ending in <c>-gpu-nvidia</c>), or <c>null</c> to make one now. An id that already has a record is refused.</param>
    public NvidiaChangeOutcome Apply(NvidiaChange change, string? recordId = null)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.Setting.Id == DrsSettings.VerticalSync.Id)
        {
            // 1.0 P7: V-Sync is never written on its own. Outside the variable-refresh set it is read only; inside it, it goes in with the frame limit in one transaction (ApplySet).
            return new(GpuChangeStatus.NotWritten, $"{change.Setting.Label} is read only on its own. {change.Setting.Note}", null, null, []);
        }

        if (_heldBack?.Invoke(change.Setting.Key) == true)
        {
            return new(GpuChangeStatus.NotWritten, HeldBackMessage, null, null, []);
        }

        if (Refusal(change) is { } refused)
        {
            return refused;
        }

        if (recordId is not null && (!GpuChangeId.IsValid(recordId) || !recordId.EndsWith("-gpu-" + IdFeature, StringComparison.Ordinal)))
        {
            return new(GpuChangeStatus.Failed, $"'{recordId}' is not an NVIDIA change id; nothing was written.", null, null, []);
        }

        var id = recordId ?? GpuChangeId.New(IdFeature, _now());
        if (_store.ReadNvidiaChange(id) is not null)
        {
            return new(GpuChangeStatus.Failed, $"An NVIDIA change {id} is already recorded; nothing was written (a record is never overwritten).", null, null, []);
        }

        NvidiaChangeRecord record;
        int setStatus, saveStatus = DrsRules.StatusOk;
        using (var drs = Drs.Open(this, out var failure))
        {
            if (drs is null)
            {
                return new(GpuChangeStatus.Failed, failure!, null, null, []);
            }

            if (BeforeWrite(drs, change, out var before) is { } blocked)
            {
                return blocked;
            }

            record = new NvidiaChangeRecord(id, _now(), change.Setting.Key, change.Setting.Id, NvidiaChangeRecord.BaseProfile, GpuName(), change.Value, before!, GpuChangeStatus.Written,
                "Recorded before the write.", null, change.VrrSetRefreshHz is null ? null : NvidiaChangeRecord.VrrSet);
            _store.WriteNvidiaChange(id, record.ToJson());   // before the driver is touched

            if (!drs.CanWrite)
            {
                return Finish(record with { Status = GpuChangeStatus.Failed, Detail = "This driver's NVAPI lacks SetSetting or SaveSettings; nothing was written." }, before!, []);
            }

            setStatus = drs.SetDword(change.Setting.Id, change.Value);
            if (setStatus == DrsRules.StatusOk)
            {
                saveStatus = drs.Save();
            }
        }

        // The independent reading: a new NVAPI and DRS session.
        var after = ReadFresh(change.Setting.Id, out var readProblem);
        string detail = $"SetSetting answered {DrsRules.StatusName(setStatus)}" + (setStatus == DrsRules.StatusOk ? $", SaveSettings {DrsRules.StatusName(saveStatus)}" : string.Empty)
            + $". A new session reads {(after is null ? $"nothing ({readProblem})" : after.Describe(change.Setting))}.";
        var written = setStatus == DrsRules.StatusOk && saveStatus == DrsRules.StatusOk;
        if (written && DrsRules.IsAsWritten(after, change.Value))
        {
            return Finish(record with { Status = GpuChangeStatus.Applied, Detail = detail, After = after }, record.Before,
                Disclosures(change, record.Before, OwnedByMesura(change.Setting, NvidiaChangeRecord.BaseProfile, record.Before), null),
                $"{change.Setting.Label} is {change.Setting.Describe(change.Value)} in the Base Profile: a new session reads it.");
        }

        if (DrsRules.IsAsBefore(after, record.Before))
        {
            // Nothing took (a refusal, or a save that kept nothing): the state from before is in place and the record says so.
            return Finish(record with { Status = written ? GpuChangeStatus.NotConfirmed : GpuChangeStatus.Failed, Detail = detail + " The state from before is in place.", After = after },
                record.Before, [], written ? "The driver answered success but a new session does not show the value. Not reported as applied; nothing is left changed." : $"The driver refused the change ({DrsRules.StatusName(setStatus != DrsRules.StatusOk ? setStatus : saveStatus)}); nothing was changed.");
        }

        // Something is in place that isn't the state from before (a save that failed after all, or a value the driver changed): put it back from the record.
        var kept = record with { Status = GpuChangeStatus.NotConfirmed, Detail = detail, After = after };
        _store.WriteNvidiaChange(id, kept.ToJson());
        var undo = Revert(id, apply: true, evenIfChanged: true);
        return new(undo.Status == GpuChangeStatus.Reverted ? GpuChangeStatus.NotConfirmed : GpuChangeStatus.RevertIncomplete,
            $"The change was not confirmed ({detail}) {undo.Message}", after, undo.Record ?? kept, []);
    }

    /// <summary>
    /// 1.0 P7: the variable-refresh set (policy 11 §3) as one transaction of the driver's settings store: the frame limit at the cap and V-Sync <c>FORCEON</c> are staged in <b>one</b> DRS session
    /// and committed by <b>one</b> <c>SaveSettings</c>. Every record is on disk before anything is staged (journal-first); a staging that fails is never saved (a DRS session keeps nothing it
    /// didn't save); after the save a new session reads both, and only both as written is "applied". Anything else is put back from the records, both of them, so a partial set is never
    /// left or reported as applied. What NVAPI does not promise is said, not assumed: whether <c>SaveSettings</c> itself commits two settings atomically is not documented (A4, HW-N1/HW-N4);
    /// a save that fails half way is caught by the read-back and put back.
    /// </summary>
    /// <param name="items">One or both halves of the set, each with the engine's id (ending in <c>-gpu-nvidia</c>); the frame limit first. Every change carries the refresh rate of the set.</param>
    public NvidiaSetOutcome ApplySet(IReadOnlyList<(NvidiaChange Change, string RecordId)> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        NvidiaSetOutcome Refused(string message) => new(GpuChangeStatus.NotWritten, message, []);
        if (items.Any(i => _heldBack?.Invoke(i.Change.Setting.Key) == true))
        {
            return Refused(HeldBackMessage);
        }

        if (items.Count is < 1 or > 2 || items.Any(i => i.Change.VrrSetRefreshHz is null)
            || items.Select(i => i.Change.VrrSetRefreshHz).Distinct().Count() != 1
            || items.Any(i => i.Change.Setting.Id != DrsSettings.FrameRateLimit.Id && i.Change.Setting.Id != DrsSettings.VerticalSync.Id)
            || items.GroupBy(i => i.Change.Setting.Id).Any(g => g.Count() > 1)
            || items.Any(i => !GpuChangeId.IsValid(i.RecordId) || !i.RecordId.EndsWith("-gpu-" + IdFeature, StringComparison.Ordinal))
            || items.Select(i => i.RecordId).Distinct(StringComparer.Ordinal).Count() != items.Count)
        {
            return Refused("Not the variable-refresh set (the frame limit and/or V-Sync, one refresh rate, NVIDIA change ids); nothing was written.");
        }

        var refresh = items[0].Change.VrrSetRefreshHz!.Value;
        var cap = DisplaySync.Cap(refresh);
        var limitItem = items.FirstOrDefault(i => i.Change.Setting.Id == DrsSettings.FrameRateLimit.Id);
        if (cap is null || (limitItem.Change is { } limit && limit.Value != (uint)cap.Value))
        {
            return Refused($"The frame limit of the set must be the cap for {refresh.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} Hz; nothing was written.");
        }

        foreach (var (change, _) in items)
        {
            // The checks that need no driver (setting, value, gaming GPU), with V-Sync allowed only as the set's FORCEON.
            if (Refusal(change) is { } refused)
            {
                return Refused(refused.Message);
            }
        }

        if (VrrDisplayRefusal(refresh) is { } notNow)
        {
            return Refused(notNow.Message);
        }

        if (items.FirstOrDefault(i => _store.ReadNvidiaChange(i.RecordId) is not null) is { RecordId: { } taken })
        {
            return Refused($"An NVIDIA change {taken} is already recorded; nothing was written (a record is never overwritten).");
        }

        var records = new List<(NvidiaChangeRecord Record, NvidiaChange Change)>();
        var staged = new List<(uint Id, int Status)>();
        var saveStatus = DrsRules.StatusOk;
        using (var drs = Drs.Open(this, out var failure))
        {
            if (drs is null)
            {
                return Refused(failure!);
            }

            if (!drs.GlobalIsBase)
            {
                return Refused("NVIDIA's current global profile is not the Base Profile (another global profile was chosen in NVIDIA Control Panel), so a Base Profile value would not apply. Nothing was written.");
            }

            foreach (var (change, id) in items)
            {
                var before = DrsRules.Classify(drs.Read(change.Setting.Id), out var problem);
                if (before is null)
                {
                    return Refused($"{change.Setting.Label} could not be read cleanly ({problem}); nothing is written on a guess.");
                }

                if (before.Kind != DrsStateKind.Absent && !change.Setting.Allows(before.Value!.Value))
                {
                    return Refused($"{change.Setting.Label} holds a value NVIDIA's header doesn't allow ({change.Setting.Describe(before.Value.Value)}); Mesura doesn't write over a value its undo couldn't put back.");
                }

                if (!DrsRules.AlreadySet(before, change.Value))
                {
                    records.Add((new NvidiaChangeRecord(id, _now(), change.Setting.Key, change.Setting.Id, NvidiaChangeRecord.BaseProfile, GpuName(), change.Value, before, GpuChangeStatus.Written,
                        "Recorded before the write, as part of the variable-refresh set.", null, NvidiaChangeRecord.VrrSet), change));
                }
            }

            // V-Sync goes on only beside the cap: written in this same transaction, or already Mesura's user value in the Base Profile.
            if (limitItem.Change is null && !DrsRules.IsAsWritten(DrsRules.Classify(drs.Read(DrsSettings.FrameRateLimit.Id), out _), (uint)cap.Value))
            {
                return Refused($"V-Sync is set only beside the frame limit at {cap.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)} FPS for this display; nothing was written.");
            }

            if (records.Count == 0)
            {
                return new(GpuChangeStatus.NotWritten, "Both settings of the set are already as wanted in the Base Profile; nothing to change.", []);
            }

            foreach (var (record, _) in records)
            {
                _store.WriteNvidiaChange(record.Id, record.ToJson());   // every record before the driver is touched
            }

            if (!drs.CanWrite)
            {
                return Settle(records, "This driver's NVAPI lacks SetSetting or SaveSettings; nothing was written.", GpuChangeStatus.Failed);
            }

            foreach (var (record, change) in records)
            {
                var status = drs.SetDword(change.Setting.Id, change.Value);
                staged.Add((change.Setting.Id, status));
                if (status != DrsRules.StatusOk)
                {
                    break; // nothing is saved: the session's staged changes go with it
                }
            }

            if (staged.All(s => s.Status == DrsRules.StatusOk))
            {
                saveStatus = drs.Save();
            }
        }

        var detail = string.Join(", ", staged.Select(s => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"SetSetting 0x{s.Id:X8} {DrsRules.StatusName(s.Status)}")))
            + (staged.All(s => s.Status == DrsRules.StatusOk) ? $", SaveSettings {DrsRules.StatusName(saveStatus)}" : ", not saved");

        // The independent reading: a new NVAPI and DRS session, both settings.
        var after = records.Select(r => (r.Record, r.Change, Now: ReadFresh(r.Change.Setting.Id, out _))).ToList();
        var written = staged.Count == records.Count && staged.All(s => s.Status == DrsRules.StatusOk) && saveStatus == DrsRules.StatusOk;
        if (written && after.All(a => DrsRules.IsAsWritten(a.Now, a.Change.Value)))
        {
            var applied = after.Select(a => a.Record with { Status = GpuChangeStatus.Applied, Detail = detail, After = a.Now }).ToList();
            applied.ForEach(r => _store.WriteNvidiaChange(r.Id, r.ToJson()));
            return new(GpuChangeStatus.Applied, $"The variable-refresh set is in the Base Profile ({string.Join(" and ", records.Select(r => $"{r.Change.Setting.Label} {r.Change.Setting.Describe(r.Change.Value)}"))}): one session wrote it, one save committed it, a new session reads it.", applied);
        }

        if (after.All(a => DrsRules.IsAsBefore(a.Now, a.Record.Before)))
        {
            return Settle(records, $"Not applied ({detail}); a new session reads the state from before for both, so nothing is left changed.", written ? GpuChangeStatus.NotConfirmed : GpuChangeStatus.Failed);
        }

        // Part or all of the set is in place but not as a whole (a save that kept some, a value the driver changed): both are put back from their records, newest first.
        var outcomes = new List<NvidiaChangeRecord>();
        var complete = true;
        foreach (var (record, _, now) in Enumerable.Reverse(after))
        {
            _store.WriteNvidiaChange(record.Id, (record with { Status = GpuChangeStatus.NotConfirmed, Detail = detail, After = now }).ToJson());
            var undo = Revert(record.Id, apply: true, evenIfChanged: true);
            complete &= undo.Status is GpuChangeStatus.Reverted or GpuChangeStatus.NotWritten;
            outcomes.Insert(0, undo.Record ?? record);
        }

        return new(complete ? GpuChangeStatus.NotConfirmed : GpuChangeStatus.RevertIncomplete,
            $"The set was not confirmed as a whole ({detail}); {(complete ? "both settings were put back." : "putting it back did not finish; mesura gpu nvidia undo <id> --apply tries again.")}", outcomes);
    }

    /// <summary>Records of a set that wrote nothing: each says so, and the outcome carries them.</summary>
    private NvidiaSetOutcome Settle(List<(NvidiaChangeRecord Record, NvidiaChange Change)> records, string message, GpuChangeStatus status)
    {
        var settled = records.Select(r => r.Record with { Status = status, Detail = message }).ToList();
        settled.ForEach(r => _store.WriteNvidiaChange(r.Id, r.ToJson()));
        return new(status, message, settled);
    }

    private NvidiaChangeOutcome Finish(NvidiaChangeRecord record, DrsSettingState before, IReadOnlyList<string> notes, string? message = null)
    {
        _store.WriteNvidiaChange(record.Id, record.ToJson());
        return new(record.Status, message ?? record.Detail ?? string.Empty, before, record, notes);
    }

    /// <summary>The checks that need no driver: the setting may be written and the value is allowed; games run on an NVIDIA GPU.</summary>
    private NvidiaChangeOutcome? Refusal(NvidiaChange change)
    {
        if (DrsSettings.ById(change.Setting.Id) is not { } known || known != change.Setting)
        {
            return new(GpuChangeStatus.NotWritten, $"'{change.Setting.Key}' is not an NVIDIA setting Mesura writes.", null, null, []);
        }

        if (!change.Setting.Writable && !change.IsVrrSetVsync)
        {
            return new(GpuChangeStatus.NotWritten, $"{change.Setting.Label} is read only in this version. {change.Setting.Note}", null, null, []);
        }

        if (change.IsVrrSetVsync && change.Value != DrsSettings.VerticalSync.Named["FORCEON"])
        {
            // Policy 11 §4: inside the set V-Sync is only ever turned on; never forced off.
            return new(GpuChangeStatus.NotWritten, "Inside the variable-refresh set V-Sync is only set on (FORCEON); Mesura never forces it off.", null, null, []);
        }

        if (change.IsVrrSetVsync && VrrDisplayRefusal(change.VrrSetRefreshHz!.Value) is { } notNow)
        {
            return notNow;
        }

        if (!change.Setting.Allows(change.Value))
        {
            return new(GpuChangeStatus.NotWritten, $"{change.Value} is not a value NVIDIA's header allows for {change.Setting.Label}.", null, null, []);
        }

        var roles = _roles();
        if (roles.Gaming is not { } gaming)
        {
            return new(GpuChangeStatus.NotWritten, $"Not changed: Mesura couldn't establish which graphics adapter games run on ({roles.Explanation}).", null, null, []);
        }

        if (gaming.Adapter.VendorId != DrsSettings.NvidiaVendorId)
        {
            return new(GpuChangeStatus.NotWritten, $"Not for this PC: games here run on {gaming.Adapter.Name ?? gaming.Adapter.PciIdentity ?? "another adapter"}, not on an NVIDIA GPU, so its driver settings would change nothing games use.", null, null, []);
        }

        return null;
    }

    /// <summary>
    /// 1.0 P6, policy 11 §3 in the writer itself: V-Sync is set only while NVIDIA reports exactly one active display and variable refresh on for it, so even a call that didn't come through the
    /// engine's plan can't set V-Sync where the set doesn't apply. The engine checked the same, and the display's refresh rate, just before.
    /// </summary>
    private NvidiaChangeOutcome? VrrDisplayRefusal(double refreshHz)
    {
        if (DisplaySync.Cap(refreshHz) is null)
        {
            return new(GpuChangeStatus.NotWritten, "The refresh rate given for the variable-refresh set is out of range; nothing was written.", null, null, []);
        }

        var report = _displays();
        if (report.Availability != NvidiaAvailability.Available)
        {
            return new(GpuChangeStatus.NotWritten, $"NVIDIA's displays couldn't be read ({report.Availability}); V-Sync is not set on a guess.", null, null, []);
        }

        var active = report.Gpus.SelectMany(g => g.Displays).Where(d => d.Active == true).ToList();
        if (active.Count != 1 || active[0].VrrEnabled != true)
        {
            return new(GpuChangeStatus.NotWritten, active.Count != 1
                ? $"NVIDIA reports {active.Count} active displays; the variable-refresh set's V-Sync is set only with exactly one."
                : "NVIDIA doesn't report variable refresh on for the active display; V-Sync is set only beside G-SYNC that is already on.", null, null, []);
        }

        return null;
    }

    /// <summary>The checks on the driver: the current global profile is the Base Profile, the setting reads cleanly, and the value isn't already set.</summary>
    private static NvidiaChangeOutcome? BeforeWrite(Drs drs, NvidiaChange change, out DrsSettingState? before)
    {
        before = null;
        if (!drs.GlobalIsBase)
        {
            return new(GpuChangeStatus.NotWritten, "NVIDIA's current global profile is not the Base Profile (another global profile was chosen in NVIDIA Control Panel), so a Base Profile value would not apply. Nothing was written.", null, null, []);
        }

        before = DrsRules.Classify(drs.Read(change.Setting.Id), out var problem);
        if (before is null)
        {
            return new(GpuChangeStatus.NotWritten, $"{change.Setting.Label} could not be read cleanly ({problem}); nothing is written on a guess.", null, null, []);
        }

        if (before.Kind != DrsStateKind.Absent && !change.Setting.Allows(before.Value!.Value))
        {
            // Every record Mesura makes must be one its undo accepts (DrsRules.IsTrustworthy): a value the header doesn't allow is not written over.
            var odd = before.Value.Value;
            before = null;
            return new(GpuChangeStatus.NotWritten, $"{change.Setting.Label} holds a value NVIDIA's header doesn't allow ({change.Setting.Describe(odd)}); Mesura doesn't write over a value its undo couldn't put back.", null, null, []);
        }

        if (change.IsVrrSetVsync)
        {
            // Policy 11 §3 at the write itself: V-Sync goes on only beside the frame limit at the cap for this refresh rate, which the set wrote first (a Mesura-written, user value).
            var cap = DisplaySync.Cap(change.VrrSetRefreshHz!.Value);
            var limit = DrsRules.Classify(drs.Read(DrsSettings.FrameRateLimit.Id), out _);
            if (cap is null || !DrsRules.IsAsWritten(limit, (uint)cap.Value))
            {
                var held = before;
                before = null;
                return new(GpuChangeStatus.NotWritten, $"V-Sync is set only beside the frame limit at {cap?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "the cap"} FPS for this display, and the Base Profile's limit is {(limit is null ? "unreadable" : limit.Describe(DrsSettings.FrameRateLimit))}; nothing was written.", held, null, []);
            }
        }

        if (DrsRules.AlreadySet(before, change.Value))
        {
            return new(GpuChangeStatus.NotWritten, $"{change.Setting.Label} is already {change.Setting.Describe(change.Value)} in the Base Profile; nothing to change.", before, null, []);
        }

        return null;
    }

    private string? GpuName()
    {
        var gaming = _roles().Gaming;
        return gaming?.Adapter.Name;
    }

    // ---- undo -------------------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>Puts a change back from its record, only while the setting still holds what Mesura wrote; with <paramref name="apply"/> false it only says what it would do.</summary>
    public NvidiaChangeOutcome Revert(string recordId, bool apply) => Revert(recordId, apply, evenIfChanged: false);

    private NvidiaChangeOutcome Revert(string recordId, bool apply, bool evenIfChanged)
    {
        var record = GpuChangeId.IsValid(recordId) && _store.ReadNvidiaChange(recordId) is { } json ? NvidiaChangeRecord.FromJson(json) : null;
        if (record is null)
        {
            return new(GpuChangeStatus.Failed, $"No readable NVIDIA change '{recordId}'.", null, null, []);
        }

        // P3 audit V-1: the record is a file in the user's folder; before NVAPI is even loaded, it must name a setting Mesura writes, with values the header allows (DrsRules.IsTrustworthy).
        // A refused record is left on disk as it is: it is evidence, not something to consume.
        var trustworthy = DrsRules.IsTrustworthy(record, out var trusted, out var untrusted);
        if (record.Id != recordId || !trustworthy)
        {
            return new(GpuChangeStatus.Failed, $"The NVIDIA change '{recordId}' is not one Mesura can stand behind ({(record.Id != recordId ? "its id differs from its file" : untrusted)}); nothing was changed and the record is left as it is.", null, null, []);
        }

        var setting = trusted!;

        if (record.Status is GpuChangeStatus.Reverted or GpuChangeStatus.NotWritten)
        {
            return new(record.Status, $"Nothing to undo: that change is {record.Status}.", null, record, []);
        }

        // 1.0 F2 (F2-02): one half of the variable-refresh set undone on its own leaves the other in place; said before it is done (policy 11 §6). The window only undoes the set as a whole.
        IReadOnlyList<string> halfNote = record.Set == NvidiaChangeRecord.VrrSet && !evenIfChanged ? [VrrSetHalfNote(setting)] : [];

        DrsSettingState? now;
        using (var drs = Drs.Open(this, out var failure))
        {
            if (drs is null)
            {
                return new(GpuChangeStatus.Failed, failure!, null, record, []);
            }

            // 1.0 F2 (F2-03): a game's change is put back in the profile it was made in, found again by its name; a profile that is gone is never made again (OD-2 = C).
            var handle = drs.BaseProfile;
            if (record.IsGame)
            {
                var (found, profileHandle) = drs.FindProfile(record.Profile);
                if (found != DrsRules.StatusOk || profileHandle == 0)
                {
                    return new(GpuChangeStatus.Failed, $"The driver profile \"{record.Profile}\" could not be found ({DrsRules.StatusName(found)}); nothing was put back, and Mesura does not create profiles.", null, record, []);
                }

                if (profileHandle == drs.BaseProfile || profileHandle == drs.GlobalProfile)
                {
                    return new(GpuChangeStatus.Failed, $"The name \"{record.Profile}\" now finds the driver's global settings, not a game's profile; nothing was put back.", null, record, []);
                }

                handle = profileHandle;
            }

            now = DrsRules.Classify(drs.Read(setting.Id, handle), record.IsGame, out var problem);
            if (now is null)
            {
                return new(GpuChangeStatus.Failed, $"{setting.Label} could not be read cleanly ({problem}); nothing was put back.", null, record, []);
            }

            if (DrsRules.IsRestored(now, record.Before, record.IsGame))
            {
                // The state from before is in place: a run that died before the write (Written), or one already put back by hand.
                if (apply)
                {
                    var settled = record with { Status = record.Status == GpuChangeStatus.Written ? GpuChangeStatus.NotWritten : GpuChangeStatus.Reverted, Detail = $"The state from before is in place ({now.Describe(setting)}); nothing was written.", After = now };
                    _store.WriteNvidiaChange(record.Id, settled.ToJson());
                    return new(settled.Status, settled.Detail!, now, settled, []);
                }

                return new(GpuChangeStatus.NotWritten, "The state from before is already in place; nothing to put back.", now, record, []);
            }

            if (!evenIfChanged && !DrsRules.IsAsWritten(now, record.Requested))
            {
                // Changed since (a .nip import, NVIDIA Control Panel, another tool): the later choice stays (RevertTrust, 06-G.5).
                return new(GpuChangeStatus.NotWritten, $"{setting.Label} was changed after Mesura wrote it (now {now.Describe(setting)}); it is left as it is.", now, record, halfNote);
            }

            var restore = DrsRules.RestoreFor(record.Before);
            var plan = restore.Kind == DrsRestoreKind.SetValue ? $"set it back to {setting.Describe(restore.Value!.Value)}" : "remove Mesura's value, so the driver's default or predefined value applies again";
            if (!apply)
            {
                return new(GpuChangeStatus.NotWritten, $"Would {plan}{(record.IsGame ? $" in the driver profile \"{record.Profile}\"" : string.Empty)}, then read it again in a new session.", now, record, halfNote);
            }

            if (!drs.CanWrite)
            {
                return new(GpuChangeStatus.Failed, "This driver's NVAPI lacks the functions to put the setting back.", now, record, []);
            }

            var status = restore.Kind == DrsRestoreKind.SetValue ? drs.SetDword(setting.Id, restore.Value!.Value, handle) : drs.Delete(setting.Id, handle);
            if (status == DrsRules.StatusOk)
            {
                status = drs.Save();
            }

            if (status != DrsRules.StatusOk)
            {
                return new(GpuChangeStatus.Failed, $"The driver refused to put it back ({DrsRules.StatusName(status)}); the change stays recorded, so undo can try again.", now, record, halfNote);
            }
        }

        var after = ReadFresh(setting.Id, record, out var readProblem);
        var restored = DrsRules.IsRestored(after, record.Before, record.IsGame);
        var kept = record with
        {
            Status = restored ? GpuChangeStatus.Reverted : GpuChangeStatus.RevertIncomplete,
            Detail = (restored ? "Put back; a new session reads the state from before." : "Put back, but a new reading differs from the state before.") + $" Now: {(after is null ? readProblem : after.Describe(setting))}.",
            After = after,
        };
        _store.WriteNvidiaChange(record.Id, kept.ToJson());
        return new(kept.Status, kept.Detail!, after, kept, halfNote);
    }

    /// <summary>1.0 F2 (F2-02, policy 11 §6): what undoing one half of the variable-refresh set alone leaves behind.</summary>
    public static string VrrSetHalfNote(DrsSettingDefinition half)
    {
        ArgumentNullException.ThrowIfNull(half);
        return half.Id == DrsSettings.VerticalSync.Id
            ? "This is one half of the variable-refresh set. Undoing V-Sync alone leaves the frame limit in place without it. To put both back, undo the run in Activity or with mesura windows revert --run <run id>."
            : "This is one half of the variable-refresh set. Undoing the frame limit alone leaves V-Sync forced on without the limit, so a game faster than the display runs into V-Sync's added latency. To put both back, undo the run in Activity or with mesura windows revert --run <run id>.";
    }

    /// <summary>A setting's state in a new NVAPI and DRS session (the independent reading), or <c>null</c> with the reason.</summary>
    private DrsSettingState? ReadFresh(uint settingId, out string? problem)
    {
        using var drs = Drs.Open(this, out var failure);
        if (drs is null)
        {
            problem = failure;
            return null;
        }

        return DrsRules.Classify(drs.Read(settingId), out problem);
    }

    /// <summary>1.0 F2: the independent reading in the profile a record names (the Base Profile, or a game's profile found again by its name), or <c>null</c> with the reason.</summary>
    private DrsSettingState? ReadFresh(uint settingId, NvidiaChangeRecord record, out string? problem)
    {
        if (!record.IsGame)
        {
            return ReadFresh(settingId, out problem);
        }

        using var drs = Drs.Open(this, out var failure);
        if (drs is null)
        {
            problem = failure;
            return null;
        }

        var (found, handle) = drs.FindProfile(record.Profile);
        if (found != DrsRules.StatusOk || handle == 0 || handle == drs.BaseProfile || handle == drs.GlobalProfile)
        {
            problem = $"the profile \"{record.Profile}\" could not be found again ({DrsRules.StatusName(found)})";
            return null;
        }

        return DrsRules.Classify(drs.Read(settingId, handle), gameProfile: true, out problem);
    }

    /// <summary>One NVAPI session with one loaded DRS session and the Base Profile. Closed in order: the DRS session, then NVAPI (<c>NvAPI_Unload</c>).</summary>
    private sealed class Drs : IDisposable
    {
        private readonly NvapiSession _nvapi;
        private readonly nint _destroy;
        private readonly nint _get;
        private readonly nint _set;
        private readonly nint _delete;
        private readonly nint _save;
        private nint _session;

        private Drs(NvapiSession nvapi, nint session, nint destroy, nint get, nint set, nint delete, nint save, nint baseProfile, nint globalProfile)
        {
            _nvapi = nvapi;
            _session = session;
            _destroy = destroy;
            _get = get;
            _set = set;
            _delete = delete;
            _save = save;
            BaseProfile = baseProfile;
            GlobalProfile = globalProfile;
        }

        public nint BaseProfile { get; }

        /// <summary>The driver's current global profile (the Base Profile unless another global profile was chosen in NVIDIA Control Panel).</summary>
        public nint GlobalProfile { get; }

        public bool GlobalIsBase => GlobalProfile == BaseProfile;

        public bool CanWrite => _set != 0 && _delete != 0 && _save != 0;

        public static Drs? Open(NvidiaDrsWriter owner, out string? failure)
        {
            var entry = owner._entry();
            if (entry is null)
            {
                failure = "No NVIDIA driver with NVAPI here (nvapi64.dll is missing or unusable); nothing was written.";
                return null;
            }

            var nvapi = NvapiSession.TryOpen(entry, out var openFailure, out var status);
            if (nvapi is null)
            {
                failure = $"NVAPI would not start ({openFailure}, {DrsRules.StatusName(status)}); nothing was written.";
                return null;
            }

            var create = nvapi.Function(IdDrsCreate);
            var destroy = nvapi.Function(IdDrsDestroy);
            var load = nvapi.Function(IdDrsLoad);
            var baseFunction = nvapi.Function(IdDrsBase);
            var global = nvapi.Function(IdDrsGlobal);
            var get = nvapi.Function(IdDrsGetSetting);
            if (create == 0 || destroy == 0 || load == 0 || baseFunction == 0 || global == 0 || get == 0)
            {
                nvapi.Dispose();
                failure = "This driver's NVAPI lacks a driver-settings (DRS) function Mesura needs; nothing was written.";
                return null;
            }

            nint session = 0;
            var created = ((delegate* unmanaged[Cdecl]<nint*, int>)create)(&session);
            if (created != DrsRules.StatusOk || session == 0)
            {
                nvapi.Dispose();
                failure = $"The driver-settings session could not be opened ({DrsRules.StatusName(created)}).";
                return null;
            }

            var loaded = ((delegate* unmanaged[Cdecl]<nint, int>)load)(session);
            nint baseProfile = 0, globalProfile = 0;
            var gotBase = loaded == DrsRules.StatusOk ? ((delegate* unmanaged[Cdecl]<nint, nint*, int>)baseFunction)(session, &baseProfile) : loaded;
            var gotGlobal = gotBase == DrsRules.StatusOk ? ((delegate* unmanaged[Cdecl]<nint, nint*, int>)global)(session, &globalProfile) : gotBase;
            if (gotGlobal != DrsRules.StatusOk || baseProfile == 0)
            {
                _ = ((delegate* unmanaged[Cdecl]<nint, int>)destroy)(session);
                nvapi.Dispose();
                failure = $"The driver's settings or its Base Profile could not be loaded ({DrsRules.StatusName(gotGlobal)}).";
                return null;
            }

            // The write functions are asked for here and nowhere else; no profile, application or reset function is ever asked for.
            failure = null;
            return new Drs(nvapi, session, destroy, get, nvapi.Function(IdDrsSetSetting), nvapi.Function(IdDrsDeleteProfileSetting), nvapi.Function(IdDrsSave), baseProfile, globalProfile);
        }

        public DrsRawReading Read(uint settingId) => Read(settingId, BaseProfile);

        /// <summary><c>NvAPI_DRS_GetSetting</c> on one profile (the Base Profile, or 1.0 F2 a game's existing profile).</summary>
        public DrsRawReading Read(uint settingId, nint profile)
        {
            var buffer = (byte*)NativeMemory.AllocZeroed(SettingSize);
            try
            {
                *(uint*)buffer = SettingVersion;
                var status = ((delegate* unmanaged[Cdecl]<nint, nint, uint, byte*, int>)_get)(_session, profile, settingId, buffer);
                return status != DrsRules.StatusOk
                    ? new DrsRawReading(status, -1, -1, false, 0)
                    : new DrsRawReading(status, *(int*)(buffer + SettingTypeOffset), *(int*)(buffer + SettingLocationOffset), *(uint*)(buffer + SettingIsPredefinedOffset) != 0,
                        *(uint*)(buffer + SettingCurrentValueOffset));
            }
            finally
            {
                NativeMemory.Free(buffer);
            }
        }

        /// <summary><c>NvAPI_DRS_SetSetting</c> of a DWORD on the Base Profile (in the session; nothing is kept until <see cref="Save"/>).</summary>
        public int SetDword(uint settingId, uint value) => SetDword(settingId, value, BaseProfile);

        /// <summary><c>NvAPI_DRS_SetSetting</c> of a DWORD on one existing profile (in the session; nothing is kept until <see cref="Save"/>).</summary>
        public int SetDword(uint settingId, uint value, nint profile)
        {
            var buffer = (byte*)NativeMemory.AllocZeroed(SettingSize);
            try
            {
                *(uint*)buffer = SettingVersion;
                *(uint*)(buffer + SettingIdOffset) = settingId;
                *(int*)(buffer + SettingTypeOffset) = DrsRules.DwordType;
                *(uint*)(buffer + SettingCurrentValueOffset) = value;
                return ((delegate* unmanaged[Cdecl]<nint, nint, byte*, int>)_set)(_session, profile, buffer);
            }
            finally
            {
                NativeMemory.Free(buffer);
            }
        }

        /// <summary><c>NvAPI_DRS_DeleteProfileSetting</c>: removes this one setting's value from the Base Profile (never the profile).</summary>
        public int Delete(uint settingId) => Delete(settingId, BaseProfile);

        /// <summary><c>NvAPI_DRS_DeleteProfileSetting</c> on one existing profile: removes this one setting's value from it (never the profile).</summary>
        public int Delete(uint settingId, nint profile) => ((delegate* unmanaged[Cdecl]<nint, nint, uint, int>)_delete)(_session, profile, settingId);

        /// <summary>
        /// 1.0 F2 (F2-03): the profile the driver applies to a program, by its full path (<c>NvAPI_DRS_FindApplicationByName</c>), with the profile's name and programs. Only an OK answer that names a
        /// profile other than the Base and the current global profile is usable; every other answer says why not, and nothing is ever created in its place.
        /// </summary>
        public (NvidiaGameProfile Profile, nint Handle) FindGame(string path)
        {
            var find = _nvapi.Function(IdDrsFindApplicationByName);
            var info = _nvapi.Function(IdDrsGetProfileInfo);
            if (find == 0 || info == 0)
            {
                return (new NvidiaGameProfile(NvidiaGameProfileKind.Unreadable, path, null, null, null, [], "this driver's NVAPI lacks FindApplicationByName or GetProfileInfo"), 0);
            }

            var name = (byte*)NativeMemory.AllocZeroed(UnicodeStringBytes);
            var app = (byte*)NativeMemory.AllocZeroed(ApplicationSize);
            try
            {
                PutString(name, path);
                *(uint*)app = ApplicationVersion;
                nint handle = 0;
                var status = ((delegate* unmanaged[Cdecl]<nint, byte*, nint*, byte*, int>)find)(_session, name, &handle, app);
                var kind = NvidiaGameProfiles.KindOf(status);
                if (kind != NvidiaGameProfileKind.Found)
                {
                    return (new NvidiaGameProfile(kind, path, null, null, null, [], DrsRules.StatusName(status)), 0);
                }

                if (handle == 0)
                {
                    return (new NvidiaGameProfile(NvidiaGameProfileKind.Unreadable, path, null, null, null, [], "OK without a profile"), 0);
                }

                if (handle == BaseProfile || handle == GlobalProfile)
                {
                    return (new NvidiaGameProfile(NvidiaGameProfileKind.NotPerGame, path, null, null, null, [], "OK, the global settings"), 0);
                }

                var (infoStatus, profileName, predefined, count) = ProfileInfo(info, handle);
                if (infoStatus != DrsRules.StatusOk || profileName is not { Length: > 0 })
                {
                    return (new NvidiaGameProfile(NvidiaGameProfileKind.Unreadable, path, null, null, null, [], $"GetProfileInfo {DrsRules.StatusName(infoStatus)}"), 0);
                }

                return (new NvidiaGameProfile(NvidiaGameProfileKind.Found, path, profileName, predefined, (int)count, Applications(handle, count), "OK"), handle);
            }
            finally
            {
                NativeMemory.Free(name);
                NativeMemory.Free(app);
            }
        }

        /// <summary>1.0 F2: an existing profile by its exact name (<c>NvAPI_DRS_FindProfileByName</c>), for an undo; the status and the handle (0 when not found).</summary>
        public (int Status, nint Handle) FindProfile(string profileName)
        {
            var find = _nvapi.Function(IdDrsFindProfileByName);
            if (find == 0 || profileName.Length is 0 or > NvidiaGameProfiles.MaxName)
            {
                return (find == 0 ? -3 : -5, 0);
            }

            var name = (byte*)NativeMemory.AllocZeroed(UnicodeStringBytes);
            try
            {
                PutString(name, profileName);
                nint handle = 0;
                var status = ((delegate* unmanaged[Cdecl]<nint, byte*, nint*, int>)find)(_session, name, &handle);
                return (status, status == DrsRules.StatusOk ? handle : 0);
            }
            finally
            {
                NativeMemory.Free(name);
            }
        }

        private (int Status, string? Name, bool Predefined, uint Count) ProfileInfo(nint info, nint profile)
        {
            var buffer = (byte*)NativeMemory.AllocZeroed(ProfileSize);
            try
            {
                *(uint*)buffer = ProfileVersion;
                var status = ((delegate* unmanaged[Cdecl]<nint, nint, byte*, int>)info)(_session, profile, buffer);
                return status != DrsRules.StatusOk ? (status, null, false, 0)
                    : (status, GetString(buffer + ProfileNameOffset), *(uint*)(buffer + ProfileIsPredefinedOffset) != 0, *(uint*)(buffer + ProfileAppCountOffset));
            }
            finally
            {
                NativeMemory.Free(buffer);
            }
        }

        /// <summary>The profile's programs (<c>NvAPI_DRS_EnumApplications</c>, one at a time), as far as they read; the profile's own count is reported beside them.</summary>
        private List<NvidiaProfileApplication> Applications(nint profile, uint count)
        {
            var list = new List<NvidiaProfileApplication>();
            var enumerate = _nvapi.Function(IdDrsEnumApplications);
            if (enumerate == 0)
            {
                return list;
            }

            var buffer = (byte*)NativeMemory.AllocZeroed(ApplicationSize);
            try
            {
                for (uint i = 0; i < Math.Min(count, MaxListedApplications); i++)
                {
                    NativeMemory.Clear(buffer, ApplicationSize);
                    *(uint*)buffer = ApplicationVersion;
                    uint one = 1;
                    if (((delegate* unmanaged[Cdecl]<nint, nint, uint, uint*, byte*, int>)enumerate)(_session, profile, i, &one, buffer) != DrsRules.StatusOk || one != 1)
                    {
                        break;
                    }

                    if (GetString(buffer + ApplicationNameOffset) is { Length: > 0 } appName)
                    {
                        list.Add(new NvidiaProfileApplication(appName, GetString(buffer + ApplicationFriendlyNameOffset) is { Length: > 0 } friendly ? friendly : null,
                            *(uint*)(buffer + ApplicationIsPredefinedOffset) != 0));
                    }
                }
            }
            finally
            {
                NativeMemory.Free(buffer);
            }

            return list;
        }

        private static void PutString(byte* target, string text)
        {
            var chars = (char*)target;
            for (var i = 0; i < Math.Min(text.Length, NvidiaGameProfiles.MaxName); i++)
            {
                chars[i] = text[i];
            }
        }

        private static string? GetString(byte* source)
        {
            var chars = (char*)source;
            var length = 0;
            while (length < NvidiaGameProfiles.MaxName && chars[length] != '\0')
            {
                length++;
            }

            return length == 0 ? null : new string(chars, 0, length);
        }

        /// <summary><c>NvAPI_DRS_SaveSettings</c>: keeps the session's changes.</summary>
        public int Save() => ((delegate* unmanaged[Cdecl]<nint, int>)_save)(_session);

        public void Dispose()
        {
            if (_session != 0)
            {
                _ = ((delegate* unmanaged[Cdecl]<nint, int>)_destroy)(_session);
                _session = 0;
            }

            _nvapi.Dispose();
        }
    }
}
