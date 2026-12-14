namespace Mesura.Core.Windows;

/// <summary>
/// A GPU driver setting an operation sets: which maker, which feature, whether it is to be on and, for a setting with a value, which value (0.6: <c>amd</c> + <c>antilag</c>, the original Anti-Lag;
/// 1.0 P6: the NVIDIA Base Profile settings of P3 and the AMD settings of P4, see <see cref="Allowed"/>). The values never say how to write: the setup component's writers do (record first, a separate
/// reading, rollback), and the operation only names the setting. <see cref="VrrCap"/> is a value the engine works out at the write from a fresh reading of the display (policy 11 §2).
/// </summary>
public sealed record GpuSetting(string Vendor, string Feature, bool Enabled, string? Value = null)
{
    public const string Amd = "amd";

    public const string Nvidia = "nvidia";

    public const string AntiLag = "antilag";

    /// <summary>AMD's frame rate target control (P4).</summary>
    public const string FrameRateTarget = "frtc";

    /// <summary>AMD SmartAccess Memory (P4).</summary>
    public const string SmartAccessMemory = "sam";

    /// <summary>AMD FreeSync on the display the gaming GPU drives (P4).</summary>
    public const string FreeSync = "freesync";

    /// <summary>The value worked out at the write: <c>floor(r − r²/3600)</c> for the refresh rate r of the one active display (policy 11 §2, <see cref="Mesura.Core.GpuControl.DisplaySync.Cap"/>).</summary>
    public const string VrrCap = "vrr-cap";

    /// <summary>
    /// Every setting the catalog may name, exactly (vendor, feature, on, value): nothing else reaches a writer. The NVIDIA keys are those of <c>DrsSettings</c> (public header ids, P3); V-Sync only as
    /// <c>FORCEON</c> and only beside the frame limit at <see cref="VrrCap"/> in one operation (policy 11 §3, checked by the catalog); Ultra and every image-quality setting are absent (OD-4, OD-6).
    /// </summary>
    public static readonly IReadOnlyList<GpuSetting> Allowed =
    [
        new(Amd, AntiLag, true), new(Amd, AntiLag, false),
        new(Amd, FrameRateTarget, true, VrrCap),
        new(Amd, SmartAccessMemory, true),
        new(Amd, FreeSync, true),
        new(Nvidia, "power-mode", true, "PREFER_MAX"),
        new(Nvidia, "low-latency", true, "1"),
        new(Nvidia, "shader-cache-size", true, "UNLIMITED"),
        new(Nvidia, "frame-limit", true, VrrCap),
        new(Nvidia, "vsync", true, "FORCEON"),
    ];

