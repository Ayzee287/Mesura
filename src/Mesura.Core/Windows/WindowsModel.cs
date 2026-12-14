namespace Mesura.Core.Windows;

/// <summary>
/// How much an operation can affect the system, after the reassessment's risk model (research, 2026-09-29, §8). The
/// class decides presentation: what the preview warns about and what a preset may contain.
/// </summary>
public enum RiskClass
{
    /// <summary>R0: observation only; nothing to apply (e.g. security posture shown with a link to its settings).</summary>
    Observe,

    /// <summary>R1: a documented per-user preference, reversible in Windows' own settings.</summary>
    UserPreference,

    /// <summary>R2: documented machine configuration, reversible, no security impact (services, features, power).</summary>
    SystemConfiguration,

    /// <summary>R3: a registry-only behaviour knob whose semantics Microsoft doesn't document.</summary>
    Undocumented,

    /// <summary>R6: firmware, driver tools or anything else the user carries out by hand from the steps given.</summary>
    Manual,
}

/// <summary>
/// How far Mesura can confirm that an operation's setting is what Windows is using, beyond "the command succeeded" (0.5). An exit code is never proof: this is
/// about what is read back afterwards, and from where.
/// </summary>
public enum Confirmation
{
    /// <summary>The value is stored (in the registry) and read back from there; Windows offers no way to ask whether it honours it.</summary>
    Stored,

    /// <summary>The state is read from the part of Windows that owns it: the network driver, the power plan, the service manager, the TCP stack, a system tool.</summary>
    SystemReported,

    /// <summary>A second, independent reading says the setting is in effect (an <see cref="EffectCheck"/>: the graphics kernel, the file system).</summary>
    InEffect,
}

/// <summary>What has to happen before a change is visible.</summary>
public enum Activation
{
    Immediate,
    ExplorerRestart,
    SignOut,
    Reboot,
}

/// <summary>
/// A condition on the PC itself, beyond its Windows build, for an operation to apply. An operation whose condition
/// doesn't hold is not applicable here; one whose condition can't be read is unknown, so nothing is changed.
/// </summary>
public enum DeviceRequirement
{
    /// <summary>No system battery (a desktop): for changes that would cost a laptop its battery life.</summary>
    NoBattery,

    /// <summary>Not a Modern Standby (S0) PC, where Windows offers only the Balanced plan and its Power mode.</summary>
    NoModernStandby,

    /// <summary>
    /// An edition that honours machine policies: Pro, Enterprise, Education and their variants, not Home. For a policy
    /// value Microsoft lists for those editions only, which Home would accept in the registry and ignore.
    /// </summary>
    ProEdition,

    /// <summary>At least 16 GB of physical memory: for settings that trade memory for CPU time or paging, which only suits a PC with room to spare.</summary>
    Ram16Gb,

    /// <summary>Cores of more than one efficiency class (Intel hybrid, AMD heterogeneous): for settings about which cores a thread prefers.</summary>
    HybridCpu,

    /// <summary>1.0 P6, policy 11 §3: exactly one active display (a frame limit is one number for every display).</summary>
    SingleDisplay,

    /// <summary>1.0 P6: that display is driven by the GPU games run on (not a hybrid whose panel is on the integrated GPU).</summary>
    DisplayOnGamingGpu,

    /// <summary>1.0 P6: the gaming GPU's driver says variable refresh is already on for that display (Mesura fits the driver to it; it never turns it on for this set).</summary>
    VrrActive,

    /// <summary>1.0 P6: that display runs at the highest refresh rate Windows offers (a cap for a temporary rate would be out of date at once).</summary>
    RefreshAtMax,

    /// <summary>1.0 P6: some display has variable refresh on (the Windows switch, which affects only such displays).</summary>
    AnyVrrActive,
}

/// <summary>
/// What an operation is for, as the eight groups of the 0.4 audit (docs/catalog-audit-0.4.md), for browsing and filtering: never how
/// much it helps (no operation claims a measured gain unless its description says so) and never how risky it is
/// (<see cref="RiskClass"/> says that). The order is the order the app lists them in.
/// </summary>
public enum OperationImpact
{
    /// <summary>Less background work and fewer effects: settings that change what Windows runs or draws.</summary>
    Performance,

    /// <summary>Game Mode, background recording, input behaviour that matters in games.</summary>
    Gaming,

