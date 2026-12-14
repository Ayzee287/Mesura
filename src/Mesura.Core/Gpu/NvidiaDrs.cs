using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mesura.Core.GpuControl;

/// <summary>
/// One NVIDIA driver setting of the 1.0 core (research 02-C.5, final audit 12 §7 P3): its public DRS id from NVIDIA's <c>NvApiDriverSettings.h</c>, the values the header allows, and whether 1.0 P3 may
/// write it from the command line. Every value here is from the public header; no undocumented id is ever used (the Low Latency "Ultra" mode has none and is not offered).
/// </summary>
/// <param name="Key">The word the command line uses (<c>power-mode</c>).</param>
/// <param name="Named">The header's named values (name → value); a value outside <see cref="Min"/>..<see cref="Max"/> that isn't named is refused.</param>
/// <param name="Writable">Whether P3 writes it. V-Sync is read only here: the owner's P3 brief allows no global V-Sync change, and policy 11 writes it only inside the VRR set (P6).</param>
public sealed record DrsSettingDefinition(string Key, uint Id, string Label, uint Min, uint Max, IReadOnlyDictionary<string, uint> Named, uint DriverDefault, bool Writable, string Note)
{
    /// <summary>Whether a value is one the header allows for this setting.</summary>
    public bool Allows(uint value) => (value >= Min && value <= Max) || Named.Values.Contains(value);

    /// <summary>A value in the header's words where it has one (<c>PREFER_MAX (1)</c>), else the number.</summary>
    public string Describe(uint value) =>
        Named.FirstOrDefault(n => n.Value == value) is { Key: { } name } ? string.Create(CultureInfo.InvariantCulture, $"{name} ({value})") : value.ToString(CultureInfo.InvariantCulture);

    /// <summary>A value typed on the command line: a named value (case does not matter), a decimal number or <c>0x</c> hexadecimal; <c>null</c> when it is none of those or not allowed.</summary>
    public uint? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var word = text.Trim();
        var named = Named.FirstOrDefault(n => n.Key.Equals(word, StringComparison.OrdinalIgnoreCase));
        if (named.Key is not null)
        {
            return named.Value;
        }

        var parsed = word.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? uint.TryParse(word[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex) ? hex : (uint?)null
            : uint.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
        return parsed is { } value && Allows(value) ? value : null;
    }
}

/// <summary>The five NVIDIA settings of the 1.0 core (02-C.5), with OD-6's values for Maximum.</summary>
public static class DrsSettings
{
    /// <summary>NVIDIA's PCI vendor id.</summary>
    public const int NvidiaVendorId = 0x10DE;