    /// <summary>The pairs the 0.6 Anti-Lag path writes (the writer's own check for that path).</summary>
    public static bool IsAllowed(string vendor, string feature) =>
        vendor.Equals(Amd, StringComparison.OrdinalIgnoreCase) && feature.Equals(AntiLag, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the catalog may name this setting (vendor, feature, on and value exactly as in <see cref="Allowed"/>).</summary>
    public static bool IsAllowed(GpuSetting setting) =>
        setting is not null && Allowed.Any(a => a.Vendor.Equals(setting.Vendor, StringComparison.OrdinalIgnoreCase) && a.Feature.Equals(setting.Feature, StringComparison.OrdinalIgnoreCase)
            && a.Enabled == setting.Enabled && string.Equals(a.Value, setting.Value, StringComparison.OrdinalIgnoreCase));

    public bool IsNvidia => Vendor.Equals(Nvidia, StringComparison.OrdinalIgnoreCase);

    public bool IsAntiLag => Vendor.Equals(Amd, StringComparison.OrdinalIgnoreCase) && Feature.Equals(AntiLag, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the value is worked out at the write from the display (<see cref="VrrCap"/>).</summary>
    public bool Computed => string.Equals(Value, VrrCap, StringComparison.OrdinalIgnoreCase);

    /// <summary>The words used for this setting in messages.</summary>
    public string Label => Feature.ToLowerInvariant() switch
    {
        AntiLag => "Anti-Lag",
        FrameRateTarget => "the frame rate target",
        SmartAccessMemory => "SmartAccess Memory",
        FreeSync => "FreeSync",
        "power-mode" => "the power management mode",
        "low-latency" => "Low Latency (pre-rendered frames)",
        "shader-cache-size" => "the shader cache size",
        "frame-limit" => "the frame rate limiter",
        "vsync" => "V-Sync",
        _ => Feature,
    };

    public string Target => $"{Vendor} {Feature}";

    /// <summary>
    /// The state the setting is in once written, in the words a reading uses (<see cref="GpuFeatureReading.State"/>): <c>on</c>/<c>off</c> for a switch, <c>on:&lt;fps&gt;</c> for AMD's frame rate
    /// target, <c>user:&lt;value&gt;</c> for an NVIDIA Base Profile value (Mesura's write makes a user value). <paramref name="cap"/> is the worked-out value for <see cref="VrrCap"/>; <c>null</c> when
    /// it is needed and unknown.
    /// </summary>
    public string? DesiredState(int? cap)
    {
        if (IsNvidia)
        {
            var definition = Mesura.Core.GpuControl.DrsSettings.ByKey(Feature);
            uint? value = Computed ? (cap is { } c and > 0 ? (uint)c : null) : definition?.Parse(Value);
            return value is { } v ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"user:{v}") : null;
        }

        if (Feature.Equals(FrameRateTarget, StringComparison.OrdinalIgnoreCase) && Enabled)
        {
            return cap is { } fps and > 0 ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"on:{fps}") : null;
        }

        return Enabled ? "on" : "off";
    }
}

/// <summary>
/// One GPU write the engine hands to the setup component (1.0 P6): the setting, the GPU index from the reading the engine just took, the value worked out for it (NVIDIA's value, AMD's frame rate),
/// the display for a display setting, and, for the variable-refresh set, the refresh rate the cap was worked out for (NVIDIA's writer checks V-Sync against it).
/// </summary>
public sealed record GpuWriteRequest(string Vendor, string Feature, int GpuIndex, bool Enabled, uint? Value, int? DisplayIndex, double? VrrRefreshHz);

/// <summary>Whether a GPU driver could be asked about a switch.</summary>
public enum GpuAvailability
{
    /// <summary>The driver answered.</summary>
    Available,

    /// <summary>No adapter of that maker is installed.</summary>
    NoAdapter,

    /// <summary>An adapter of that maker is installed but its driver offers no way to read the switch (no ADLX).</summary>
    NoDriver,

    /// <summary>The driver is there but did not answer.</summary>
    Unreadable,
}

/// <summary>Whether the GPU a reading is about is the one games run on (1.0 P1: a GPU operation is for the gaming GPU only).</summary>
public enum GpuTarget
{
    /// <summary>The GPU read is the one Windows runs games on.</summary>
    Gaming,

    /// <summary>Games run on another adapter (for example an NVIDIA card beside a Radeon integrated GPU): a switch of this GPU would change nothing games use.</summary>
    NotGaming,

    /// <summary>Which adapter games run on could not be established, or the gaming adapter could not be matched to the driver's list: nothing is assumed.</summary>
    Unknown,
}