    /// <summary>Power plans and power settings, mostly for a desktop on AC power.</summary>
    Power,

    /// <summary>Privacy and telemetry: what Windows and its apps send, and the network protocols that announce this PC.</summary>
    Privacy,

    /// <summary>Components Windows ships that most people never use: optional features and AI features (bundled apps have their own page).</summary>
    Components,

    /// <summary>Windows maintenance: defaults a tweak tool may have changed, update and driver behaviour, guides and checks.</summary>
    Maintenance,

    /// <summary>Convenience: the few interface settings worth a place here (promotions off, file extensions, End task).</summary>
    Convenience,

    /// <summary>Experimental and hardware-dependent: documented settings whose effect varies by CPU, drive, memory or driver; none claims a gain.</summary>
    Experimental,
}

/// <summary>
/// What is known about an operation's benefit, kept apart from its recommendation and its risk (2026-10-24 quality
/// pass): a personal preference makes no performance claim; documented means Microsoft documents what it changes and
/// why; unverified means a plausible but unmeasured effect; measured means a measurement Mesura can cite.
/// </summary>
public enum OperationBenefit
{
    Preference,
    Documented,
    Unverified,
    Measured,
}

/// <summary>
/// How the stored value an operation writes is known to be right (not whether the change helps: that is
/// <see cref="OperationBenefit"/>). The settings Mesura applies in its two main profiles must be
/// <see cref="Documented"/>, <see cref="Verified"/> or <see cref="MakerDocumented"/> (or confirmed in effect by an effect check).
/// </summary>
public enum ValueBasis
{
    /// <summary>Microsoft documents the exact value or policy, its meaning and the places it applies.</summary>
    Documented,

    /// <summary>
    /// Checked read-only on a Windows build, not documented by Microsoft: the value name is present in the Windows
    /// components that implement the setting and the matching Settings toggle reads the state the value gives. Writing
    /// the other state back was not exercised on a test PC.
    /// </summary>
    Verified,

    /// <summary>Known from community sources only; never part of a profile's automatic selection.</summary>
    Community,

    /// <summary>
    /// A network adapter setting whose keyword and values the driver's own maker documents (its INF as shipped with Windows, its readme or support page), which Microsoft does not document,
    /// and which the engine checks against the live driver's own list on this PC before every write (a keyword or value the driver does not declare is never written). Writing it was not
    /// exercised on a real adapter. Added 2026-11-04 for the per-maker adapter presets the owner put in both profiles.
    /// </summary>
    MakerDocumented,
}

/// <summary>
/// One global TCP/IP setting set with <c>netsh interface tcp set global</c>, by its netsh name: <c>autotuninglevel</c>
/// (disabled, highlyrestricted, restricted, normal, experimental), <c>rss</c> or <c>rsc</c> (enabled, disabled). The
/// catalog refuses any other name or value, so an edit can't reach another netsh command.
/// </summary>
public sealed record TcpGlobalSetting(string Name, string Value)
{
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Allowed = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
    {
        ["autotuninglevel"] = ["disabled", "highlyrestricted", "restricted", "normal", "experimental"],
        ["rss"] = ["enabled", "disabled"],
        ["rsc"] = ["enabled", "disabled"],

        // Window scaling heuristics: `netsh interface tcp set heuristics`, read from MSFT_NetTCPSetting.ScalingHeuristics (0.5).
        ["heuristics"] = ["enabled", "disabled"],
    };

    public string Target => $"TCP global {Name}";