    public static readonly DrsSettingDefinition PowerMode = new("power-mode", 0x1057EB71, "Power management mode", 0, 5,
        new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase)
        {
            ["ADAPTIVE"] = 0, ["PREFER_MAX"] = 1, ["DRIVER_CONTROLLED"] = 2, ["PREFER_CONSISTENT_PERFORMANCE"] = 3, ["PREFER_MIN"] = 4, ["OPTIMAL_POWER"] = 5,
        }, 5, Writable: true,
        "PREFER_MAX keeps the GPU's clocks up in 3D: more power, heat and, on a laptop, battery drain. No frame-rate or latency gain is promised.");

    public static readonly DrsSettingDefinition LowLatency = new("low-latency", 0x007BA09E, "Maximum pre-rendered frames (Low Latency)", 0, 255,
        new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase) { ["APP_CONTROLLED"] = 0 }, 0, Writable: true,
        "1 is Low Latency On, the strongest public value (Ultra has no public id and is never used). Reflex overrides it; it can hurt when the CPU is the limit. No gain is promised.");

    public static readonly DrsSettingDefinition FrameRateLimit = new("frame-limit", 0x10835002, "Frame Rate Limiter", 0, 0x3FF,
        new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase) { ["DISABLED"] = 0 }, 0, Writable: true,
        "One limit for every game and display. Policy 11 sets it only as part of the variable-refresh set (P6); here it is a manual setting.");

    public static readonly DrsSettingDefinition VerticalSync = new("vsync", 0x00A879CF, "Vertical Sync", 1, 0,
        new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase)
        {
            ["PASSIVE"] = 0x60925292, ["FORCEOFF"] = 0x08416747, ["FORCEON"] = 0x47814940, ["FLIPINTERVAL2"] = 0x32610244, ["FLIPINTERVAL3"] = 0x71271021, ["FLIPINTERVAL4"] = 0x13245256,
            ["VIRTUAL"] = 0x18888888,
        }, 0x60925292, Writable: false,
        "V-Sync is changed only as part of the variable-refresh set (policy 11, P6), and never forced off globally.");

    public static readonly DrsSettingDefinition ShaderCacheSize = new("shader-cache-size", 0x00AC8497, "Shader disk cache maximum size", 0, 0xFFFFFFFF,
        new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase) { ["UNLIMITED"] = 0xFFFFFFFF }, 0x4000, Writable: true,
        "UNLIMITED lets the cache grow without the driver's limit; it uses disk space. The header does not name the unit of other values.");

    public static IReadOnlyList<DrsSettingDefinition> Core { get; } = [PowerMode, LowLatency, FrameRateLimit, VerticalSync, ShaderCacheSize];

    /// <summary>OD-6 = C: what Maximum sets in the Base Profile on every NVIDIA PC, laptops included (applied by presets in P6; P3 offers them as command-line settings).</summary>
    public static IReadOnlyList<(DrsSettingDefinition Setting, uint Value)> MaximumOd6 { get; } = [(PowerMode, 1), (LowLatency, 1)];

    /// <summary>
    /// 1.0 F2 (F2-03, OD-2 = C): the settings Mesura may write into an existing driver profile of one game. Only the two Base Profile settings of OD-6 that act per program and have no coordination
    /// rule: the frame rate limiter and V-Sync are written only inside the variable-refresh set of policy 11 (OD-3: both or neither, never a limit without VRR, never V-Sync off), so they are not
    /// offered per game, and the shader cache size stays global (research 02-C.5, audit Q-1).
    /// </summary>
    public static IReadOnlyList<DrsSettingDefinition> PerGame { get; } = [PowerMode, LowLatency];

    public static DrsSettingDefinition? PerGameByKey(string? key) => PerGame.FirstOrDefault(s => s.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    public static DrsSettingDefinition? ByKey(string? key) => Core.FirstOrDefault(s => s.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    public static DrsSettingDefinition? ById(uint id) => Core.FirstOrDefault(s => s.Id == id);
}

/// <summary>Where a setting's value comes from on the Base Profile before Mesura writes it (research 02-C.2).</summary>
public enum DrsStateKind
{
    /// <summary>Not set anywhere: <c>NVAPI_SETTING_NOT_FOUND</c>; the driver's own default applies.</summary>
    Absent,

    /// <summary>Set explicitly (by the user, NVIDIA Control Panel, Profile Inspector, a <c>.nip</c> import or Mesura).</summary>
    UserValue,

    /// <summary>NVIDIA's predefined value in this profile.</summary>
    PredefinedHere,

    /// <summary>Not in this profile; the value seen comes from another (global or default) profile.</summary>
    Inherited,
}

/// <summary>A setting's state as read (<c>NvAPI_DRS_GetSetting</c>): its kind and, unless absent, the DWORD value and the driver's location code.</summary>
public sealed record DrsSettingState(DrsStateKind Kind, uint? Value, int? Location)
{
    public static readonly DrsSettingState Absent = new(DrsStateKind.Absent, null, null);

    public static DrsSettingState User(uint value) => new(DrsStateKind.UserValue, value, 0);

    /// <summary>The value the driver applies, if the profile or an inherited one gives it (an absent setting is the driver's default, which this state doesn't know).</summary>
    public uint? Effective => Kind == DrsStateKind.Absent ? null : Value;

    public string Describe(DrsSettingDefinition setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        return Kind switch
        {
            DrsStateKind.Absent => "not set (the driver's default applies)",
            DrsStateKind.UserValue => $"{setting.Describe(Value ?? 0)}, set outside the driver's defaults",
            DrsStateKind.PredefinedHere => $"{setting.Describe(Value ?? 0)}, NVIDIA's predefined value",
            _ => $"{setting.Describe(Value ?? 0)}, inherited from another profile (the global or Base Profile, or the driver's default)",
        };
    }
}

/// <summary>What <c>NvAPI_DRS_GetSetting</c> answered, before it is classified.</summary>
/// <param name="Type">The setting type code (0 = DWORD).</param>
/// <param name="Location">The location code: 0 current profile, 1 global, 2 Base, 3 driver default.</param>
public sealed record DrsRawReading(int Status, int Type, int Location, bool IsCurrentPredefined, uint CurrentValue);

/// <summary>
/// The pure rules of the NVIDIA writer (02-C.2, 06-G.4/G.5): how a reading becomes a state, whether a write is needed, how a change is undone and whether it may be. No driver here; the writer in the
/// setup component calls them.
/// </summary>
public static class DrsRules
{
    public const int StatusOk = 0;
    public const int StatusSettingNotFound = -160;
    public const int DwordType = 0;

    /// <summary>A reading of the Base Profile as a state, or <c>null</c> with the reason when it is anything Mesura doesn't write over (an error, a non-DWORD setting).</summary>
    public static DrsSettingState? Classify(DrsRawReading reading, out string? problem) => Classify(reading, gameProfile: false, out problem);

    /// <summary>
    /// A reading as a state. On the Base Profile itself the current (0) and Base (2) locations are "here"; on a game's profile (1.0 F2, <paramref name="gameProfile"/>) only the current profile (0)
    /// is: a value from the global (1), Base (2) or default (3) profile is inherited, and Mesura's own write there makes a user value at location 0 (research 02-C.2).
    /// </summary>
    public static DrsSettingState? Classify(DrsRawReading reading, bool gameProfile, out string? problem)
    {
        ArgumentNullException.ThrowIfNull(reading);
        problem = null;
        if (reading.Status == StatusSettingNotFound)
        {
            return DrsSettingState.Absent;
        }

        if (reading.Status != StatusOk)
        {
            problem = $"the driver answered {StatusName(reading.Status)} when the setting was read";
            return null;
        }

        if (reading.Type != DwordType)
        {
            problem = $"the setting is not a DWORD (type {reading.Type.ToString(CultureInfo.InvariantCulture)}), so Mesura doesn't write it";
            return null;
        }

        // Read on the Base Profile itself: the current profile (0) or the Base (2) is "here"; global (1) or default (3) means the value is inherited. On a game's profile only 0 is "here".
        var here = gameProfile ? reading.Location == 0 : reading.Location is 0 or 2;
        var kind = !here ? DrsStateKind.Inherited : reading.IsCurrentPredefined ? DrsStateKind.PredefinedHere : DrsStateKind.UserValue;
        return new DrsSettingState(kind, reading.CurrentValue, reading.Location);
    }

    /// <summary>Whether writing <paramref name="wanted"/> would change anything: only a user value already equal to it is "already set" (Mesura's write makes a user value).</summary>
    public static bool AlreadySet(DrsSettingState before, uint wanted)
    {
        ArgumentNullException.ThrowIfNull(before);
        return before.Kind == DrsStateKind.UserValue && before.Value == wanted;
    }

    /// <summary>Whether a fresh reading shows exactly what Mesura wrote (a user value with the written value).</summary>
    public static bool IsAsWritten(DrsSettingState? now, uint written) => now is { Kind: DrsStateKind.UserValue } && now.Value == written;

    /// <summary>Whether a fresh reading shows the state from before (same kind and, unless absent, the same value).</summary>
    public static bool IsAsBefore(DrsSettingState? now, DrsSettingState before)
    {
        ArgumentNullException.ThrowIfNull(before);
        return now is not null && now.Kind == before.Kind && (before.Kind == DrsStateKind.Absent || now.Value == before.Value);
    }

    /// <summary>
    /// Whether a fresh reading after an undo shows the state from before. As <see cref="IsAsBefore"/>, except that on a game's profile (1.0 F2) a value inherited before is restored when it is
    /// inherited again: removing Mesura's value is the whole of the restore, and the value it inherits is the other profile's, which Mesura did not write and may have changed since.
    /// </summary>
    public static bool IsRestored(DrsSettingState? now, DrsSettingState before, bool gameProfile)
    {
        ArgumentNullException.ThrowIfNull(before);
        return gameProfile && before.Kind == DrsStateKind.Inherited ? now is { Kind: DrsStateKind.Inherited } : IsAsBefore(now, before);
    }

    /// <summary>
    /// How a change is put back (02-C.2): a user value from before is written again (<c>SetSetting</c>); absent, predefined or inherited goes back by removing Mesura's value
    /// (<c>DeleteProfileSetting</c>, documented as "deletes a setting or sets it back to predefined value"). Never a profile reset.
    /// </summary>
    public static DrsRestore RestoreFor(DrsSettingState before)
    {
        ArgumentNullException.ThrowIfNull(before);
        return before.Kind == DrsStateKind.UserValue ? new DrsRestore(DrsRestoreKind.SetValue, before.Value) : new DrsRestore(DrsRestoreKind.DeleteSetting, null);
    }

    /// <summary>
    /// Whether a change record may drive an undo (1.0 P3 audit V-1). A record is a file in the user's folder and an undo may run elevated, so nothing in it is trusted: the setting is looked up
    /// by its id in the catalog (<see cref="DrsSettings"/>), never taken from the record, and must be one Mesura writes; the record's own name for it must agree; the profile is the Base Profile;
    /// every state and status is a defined one; the value Mesura wrote and the value from before are values NVIDIA's header allows for that setting (an undo writes the value from before back),
    /// and the state from before is well formed (absent has no value, every other state has one). The same idea as <c>RevertTrust</c> for the Windows history (0.8).
    /// </summary>
    /// <param name="setting">The catalog's own definition of the setting, when the record is valid.</param>
    public static bool IsTrustworthy(NvidiaChangeRecord? record, out DrsSettingDefinition? setting, out string? problem)
    {
        setting = null;
        problem = null;
        if (record is null || record.Before is null || record.Profile is null)
        {
            problem = "the record can't be read";
            return false;
        }

        if (!Mesura.Core.Windows.GpuChangeId.IsValid(record.Id) || !record.Id.EndsWith("-gpu-nvidia", StringComparison.Ordinal))
        {
            problem = "its id is not an NVIDIA change id";
            return false;
        }

        if (DrsSettings.ById(record.SettingId) is not { } known)
        {
            problem = string.Create(CultureInfo.InvariantCulture, $"setting 0x{record.SettingId:X8} is not one of Mesura's NVIDIA settings");
            return false;
        }

        if (!string.Equals(record.Setting, known.Key, StringComparison.Ordinal))
        {
            problem = $"it names the setting '{record.Setting}' but carries the id of {known.Key}";
            return false;
        }

        if (string.Equals(record.Profile, NvidiaChangeRecord.BaseProfile, StringComparison.Ordinal) && record.Application is not null)
        {
            problem = "it names a program but the Base Profile, which is no program's own";
            return false;
        }

        if (record.IsGame)
        {
            // 1.0 F2 (F2-03, OD-2 = C): a change in an existing game profile: only a per-game setting, never part of a set, with the profile's name and the full path it was found by.
            if (DrsSettings.PerGame.All(p => p.Id != known.Id) || record.Set is not null)
            {
                problem = $"{known.Label} is not a setting Mesura writes into a game's driver profile";
                return false;
            }

            if (record.Profile.Length is 0 or > NvidiaGameProfiles.MaxName || record.Profile.Any(char.IsControl) || !NvidiaGameProfiles.IsFullExePath(record.Application))
            {
                problem = $"it names the profile '{record.Profile}' without the full path of the program the driver applies it to; Mesura writes only the Base Profile, or a game's existing profile found by that path";
                return false;
            }
        }
        if (!known.Writable && !(known.Id == DrsSettings.VerticalSync.Id && record.Set == NvidiaChangeRecord.VrrSet && record.Requested == DrsSettings.VerticalSync.Named["FORCEON"]))
        {
            // 1.0 P6: V-Sync has a record only as the variable-refresh set's half (Set "vrr"), and only ever as FORCEON; any other V-Sync record is not Mesura's.
            problem = $"{known.Label} is read only outside the variable-refresh set, where Mesura only ever sets it on: no record of Mesura's can name it otherwise";
            return false;
        }


        if (!Enum.IsDefined(record.Status) || !Enum.IsDefined(record.Before.Kind) || (record.After is { } after && !Enum.IsDefined(after.Kind)))
        {
            problem = "it holds a state or status that doesn't exist";
            return false;
        }

        if (!known.Allows(record.Requested))
        {
            problem = string.Create(CultureInfo.InvariantCulture, $"the value it says Mesura wrote ({record.Requested}) is not one NVIDIA's header allows for {known.Label}");
            return false;
        }

        if (record.Before.Kind == DrsStateKind.Absent ? record.Before.Value is not null : record.Before.Value is not { } was || !known.Allows(was))
        {
            problem = $"its state from before is malformed or holds a value NVIDIA's header doesn't allow for {known.Label}";
            return false;
        }

        setting = known;
        return true;
    }

    public static string StatusName(int status) => status switch
    {
        0 => "OK",
        -1 => "ERROR",
        -3 => "NO_IMPLEMENTATION",
        -5 => "INVALID_ARGUMENT",
        -6 => "NVIDIA_DEVICE_NOT_FOUND",
        -9 => "INCOMPATIBLE_STRUCT_VERSION",
        -137 => "INVALID_USER_PRIVILEGE (administrator rights are needed)",
        -157 => "ERROR_DRIVER_RELOAD_REQUIRED",
        -158 => "SET_NOT_ALLOWED",
        -160 => "SETTING_NOT_FOUND",
        -163 => "PROFILE_NOT_FOUND",
        -164 => "PROFILE_NAME_IN_USE",
        -166 => "EXECUTABLE_NOT_FOUND",
        -167 => "EXECUTABLE_ALREADY_IN_USE",
        -168 => "DATATYPE_MISMATCH",
        -182 => "EXECUTABLE_PATH_IS_AMBIGUOUS",
        _ => $"status {status.ToString(CultureInfo.InvariantCulture)}",
    };
}

public enum DrsRestoreKind
{
    SetValue,
    DeleteSetting,
}

public sealed record DrsRestore(DrsRestoreKind Kind, uint? Value);

/// <summary>
/// One NVIDIA setting change, kept on disk before the driver is touched (the P2 rule: record first, then write), so it can be undone even if the process dies half way. Profile is the Base
/// Profile, or (1.0 F2, F2-03) the name of the existing driver profile the driver applies to <see cref="Application"/>, the full path it was found by (OD-2 = C: no profile or application is ever
/// created). A record without <see cref="Application"/> is a Base Profile record, as every record before 1.0 F2 is.
/// </summary>
public sealed record NvidiaChangeRecord(
    string Id,
    DateTimeOffset CreatedUtc,
    string Setting,
    uint SettingId,
    string Profile,
    string? GpuName,
    uint Requested,
    DrsSettingState Before,
    GpuChangeStatus Status,
    string? Detail,
    DrsSettingState? After,
    string? Set = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Application = null)
{
    public const string BaseProfile = "Base Profile";

    /// <summary>1.0 F2: whether this change was made in a game's existing driver profile rather than the Base Profile.</summary>
    [JsonIgnore]
    public bool IsGame => !string.Equals(Profile, BaseProfile, StringComparison.Ordinal) || Application is not null;

    /// <summary>1.0 P6: the <see cref="Set"/> of a change made as part of the variable-refresh set (policy 11), the only place V-Sync is ever written.</summary>
    public const string VrrSet = "vrr";

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public static NvidiaChangeRecord? FromJson(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<NvidiaChangeRecord>(json, Options) is { Before: not null } record && Mesura.Core.Windows.GpuChangeId.IsValid(record.Id) ? record : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