/// <summary>
/// What a driver says about one switch on one GPU: whether it is offered, whether it is on and, for Anti-Lag, which level is selected (0 is the original; 1 is
/// Anti-Lag Next, which is never changed). Every value the driver did not give is <c>null</c>, never a default.
/// </summary>
/// <param name="GpuIndex">The GPU's index in the driver's list, passed back to the writer.</param>
/// <param name="Target">Whether that GPU is the one games run on (1.0 P1). Only <see cref="GpuTarget.Gaming"/> lets an operation apply; the switch's own values are still read, so a change made
/// before 1.0 can be checked and undone on the GPU it was made on.</param>
/// <param name="TargetNote">Why the GPU is not, or may not be, the gaming one: the gaming adapter's name or what could not be read.</param>
/// <param name="State">The setting's state in the words of <see cref="GpuSetting.DesiredState"/> (1.0 P6: <c>on:138</c>, <c>user:1</c>, <c>absent</c>, <c>predefined:5</c>, <c>inherited:5</c>); <c>null</c> for
/// the 0.6 switch, whose state is <see cref="Enabled"/>, or when it couldn't be read.</param>
/// <param name="DisplayIndex">For a display setting (FreeSync), the driver's index of the one display the gaming GPU drives.</param>
/// <param name="ReasonCode">Why the setting can't be written here, when it is a planning reason (<c>nvidia-global-profile-not-base</c>).</param>
/// <param name="DriverVersion">
/// 1.0 F0 (F0-01): the driver version Windows gives for the adapter this reading is for, only when that adapter is known by identity (<see cref="GpuTarget.Gaming"/>, matched by PCI identity);
/// otherwise <c>null</c>. A version is never taken from another adapter.
/// </param>
/// <param name="GpuIdentity">1.0 F0 (F0-01): the PCI identity (<c>VVVV:DDDD rev RR</c>) of that same adapter, under the same rule; what makes two driver versions comparable.</param>
public sealed record GpuFeatureReading(GpuAvailability Availability, string? GpuName, int GpuIndex, bool? Supported, bool? Enabled, int? Level, string? Note, GpuTarget Target, string? TargetNote = null,
    string? State = null, int? DisplayIndex = null, string? ReasonCode = null, string? DriverVersion = null, string? GpuIdentity = null)
{
    public static GpuFeatureReading None(GpuAvailability availability, string? note = null) => new(availability, null, 0, null, null, null, note, GpuTarget.Unknown);
}

/// <summary>What the GPU writer reports for one write: the id of the record it kept (what an undo needs) and its own words.</summary>
/// <param name="RestartNeeded">1.0 P6: the driver took the change and says it is in effect only after a restart (AMD SAM, <c>ADLX_RESET_NEEDED</c>); the change is kept with its undo, and the run says a restart is needed.</param>
public sealed record GpuWriteResult(string ChangeId, string Detail, bool RestartNeeded = false);

/// <summary>
/// The id of one GPU change (1.0 P2, journal-first): the engine makes it <b>before</b> the write and keeps it in the run's journal, and the maker's writer keeps its own detailed record
/// (<c>gpu\&lt;id&gt;.json</c>) under the same id. So whatever moment a crash happens, the journal entry and the writer's record name each other. The form is the one 0.6 used for the writer's
/// own ids (0.6: <c>20261104T120000123Z-gpu-antilag</c>; now <c>20261127T0130001234567Z-gpu-antilag</c>, with ten-millionths of a second), so records of 0.6 to 0.9 and new ones read and undo the same way.
/// </summary>
public static partial class GpuChangeId
{
    [System.Text.RegularExpressions.GeneratedRegex(@"^\d{8}T\d+Z-gpu-[a-z]+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex Pattern();

    /// <summary>A new id for a change of <paramref name="feature"/> made at <paramref name="now"/>.</summary>
    public static string New(string feature, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(feature);
        var id = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmssfffffff'Z'", System.Globalization.CultureInfo.InvariantCulture) + "-gpu-" + feature.ToLowerInvariant();
        return IsValid(id) ? id : throw new ArgumentException($"'{feature}' can't be part of a GPU change id.", nameof(feature));
    }

    /// <summary>Whether a text is a GPU change id (the only variable word ever passed to the command line that writes the driver).</summary>
    public static bool IsValid(string? id) => id is not null && Pattern().IsMatch(id);
}

/// <summary>
/// A GPU write that did not end applied (1.0 P2). <see cref="NothingLeft"/> is the writer's own statement that nothing it changed remains: it wrote nothing (it refused before the driver was touched, or
/// kept no record), or it put everything back and a new session read the state from before. Only then, and only when the engine's own fresh reading agrees, is the change left out of the run's record
/// (research 12 §4.2 A7); otherwise it stays there with its undo.
/// </summary>
public sealed class GpuWriteException(string message, bool nothingLeft) : InvalidOperationException(message)
{
    public bool NothingLeft { get; } = nothingLeft;
}