    /// <summary>Whether a name and value are among the ones Mesura writes.</summary>
    public static bool IsAllowed(string name, string value) =>
        Allowed.TryGetValue(name, out var values) && values.Contains(value, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Where the app offers a preset (the CLI and profiles use every preset alike).</summary>
public enum PresetTier
{
    /// <summary>A quick selection in the full settings list.</summary>
    Collection,

    /// <summary>One of the outcomes Optimize offers (Recommended, Maximum performance).</summary>
    Primary,

    /// <summary>Offered where it applies, such as the Ghost Spectre follow-up on a Ghost Spectre image.</summary>
    Specialized,
}

/// <summary>A registry value type the configuration layer writes.</summary>
public enum RegistryKind
{
    DWord,
    String,

    /// <summary>REG_BINARY, as a comma-separated list of hex bytes (<c>"00,0a,ff"</c>, lower case when read).</summary>
    Binary,
}

/// <summary>
/// One registry value an operation sets. <see cref="Hive"/> is <c>HKCU</c> or <c>HKLM</c>. When
/// <see cref="AbsentMatches"/> is set, the target is Windows' own default and a missing value already behaves like it,
/// so a missing value counts as in the target state and is never written (a fresh install isn't "not applied").
/// When <see cref="ClearBits"/> is set, the value is a number used as a bit field (a DWORD, or a decimal string such as
/// the accessibility <c>Flags</c>): the target is only those bits cleared, every other bit is kept as found, and
/// <see cref="Value"/> is what is written when the value doesn't exist yet. <see cref="SetBits"/> is its mirror: the target
/// is only those bits set (a flag that is on), every other bit kept as found, and <see cref="Value"/> again the value
/// written when none exists. A setting uses one of the two, never both.
/// </summary>
public sealed record RegistrySetting(
    string Hive, string Path, string Name, RegistryKind Kind, string Value, bool AbsentMatches = false, uint ClearBits = 0, uint SetBits = 0)
{
    public bool Machine => Hive == "HKLM";

    /// <summary>
    /// Whether writing it needs elevation: machine values, and per-user policy values (<c>HKCU\Software\Policies</c>
    /// is read-only to a standard user's token by design).
    /// </summary>
    public bool NeedsElevation => NeedsElevationFor(Hive, Path);

    public static bool NeedsElevationFor(string hive, string path) =>
        hive == "HKLM" || path.StartsWith(@"Software\Policies", StringComparison.OrdinalIgnoreCase);

    public string Target => Name.Length == 0 ? $@"{Hive}\{Path} (default value)" : $@"{Hive}\{Path}\{Name}";
}

/// <summary>
/// A registry value set on every subkey of a key that passes a filter: a per-adapter or per-interface setting, where the
/// subkeys (the network adapters of this PC) are only known at run time. <see cref="PathPattern"/> has exactly one
/// <c>*</c> path segment, which stands for each subkey; a subkey is kept only when the value's key exists
/// (<see cref="SubkeyExists"/>, relative to the subkey: so a driver that doesn't declare a keyword is left alone) and the
/// <see cref="SkipWhenName"/> value doesn't equal <see cref="SkipWhenValue"/>. Each expansion is an ordinary
/// <see cref="RegistrySetting"/>: read, written, recorded and reverted like any other.
/// </summary>
public sealed record RegistryEachSetting(
    string Hive, string PathPattern, string Name, RegistryKind Kind, string Value, bool AbsentMatches = false,
    string? SubkeyExists = null, string? SkipWhenName = null, string? SkipWhenValue = null)
{
    public bool Machine => Hive == "HKLM";

    public string Target => $@"{Hive}\{PathPattern}\{Name}";

    /// <summary>The key whose subkeys are enumerated (the pattern up to the <c>*</c>), and what follows the <c>*</c> (empty or <c>\rest</c>).</summary>
    public (string Parent, string Tail) Split()
    {
        var at = PathPattern.IndexOf('*', StringComparison.Ordinal);
        return (PathPattern[..at].TrimEnd('\\'), PathPattern[(at + 1)..]);
    }
}

/// <summary>
/// One setting of a kind the registry can't express, changed by a Windows tool (<c>bcdedit</c>, <c>powercfg</c>,
/// <c>dism</c>, PowerShell's memory agent) and read back through it. Only the kinds, names and values in
/// <see cref="Allowed"/> exist, so an edited catalog can't reach another command.
/// </summary>
public sealed record SystemSetting(string Kind, string Name, string Value)
{
    /// <summary>
    /// <c>bcd</c>: a boot-entry element of the current Windows entry (<c>absent</c> removes it, Windows' default);
    /// <c>hibernate</c>: <c>powercfg /hibernate</c> on or off; <c>mmagent</c>: memory management features
    /// (<c>Enable-MMAgent</c>/<c>Disable-MMAgent</c>).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Allowed = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
    {
        ["bcd:useplatformclock"] = ["absent", "yes", "no"],
        ["bcd:useplatformtick"] = ["absent", "yes", "no"],
        ["bcd:disabledynamictick"] = ["absent", "yes", "no"],
        ["bcd:tscsyncpolicy"] = ["absent", "default", "legacy", "enhanced"],
        ["bcd:hypervisorlaunchtype"] = ["absent", "off", "auto"],
        ["hibernate:enabled"] = ["on", "off"],
        ["mmagent:memorycompression"] = ["enabled", "disabled"],
        ["mmagent:pagecombining"] = ["enabled", "disabled"],
        ["mmagent:applicationlaunchprefetching"] = ["enabled", "disabled"],
        ["mmagent:applicationprelaunch"] = ["enabled", "disabled"],
    };

    public string Target => $"{Kind} {Name}";

    public static bool IsAllowed(string kind, string name, string value) =>
        Allowed.TryGetValue($"{kind}:{name}", out var values) && values.Contains(value, StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// One packaged (Store) app an operation removes for the signed-in user, by its package name (<c>Microsoft.BingNews</c>:
/// the part of the full name before the version). Only plain package names exist, and <see cref="IsProtected"/> names the
/// ones that are never offered: the Store, the shell, the app runtimes and the other packages Windows itself needs. Removing
/// an app is undone by registering it again from Windows' own copy (see <c>ChangeKind.Appx</c>), which works while the
/// package is still staged on the PC, as Windows' in-box apps are.
/// </summary>
public sealed record AppxSetting(string Name)
{
    private static readonly string[] ProtectedPrefixes =
    [
        "Microsoft.WindowsStore", "Microsoft.StorePurchaseApp", "Microsoft.DesktopAppInstaller", "Microsoft.SecHealthUI",
        "Microsoft.VCLibs", "Microsoft.UI.Xaml", "Microsoft.NET.", "Microsoft.WindowsAppRuntime", "Microsoft.WindowsAppSDK",
        "Microsoft.Windows.", "MicrosoftWindows.", "Windows.", "windows.", "Microsoft.AAD.", "Microsoft.AccountsControl",
        "Microsoft.LockApp", "Microsoft.Win32WebViewHost", "Microsoft.MicrosoftEdge", "Microsoft.Services.Store",
        "Microsoft.BioEnrollment", "Microsoft.CredDialogHost", "Microsoft.ECApp", "NcsiUwpApp", "Microsoft.AsyncTextService",
    ];

    /// <summary>Package names that are plain: letters, digits, dots, dashes and underscores, as the Store names them.</summary>
    public static bool IsPlain(string name) =>
        name.Length is >= 3 and <= 100 && char.IsAsciiLetterOrDigit(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    /// <summary>
    /// Apps in the <c>Microsoft.Windows.</c> namespace that are ordinary apps rather than shell parts: the rest of that
    /// namespace (Shell and Start experience hosts, the cloud experience host, search…) is protected as a whole.
    /// </summary>
    private static readonly string[] AllowedInProtectedNamespace =
        ["Microsoft.Windows.Photos", "Microsoft.Windows.DevHome", "Microsoft.Windows.Ai.Copilot.Provider"];

    /// <summary>Whether Windows depends on the package, so no catalog entry may remove it.</summary>
    public static bool IsProtected(string name) =>
        !AllowedInProtectedNamespace.Any(a => name.Equals(a, StringComparison.OrdinalIgnoreCase))
        && ProtectedPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    public string Target => $"app {Name}";

    /// <summary>The package's family name from one of its full names (<c>Name_Version_Arch_Resource_PublisherId</c>).</summary>
    public static string? FamilyOf(string fullName)
    {
        var parts = fullName.Split('_');
        return parts.Length == 5 && parts[0].Length > 0 && parts[4].Length > 0 ? $"{parts[0]}_{parts[4]}" : null;
    }
}

/// <summary>
/// How much an operation can hurt a PC, when the catalog states it. Without one the app derives a level from what the
/// operation changes; a stated level wins, because only the entry's author knows that a plain registry flag can slow a
/// laptop down.
/// </summary>
public enum OperationLevel
{
    Safe,
    Moderate,
    High,
}

/// <summary>How a service starts. Values match the service key's <c>Start</c> DWORD (2 is automatic).</summary>
public enum ServiceStart
{
    Automatic = 2,
    Manual = 3,
    Disabled = 4,
}

/// <summary>One service whose start type an operation sets. It takes effect at the next start of Windows.</summary>
public sealed record ServiceSetting(string Name, ServiceStart Start)
{
    public string Target => $"service {Name}";
}

/// <summary>One Windows optional feature an operation turns on or off (DISM feature name).</summary>
public sealed record FeatureSetting(string Name, bool Enabled)
{
    public string Target => $"feature {Name}";
}

/// <summary>
/// A power scheme to make active. When <see cref="CreateIfMissing"/> is set and the scheme isn't installed (Ultimate
/// Performance often isn't), it is first duplicated from the built-in template with the same GUID.
/// <para>
/// A <b>Mesura plan</b> (<see cref="BasedOn"/> set, 0.5) is a scheme of Mesura's own: a copy of a built-in scheme under its own GUID
/// and name, with <see cref="Values"/> written into it (AC and/or battery) and then made active. No built-in scheme is changed or
/// deleted, and undoing the run activates the previous scheme again and deletes the copy.
/// </para>
/// </summary>
public sealed record PowerPlanSetting(string SchemeGuid, string Name, bool CreateIfMissing,
    string? BasedOn = null, string Description = "", IReadOnlyList<PowerPlanValue>? Values = null)
{
    public string Target => "active power scheme";

    /// <summary>Whether this is a Mesura plan (a copy with its own values) rather than a built-in scheme to switch to.</summary>
    public bool IsMesuraPlan => BasedOn is not null;

    public IReadOnlyList<PowerPlanValue> PlanValues => Values ?? [];
}

/// <summary>
/// One power setting of a Mesura plan. <see cref="Ac"/> and <see cref="Dc"/> are the values on mains and on battery;
/// <c>null</c> leaves that side as the scheme it is copied from has it (so the battery side of a plan is the base scheme's unless a
/// value says otherwise). <see cref="Requires"/> lists what this PC must be for the value to be written (for example no battery).
/// </summary>
public sealed record PowerPlanValue(string Subgroup, string Setting, string Name, uint? Ac, uint? Dc, IReadOnlyList<DeviceRequirement>? Requires = null)
{
    public IReadOnlyList<DeviceRequirement> Needs => Requires ?? [];
}

/// <summary>
/// One power setting's value on AC power for the active power plan, set with <c>powercfg /setacvalueindex</c>. Battery
/// (DC) values are never touched. GUIDs are the setting's subgroup and setting, as <c>powercfg /qh</c> lists them.
/// </summary>
public sealed record PowerSetting(string Subgroup, string Setting, string Name, uint AcValue)
{
    public string Target => $"power: {Name} (on AC)";
}

/// <summary>
/// A second, independent reading of the result of an operation's registry values: what Windows itself reports is in effect (0.5). A value
/// can be stored and still do nothing (the graphics card or driver doesn't support hardware-accelerated GPU scheduling; Windows treats the
/// NTFS last-access setting as system-managed), so such an operation is "set" only when this reading agrees. <see cref="Kind"/> is one of
/// <see cref="Allowed"/>; <see cref="Expect"/> is the word the reading must have once the registry values are in place.
/// </summary>
public sealed record EffectCheck(string Kind, string Expect)
{
    public const string GpuScheduling = "gpuScheduling";
    public const string NtfsLastAccess = "ntfsLastAccess";

    /// <summary>The signed-in session's Sticky, Filter, Toggle and Mouse Keys hotkeys, as <c>SystemParametersInfo</c> reports them (read only): <c>disabled</c> when none can be started from the keyboard.</summary>
    public const string AccessibilityHotkeys = "accessibilityHotkeys";

    /// <summary>The session's pointer acceleration ("Enhance pointer precision"), as <c>SystemParametersInfo</c> reports it (read only): <c>disabled</c> when the acceleration level is 0.</summary>
    public const string PointerAcceleration = "pointerAcceleration";

    /// <summary>The readings Mesura knows, with the word each must have for the operation's goal: <c>enabled</c> or <c>disabled</c>.</summary>
    public static readonly IReadOnlyDictionary<string, string> Allowed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [GpuScheduling] = "enabled",
        [NtfsLastAccess] = "disabled",
        [AccessibilityHotkeys] = "disabled",
        [PointerAcceleration] = "disabled",
    };

    public static bool IsAllowed(string kind, string expect) =>
        Allowed.TryGetValue(kind, out var word) && string.Equals(word, expect, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// One of Windows' own scheduled tasks to turn on or off, by its full path (always under <c>\Microsoft\Windows\</c>;
/// the catalog refuses anything else, so an edit can't reach a third-party task). Turning it off keeps the task, so
/// turning it back on restores it exactly.
/// </summary>
public sealed record ScheduledTaskSetting(string Path, bool Enabled)
{
    public string Target => $"task {Path}";
}

/// <summary>Steps the user carries out by hand (firmware, driver tools), with where to read more.</summary>
public sealed record ManualProcedure(IReadOnlyList<string> Steps, IReadOnlyList<string> Links);

/// <summary>
/// A guided operation: Mesura reads and shows the current state, states the concrete consequence of changing it and how
/// to restore it, and opens the Windows page where the user makes the change. Used for security-impacting settings
/// (Defender, memory integrity, SmartScreen, firewall): Mesura doesn't script those (vault D024); it guides the change
/// the user makes in Windows, with the state, the consequence and the restore path in front of them.
/// </summary>
public sealed record ObservationSetting(
    IReadOnlyList<RegistrySetting> Reads, string? Service, string OpenUri, string Consequence = "", string Restore = "");

/// <summary>
/// One Windows configuration operation from the catalog: what it changes and why, where it applies, and the settings
/// that make it up. Exactly one kind of content is present: settings to apply, a manual procedure, or an observation.
/// </summary>
public sealed record WindowsOperation(
    string Id,
    string Name,
    string Category,
    string Description,
    RiskClass Risk,
    Activation Activation,
    int? MinBuild,
    int? MaxBuild,
    string Limitations,
    string Source,
    IReadOnlyList<RegistrySetting> Registry,
    IReadOnlyList<ServiceSetting> Services,
    IReadOnlyList<FeatureSetting> Features,
    PowerPlanSetting? PowerPlan,
    IReadOnlyList<PowerSetting> PowerSettings,
    IReadOnlyList<ScheduledTaskSetting> Tasks,
    ManualProcedure? Manual,
    ObservationSetting? Observation,
    IReadOnlyList<DeviceRequirement>? Requires = null,
    OperationImpact Impact = OperationImpact.Maintenance,
    string Summary = "",
    IReadOnlyList<TcpGlobalSetting>? Tcp = null,
    OperationBenefit? Benefit = null,
    ValueBasis? Basis = null,
    OperationLevel? Level = null,
    IReadOnlyList<RegistryEachSetting>? RegistryEach = null,
    IReadOnlyList<SystemSetting>? System = null,
    IReadOnlyList<string>? Sources = null,
    IReadOnlyList<AppxSetting>? Appx = null,
    EffectCheck? Effect = null,
    IReadOnlyList<AdapterSetting>? Adapter = null,
    IReadOnlyList<GpuSetting>? Gpu = null,
    IReadOnlyList<RegistryTokenSetting>? RegistryToken = null)
{
    /// <summary>The GPU driver switches it sets (0.6: AMD Anti-Lag, the original).</summary>
    public IReadOnlyList<GpuSetting> GpuSettings => Gpu ?? [];

    /// <summary>Tokens it sets inside a shared string value, every other token kept as found (1.0 P5: the Windows graphics settings).</summary>
    public IReadOnlyList<RegistryTokenSetting> RegistryTokens => RegistryToken ?? [];

    /// <summary>What it sets on network adapters (properties, bindings, the power switch), adapter by adapter.</summary>
    public IReadOnlyList<AdapterSetting> AdapterSettings => Adapter ?? [];

    /// <summary>Packaged apps it removes for the signed-in user.</summary>
    public IReadOnlyList<AppxSetting> AppxSettings => Appx ?? [];

    /// <summary>Registry values set on every matching subkey (per network adapter).</summary>
    public IReadOnlyList<RegistryEachSetting> RegistryEachSettings => RegistryEach ?? [];

    /// <summary>Settings changed through a Windows tool (boot entry, hibernation, memory agent).</summary>
    public IReadOnlyList<SystemSetting> SystemSettings => System ?? [];

    /// <summary>The pages the entry's claims rest on.</summary>
    public IReadOnlyList<string> SourceLinks => Sources ?? [];

    /// <summary>
    /// The registry settings on this PC: the fixed ones, then each per-subkey setting expanded over the subkeys found
    /// now (in order), so everything downstream handles plain <see cref="RegistrySetting"/>s.
    /// </summary>
    public IReadOnlyList<RegistrySetting> ResolveRegistry(ISystemReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (RegistryEachSettings.Count == 0)
        {
            return Registry;
        }

        var all = new List<RegistrySetting>(Registry);
        foreach (var each in RegistryEachSettings)
        {
            var (parent, rest) = each.Split();
            foreach (var sub in reader.EnumerateSubKeys(each.Hive, parent))
            {
                var path = $@"{parent}\{sub}{rest}";
                if (each.SubkeyExists is { } needed && !reader.ReadRegistry(each.Hive, $@"{path}\{needed}", "").KeyExists)
                {
                    continue;
                }

                if (each.SkipWhenName is { } skipName && each.SkipWhenValue is { } skipValue
                    && reader.ReadRegistry(each.Hive, path, skipName) is { ValueExists: true, Value: { } found }
                    && string.Equals(found, skipValue, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                all.Add(new RegistrySetting(each.Hive, path, each.Name, each.Kind, each.Value, each.AbsentMatches));
            }
        }

        return all;
    }

    /// <summary>Conditions on this PC (no battery, not Modern Standby) for the operation to apply.</summary>
    public IReadOnlyList<DeviceRequirement> Requirements => Requires ?? [];

    /// <summary>Global TCP/IP settings it sets.</summary>
    public IReadOnlyList<TcpGlobalSetting> TcpSettings => Tcp ?? [];

    /// <summary>
    /// What is known about its benefit: the catalog's own word where it gives one, otherwise from its risk class (a user
    /// preference claims nothing, documented configuration is documented, an undocumented knob is unverified).
    /// </summary>
    public OperationBenefit Evidence => Benefit ?? Risk switch
    {
        RiskClass.UserPreference => OperationBenefit.Preference,
        RiskClass.Undocumented => OperationBenefit.Unverified,
        _ => OperationBenefit.Documented,
    };

    /// <summary>Whether applying it needs an elevated process (machine registry, services, features).</summary>
    public bool NeedsElevation =>
        Registry.Any(r => r.NeedsElevation) || RegistryEachSettings.Any(r => r.Machine) || Services.Count > 0 || Features.Count > 0
        || PowerPlan is { CreateIfMissing: true } || PowerSettings.Count > 0 || Tasks.Count > 0 || TcpSettings.Count > 0 || SystemSettings.Count > 0 || AdapterSettings.Count > 0 || GpuSettings.Count > 0;

    /// <summary>Whether it changes per-user settings, which go to the signed-in user (<see cref="UserContext"/>).</summary>
    public bool PerUser => Registry.Any(r => r.Hive == "HKCU") || RegistryEachSettings.Any(r => r.Hive == "HKCU") || RegistryTokens.Any(r => r.Hive == "HKCU") || AppxSettings.Count > 0
        || (Observation?.Reads.Any(r => r.Hive == "HKCU") ?? false);

    /// <summary>Whether it changes machine-wide state (HKLM, services, features, power).</summary>
    public bool MachineWide => Registry.Any(r => r.Machine) || RegistryEachSettings.Any(r => r.Machine) || Services.Count > 0 || Features.Count > 0 || AdapterSettings.Count > 0 || GpuSettings.Count > 0
        || PowerPlan is not null || PowerSettings.Count > 0 || Tasks.Count > 0 || TcpSettings.Count > 0 || SystemSettings.Count > 0;

    /// <summary>Whether the product can apply it at all (not manual, not an observation).</summary>
    public bool Applicable => Manual is null && Observation is null;

    /// <summary>
    /// How its state is confirmed: by an independent effect check where it has one, otherwise as stored when it writes registry values (Windows can't be asked
    /// whether it honours them), otherwise from the part of Windows that owns what it changes.
    /// </summary>
    public Confirmation Confirmation =>
        Effect is not null ? Confirmation.InEffect
        : Registry.Count > 0 || RegistryEachSettings.Count > 0 || RegistryTokens.Count > 0 ? Confirmation.Stored
        : Confirmation.SystemReported;
}

/// <summary>
/// A named selection of operations a user applies together. <see cref="OptionalIds"/> are offered beside it unticked
/// (the user opts in to each); they are never applied as part of the preset itself.
/// </summary>
public sealed record WindowsPreset(
    string Id,
    string Name,
    string Description,
    IReadOnlyList<string> OperationIds,
    PresetTier Tier = PresetTier.Collection,
    string Summary = "",
    IReadOnlyList<string>? Optional = null)
{
    public IReadOnlyList<string> OptionalIds => Optional ?? [];
}
