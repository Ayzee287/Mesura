using System.Globalization;

namespace Mesura.Core.Windows;

/// <summary>
/// A registry value as read: whether its key and value exist, and the value as text (a DWORD in decimal).
/// <see cref="Unreadable"/> means the read itself failed (access denied, I/O): nothing is known, which is not the same as
/// a missing value (a target that counts a missing value as done must not count a failed read as done).
/// </summary>
public sealed record RegistryReading(bool KeyExists, bool ValueExists, RegistryKind? Kind, string? Value, bool Unreadable = false)
{
    public static readonly RegistryReading Missing = new(false, false, null, null);

    public static readonly RegistryReading Failed = new(false, false, null, null, Unreadable: true);
}

/// <summary>A service as read from its key: whether it exists, and its <c>Start</c> value.</summary>
public sealed record ServiceReading(bool Exists, int? Start)
{
    public static readonly ServiceReading Absent = new(false, null);
}

/// <summary>An optional feature's state. <see cref="Absent"/> means this Windows image doesn't carry it.</summary>
public enum FeatureState
{
    Enabled,
    Disabled,
    Absent,
    Unknown,
}

/// <summary>The active power scheme and every installed scheme, as GUIDs in lower case.</summary>
public sealed record PowerReading(string? ActiveScheme, IReadOnlySet<string> Schemes);

/// <summary>
/// Reads the current Windows state an operation depends on. The platform implementation only reads; tests pass a
/// stand-in. Every method returns "missing" or "unknown" rather than throwing.
/// </summary>
public interface ISystemReader
{
    /// <summary>The Windows build number.</summary>
    int Build { get; }

    /// <summary>Whether this process is elevated, so machine-wide operations can run.</summary>
    bool IsElevated { get; }

    /// <summary>Whose per-user (<c>HKCU</c>) settings are read and written; unresolved blocks per-user operations.</summary>
    UserContext User { get; }

    /// <summary>Whether Windows reports a system battery (a laptop or tablet); <c>null</c> when it can't tell.</summary>
    bool? HasBattery { get; }

    /// <summary>Whether this is a Modern Standby (S0 low power idle) PC; <c>null</c> when it can't tell.</summary>
    bool? ModernStandby { get; }

    /// <summary>Whether this Windows is Pro or higher, so machine policies take effect (not Home); <c>null</c> when it can't tell.</summary>
    bool? PolicyEdition { get; }

    /// <summary>Installed physical memory in bytes; <c>null</c> when it can't be read.</summary>
    ulong? PhysicalMemoryBytes => null;

    /// <summary>Whether the cores are of more than one efficiency class (a hybrid CPU); <c>null</c> when it can't be read.</summary>
    bool? HybridCpu => null;

    RegistryReading ReadRegistry(string hive, string path, string name);

    ServiceReading ReadService(string name);

    FeatureState ReadFeature(string name);

    /// <summary>A Windows scheduled task's state by its full path: Enabled, Disabled, Absent (not on this PC) or Unknown.</summary>
    FeatureState ReadTask(string path);

    PowerReading ReadPower();

    /// <summary>
    /// A power setting's effective AC value in a scheme (the scheme's own value if set, else the Windows default), or
    /// <c>null</c> when this machine doesn't have the setting.
    /// </summary>
    uint? ReadPowerSetting(string scheme, string subgroup, string setting);

    /// <summary>The same setting's value on battery (DC); <c>null</c> when this machine doesn't have the setting or the reader can't tell.</summary>
    uint? ReadPowerSettingDc(string scheme, string subgroup, string setting) => null;

    /// <summary>
    /// A global TCP/IP setting by its netsh name (<see cref="TcpGlobalSetting"/>), in netsh's lower-case words
    /// (<c>normal</c>, <c>enabled</c>), or <c>null</c> when it couldn't be read. For <c>autotuninglevel</c> every TCP
    /// setting template that reports a level is read, and the value is <c>normal</c> only when all of them are.
    /// </summary>
    string? ReadTcpGlobal(string name) => null;

    /// <summary>The network adapters with their drivers' advanced properties, bindings and power switch; <c>null</c> when they can't be read.</summary>
    IReadOnlyList<AdapterReading>? ReadAdapters() => null;

    /// <summary>What the GPU driver says about one switch (<see cref="GpuSetting"/>); <c>null</c> when this reader can't ask any driver.</summary>
    GpuFeatureReading? ReadGpuFeature(string vendor, string feature) => null;

    /// <summary>
    /// 1.0 F0 (F0-02): a reader for one evaluation pass (a preview, a plan, the check just before one operation is written). What is costly to read and belongs together (each GPU driver's
    /// report, which GPU games run on, the displays and their variable refresh) is read once, when first asked, and kept for the pass reader's lifetime only: an immutable snapshot of one
    /// moment. Everything else is read as usual. It is never kept across passes, and nothing that authorises a write is taken from an earlier pass: the engine's checks just before and
    /// after a write ask this reader itself, which reads afresh each time. A reader with nothing costly to keep returns itself.
    /// </summary>
    ISystemReader ForEvaluationPass() => this;

    /// <summary>
    /// The facts the variable-refresh set's conditions are judged on (1.0 P6, policy 11 §3): GPU roles, Windows' active displays and what the drivers say about variable refresh; <c>null</c> when
    /// this reader can't read them (nothing is then planned or written).
    /// </summary>
    Mesura.Core.GpuControl.DisplaySyncFacts? ReadDisplaySync() => null;

    /// <summary>
    /// What Windows itself reports for an operation's <see cref="EffectCheck"/>: <c>enabled</c>, <c>disabled</c>, <c>unsupported</c>
    /// (this PC can't use the setting at all), or <c>null</c> when it couldn't be read.
    /// </summary>
    string? ReadEffect(string kind) => null;

    /// <summary>
    /// The names of the subkeys of a key (empty when it doesn't exist or can't be read), for settings that apply to every
    /// subkey, such as every network adapter (<see cref="RegistryEachSetting"/>).
    /// </summary>
    IReadOnlyList<string> EnumerateSubKeys(string hive, string path) => [];

    /// <summary>
    /// A <see cref="SystemSetting"/> as the tool reports it, in the words of its allowed values (<c>absent</c>,
    /// <c>on</c>, <c>enabled</c>), or <c>null</c> when it couldn't be read (a tool that needs administrator rights, or
    /// isn't there).
    /// </summary>
    string? ReadSystemSetting(string kind, string name) => null;

    /// <summary>
    /// The full names of the packaged apps installed for the signed-in user whose package name is <paramref name="name"/>
    /// (none when it isn't installed), or <c>null</c> when the list couldn't be read.
    /// </summary>
    IReadOnlyList<string>? ReadAppxPackages(string name) => null;
}

/// <summary>
/// 1.0 F0 (F0-02): marks a reader of one evaluation pass (<see cref="ISystemReader.ForEvaluationPass"/>), whose graphics readings are a snapshot taken at the start of the pass. The engine
/// refuses one: what authorises a write is read afresh, never taken from a pass.
/// </summary>
public interface IEvaluationPass
{
}

/// <summary>
/// Reads the settings that only a Windows tool can report (<see cref="SystemSetting"/>). The setup layer owns the tools, so
/// it implements this and hands it to the state reader.
/// </summary>
public interface ISystemSettingSource
{
    /// <summary>The setting in the words of its allowed values, or <c>null</c> when it can't be read here.</summary>
    string? Read(string kind, string name);

    /// <summary>What Windows reports for an <see cref="EffectCheck"/> kind it reads through a tool; <c>null</c> when it can't be read here.</summary>
    string? ReadEffect(string kind) => null;

    /// <summary>
    /// What the GPU driver says about one switch (<see cref="GpuSetting"/>), asked the way only the setup layer may: through Mesura's own command line, so a crash inside the driver's library ends that
    /// child process and not the window. <c>null</c> when this source can't ask (the command line itself reads the driver directly).
    /// </summary>
    GpuFeatureReading? ReadGpuFeature(string vendor, string feature) => null;

    /// <summary>What the graphics drivers say about variable refresh on each display (1.0 P6), asked through Mesura's own command line; <c>null</c> when this source can't ask.</summary>
    Mesura.Core.GpuControl.VrrAssessment? ReadVrr() => null;

    /// <summary>Forgets what was read before.</summary>
    void Refresh();
}

/// <summary>What an operation's settings look like on this machine right now.</summary>
public enum OperationState
{
    /// <summary>Every setting already has its target value: applying would change nothing.</summary>
    Applied,

    NotApplied,

    /// <summary>Some settings have the target value and some don't.</summary>
    Partial,

    /// <summary>Not for this machine: outside its builds, or every component it changes is absent (e.g. removed).</summary>
    Inapplicable,

    /// <summary>The state couldn't be read.</summary>
    Unknown,

    /// <summary>Per-user settings, but the user they belong to couldn't be established: nothing is read or changed.</summary>
    Blocked,

    /// <summary>A procedure the user carries out by hand.</summary>
    Manual,

    /// <summary>The values are stored, but Windows reports the setting isn't in effect yet (a restart is needed): not shown as applied.</summary>
    PendingRestart,

    /// <summary>Shown for information only; the change is made in Windows' own settings.</summary>
    Observation,
}

/// <summary>One setting of an operation as found: its current value, the target, and whether the target is met.</summary>
/// <param name="Setting">1.0 F2 (F2-01): for a GPU setting with a value, its name (<c>nvidia power-mode</c>); <c>null</c> otherwise.</param>
/// <param name="RawState">1.0 F2: the reading's own state word (<c>user:1</c>, <c>predefined:5</c>, <c>absent</c>) behind <see cref="Current"/>, so the window can tell a value set outside Mesura.</param>
/// <param name="RawDesired">1.0 F2: the state word Mesura would write, when known.</param>
public sealed record ItemState(string Target, string Current, string Desired, bool Matches, bool Present, string? Setting = null, string? RawState = null, string? RawDesired = null);

/// <summary>An operation evaluated against the current state.</summary>
/// <param name="ReasonCode">
/// For an operation that is not here: a <c>Mesura.Core.Profiles.PlanReason</c> code that says which of the true reasons it is, when the evaluation knows it better than the operation's own
/// requirements can tell (a missing Ethernet port, an adapter of another maker, a driver that says no); otherwise <c>null</c>.
/// </param>
public sealed record OperationEvaluation(WindowsOperation Operation, OperationState State, string Reason, IReadOnlyList<ItemState> Items, string? ReasonCode = null);

/// <summary>Evaluates catalog operations against the current state. Pure: it reads only through <see cref="ISystemReader"/>.</summary>
public static class WindowsEvaluator
{
    public const string NotSet = "(not set)";

    /// <summary>1.0 F0 (F4-01): what a token without an entry reads as on a build where Windows' default for it was never observed.</summary>
    public const string DefaultUnknown = "(not set; Windows' default not known on this build)";

    /// <summary>
    /// The reason code of a built-in app that is neither removed nor put back because Mesura runs as another account than the signed-in user (0.9): Windows
    /// removes and registers an app for the account that asks, while Mesura reads and checks the signed-in user's apps, so the change would land on the
    /// wrong account and its check and undo would be wrong.
    /// </summary>
    public const string OtherAccountCode = "other-account";

    /// <summary>The English sentence for <see cref="OtherAccountCode"/>.</summary>
    public static string OtherAccountReason(UserContext user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.Resolved
            ? $"Blocked: Mesura runs as another account than {user.Account}, the signed-in user, and Windows removes or puts back a built-in app only for the account that asks. Run Mesura as {user.Account} (elevated with that account's own consent) to change apps."
            : $"Blocked: {user.Reason} Built-in apps are only removed or put back for the signed-in user.";
    }

    public static OperationEvaluation Evaluate(WindowsOperation op, ISystemReader reader)
    {
        ArgumentNullException.ThrowIfNull(op);
        ArgumentNullException.ThrowIfNull(reader);

        if (op.MinBuild is { } min && reader.Build < min)
        {
            return new(op, OperationState.Inapplicable, $"Needs Windows build {min} or later (this is {reader.Build}).", []);
        }

        if (op.MaxBuild is { } max && reader.Build > max)
        {
            return new(op, OperationState.Inapplicable, $"Applies up to Windows build {max} (this is {reader.Build}).", []);
        }

        if (op.Manual is not null)
        {
            return new(op, OperationState.Manual, "A procedure carried out by hand.", []);
        }

        foreach (var requirement in op.Requirements)
        {
            var holds = RequirementHolds(requirement, reader);
            var (unmet, unread) = RequirementWords(requirement);
            if (holds is null)
            {
                return new(op, OperationState.Unknown, unread, []);
            }

            if (!holds.Value)
            {
                return new(op, OperationState.Inapplicable, unmet, [], RequirementCode(requirement));
            }
        }

        if (op.PerUser && !reader.User.Resolved)
        {
            return new(op, OperationState.Blocked, $"Blocked: {reader.User.Reason} Per-user settings are never written to another account.", []);
        }

        if (op.AppxSettings.Count > 0 && !reader.User.ProcessIsUser)
        {
            return new(op, OperationState.Blocked, OtherAccountReason(reader.User), [], OtherAccountCode);
        }

        if (op.Observation is { } observation)
        {
            return Observe(op, observation, reader);
        }

        string? effect = null;
        if (op.Effect is { } check)
        {
            effect = reader.ReadEffect(check.Kind);
            if (string.Equals(effect, "unsupported", StringComparison.OrdinalIgnoreCase))
            {
                return new(op, OperationState.Inapplicable, check.Kind == EffectCheck.GpuScheduling
                    ? "This PC's graphics card or driver doesn't support hardware-accelerated GPU scheduling, so the value would be written and ignored."
                    : "Windows doesn't report this setting on this PC.", []);
            }
        }

        var items = new List<ItemState>();
        var unknown = false;
        foreach (var setting in op.ResolveRegistry(reader))
        {
            var reading = reader.ReadRegistry(setting.Hive, setting.Path, setting.Name);
            unknown |= reading.Unreadable;
            items.Add(RegistryItem(setting, reading));
        }

        foreach (var token in op.RegistryTokens)
        {
            // 1.0 P5: a token inside a shared string. A value Mesura doesn't fully understand (another type, or not strictly Key=Value;) is never interpreted: the state is unknown,
            // and nothing is written.
            var reading = reader.ReadRegistry(token.Hive, token.Path, token.Name);
            var location = $@"{token.Hive}\{token.Path}\{token.Name}";
            if (reading.Unreadable)
            {
                return new(op, OperationState.Unknown, $"{location} couldn't be read, so nothing is changed.", [new ItemState(token.Target, "unknown", token.Value, false, true)]);
            }

            var tokens = !reading.ValueExists ? TokenString.TryParse(null, out _)
                : reading.Kind == RegistryKind.String ? TokenString.TryParse(reading.Value, out _)
                : null;
            if (tokens is null)
            {
                return new(op, OperationState.Unknown,
                    $"{location} holds a value in a form Mesura doesn't understand (the format isn't documented by Microsoft), so it is left as it is.",
                    [new ItemState(token.Target, "unrecognized", token.Value, false, true)]);
            }

            var current = tokens.Get(token.Key);
            if (current is null && TokenDefaults.For(token.Key, reader) is { Knowledge: not TokenDefaultKnowledge.NotGoverned } fallback)
            {
                // 1.0 F0 (F4-01): no entry means Windows' own default. Where that default was observed on this exact build it is the current value, and nothing is written when it is
                // already the wanted one; elsewhere it isn't known, and the switch is left as it is (never written on a guess, never deleted).
                if (fallback.Knowledge == TokenDefaultKnowledge.UnknownOnThisBuild)
                {
                    return new(op, OperationState.Unknown,
                        $"{token.Key} has no entry in {location}, so Windows' own default applies, and that default is not known for Windows build {reader.Build}"
                        + (TokenDefaults.Revision(reader) is { } revision ? $".{revision}" : string.Empty) + "; nothing is changed on a guess.",
                        [new ItemState(token.Target, DefaultUnknown, token.Value, false, true)], Mesura.Core.Profiles.PlanReason.TokenDefaultUnknown);
                }

                items.Add(new ItemState(token.Target, $"{NotSet} (Windows' default: {fallback.Value})", token.Value, string.Equals(fallback.Value, token.Value, StringComparison.Ordinal), true));
                continue;
            }

            items.Add(new ItemState(token.Target, current ?? NotSet, token.Value, string.Equals(current, token.Value, StringComparison.Ordinal), true));
        }

        items.AddRange(op.Services.Select(s => ServiceItem(s, reader.ReadService(s.Name))));

        foreach (var feature in op.Features)
        {
            var state = reader.ReadFeature(feature.Name);
            unknown |= state == FeatureState.Unknown;
            items.Add(new ItemState(feature.Target, state.ToString(), feature.Enabled ? "Enabled" : "Disabled",
                state == (feature.Enabled ? FeatureState.Enabled : FeatureState.Disabled), state is not FeatureState.Absent));
        }

        foreach (var task in op.Tasks)
        {
            var state = reader.ReadTask(task.Path);
            unknown |= state == FeatureState.Unknown;
            items.Add(new ItemState(task.Target, state.ToString(), task.Enabled ? "Enabled" : "Disabled",
                state == (task.Enabled ? FeatureState.Enabled : FeatureState.Disabled), state is not FeatureState.Absent));
        }

        foreach (var tcp in op.TcpSettings)
        {
            var current = reader.ReadTcpGlobal(tcp.Name);
            unknown |= current is null;
            items.Add(new ItemState(tcp.Target, current ?? "unknown", tcp.Value,
                string.Equals(current, tcp.Value, StringComparison.OrdinalIgnoreCase), true));
        }

        foreach (var app in op.AppxSettings)
        {
            var installed = reader.ReadAppxPackages(app.Name);
            unknown |= installed is null;
            items.Add(new ItemState(app.Target, installed is null ? "unknown" : installed.Count == 0 ? "not installed" : "installed", "removed",
                installed is { Count: 0 }, true));
        }

        foreach (var system in op.SystemSettings)
        {
            var current = reader.ReadSystemSetting(system.Kind, system.Name);
            unknown |= current is null;
            items.Add(new ItemState(system.Target, current ?? "unknown", system.Value,
                string.Equals(current, system.Value, StringComparison.OrdinalIgnoreCase), true));
        }

        if (op.AdapterSettings.Count > 0)
        {
            var adapters = reader.ReadAdapters();
            unknown |= adapters is null;
            var itemsBefore = items.Count;
            foreach (var adapter in adapters ?? [])
            {
                foreach (var setting in op.AdapterSettings.Where(s => s.Matches(adapter)))
                {
                    if (setting.Wanted(adapter) is not { } wanted)
                    {
                        continue; // this adapter's driver doesn't offer it (or doesn't list the value): not for this adapter
                    }

                    var current = setting.Current(adapter) ?? "unknown";
                    items.Add(new ItemState($"{adapter.Label}: {setting.Key}", current, wanted, string.Equals(current, wanted, StringComparison.OrdinalIgnoreCase), true));
                }
            }

            if (!unknown && items.Count == itemsBefore)
            {
                // Nothing to set on any adapter: say which of the true reasons it is (no adapter of the kind, another maker, a driver that offers none), so the plan shows why instead of "already removed".
                var gap = AdapterAvailability.Explain(op, adapters);
                var code = gap.Gap switch
                {
                    AdapterGap.NoAdapter => Mesura.Core.Profiles.PlanReason.AdapterNonePrefix + gap.KindToken,
                    AdapterGap.OtherMaker => Mesura.Core.Profiles.PlanReason.AdapterMakerPrefix + gap.KindToken,
                    _ => Mesura.Core.Profiles.PlanReason.AdapterDriver,
                };
                return new(op, OperationState.Inapplicable, AdapterAvailability.Sentence(gap), items, code);
            }
        }

        foreach (var gpu in op.GpuSettings)
        {
            var wantedWord = gpu.Enabled ? "on" : "off";
            var reading = reader.ReadGpuFeature(gpu.Vendor, gpu.Feature);
            if (reading is null || reading.Availability == GpuAvailability.Unreadable)
            {
                unknown = true;
                items.Add(new ItemState($"{gpu.Vendor.ToUpperInvariant()} {gpu.Label}", "unknown", wantedWord, false, true));
                continue;
            }

            switch (reading.Availability)
            {
                case GpuAvailability.NoAdapter:
                    return new(op, OperationState.Inapplicable, $"This PC has no {gpu.Vendor.ToUpperInvariant()} graphics adapter.", items, Mesura.Core.Profiles.PlanReason.GpuNone);
                case GpuAvailability.NoDriver:
                    return new(op, OperationState.Inapplicable, $"The {gpu.Vendor.ToUpperInvariant()} graphics driver here has no {(gpu.IsNvidia ? "NVAPI driver-settings" : "ADLX")} interface, so {gpu.Label} can't be read or set.", items, Mesura.Core.Profiles.PlanReason.GpuDriver);
            }

            // 1.0 P1 (G-01): a GPU switch is for the GPU games run on. On a hybrid whose games run on another adapter, or where that can't be established, it is not for this PC,
            // whatever the driver says about this GPU: never written to an integrated GPU the games don't use, and never on a guess.
            switch (reading.Target)
            {
                case GpuTarget.NotGaming:
                    return new(op, OperationState.Inapplicable,
                        $"Not for this PC: {gpu.Label} is a setting of {reading.GpuName ?? $"the {gpu.Vendor.ToUpperInvariant()} GPU"}, and games here don't run on it. {reading.TargetNote}".TrimEnd(),
                        items, Mesura.Core.Profiles.PlanReason.GpuRoleNotGaming);
                case GpuTarget.Unknown:
                    return new(op, OperationState.Inapplicable,
                        $"Not applied on this PC: Mesura couldn't establish that games run on {reading.GpuName ?? $"the {gpu.Vendor.ToUpperInvariant()} GPU"}, so {gpu.Label} isn't changed on a guess. {reading.TargetNote}".TrimEnd(),
                        items, Mesura.Core.Profiles.PlanReason.GpuRoleUnknown);
            }

            var label = $"{reading.GpuName ?? gpu.Vendor.ToUpperInvariant()}: {gpu.Label}";
            if (reading.ReasonCode is { } why)
            {
                // 1.0 P6: a reason the driver's own state gives (NVIDIA's current global profile is not the Base Profile, R-N5).
                return new(op, OperationState.Inapplicable, reading.Note ?? $"{gpu.Label} can't be set here.", items, why);
            }

            if (reading.Supported is false)
            {
                return new(op, OperationState.Inapplicable, $"The driver says {reading.GpuName ?? "this GPU"} doesn't offer {gpu.Label}.", items, Mesura.Core.Profiles.PlanReason.GpuDriver);
            }

            if (!gpu.IsAntiLag)
            {
                // 1.0 P6: a setting with a value (NVIDIA's Base Profile, AMD's frame rate target, SAM, FreeSync), compared as state words. A value worked out from the display (the cap) needs the
                // display read now; without it nothing is planned.
                int? cap = null;
                if (gpu.Computed && (reader.ReadDisplaySync() is not { } facts || (cap = Mesura.Core.GpuControl.DisplaySync.Assess(facts).Cap) is null))
                {
                    unknown = true;
                    items.Add(new ItemState(label, GpuStateWords(reading.State), "a limit worked out from the display's refresh rate (not read)", false, true, gpu.Target, reading.State));
                    continue;
                }

                var desired = gpu.DesiredState(cap);
                if (reading.State is null || desired is null || reading.Supported is null)
                {
                    unknown = true;
                    items.Add(new ItemState(label, "unknown", GpuStateWords(desired), false, true));
                    continue;
                }

                items.Add(new ItemState(label, GpuStateWords(reading.State), GpuStateWords(desired), string.Equals(reading.State, desired, StringComparison.Ordinal), true, gpu.Target, reading.State, desired));
                continue;
            }

            if (reading.Supported is null || reading.Enabled is null)
            {
                unknown = true;
                items.Add(new ItemState(label, "unknown", wantedWord, false, true));
                continue;
            }

            if (gpu.Enabled && gpu.Feature == GpuSetting.AntiLag && reading.Level is not 0)
            {
                // Only the original Anti-Lag (level 0) is ever on. Anti-Lag Next (level 1) is a different feature and is never selected or changed; a level that can't be read is not guessed,
                // and the reason says so (1.0 P1, G-01: an older driver may not offer the interface that reports the level).
                if (reading.Level is null)
                {
                    items.Add(new ItemState(label, "unknown", wantedWord, false, true));
                    return new(op, OperationState.Unknown,
                        $"The driver doesn't report which {gpu.Label} level {reading.GpuName ?? "this GPU"} has selected, so Mesura doesn't turn {gpu.Label} on blind (only the original level is ever turned on).",
                        items, Mesura.Core.Profiles.PlanReason.GpuLevelUnreadable);
                }

                return new(op, OperationState.Blocked, reading.Level is 1
                    ? "Anti-Lag Next is the selected level; Mesura never enables or changes it."
                    : $"Anti-Lag reports an unknown level ({reading.Level}); only the original (level 0) is ever enabled.", items);
            }

            var current = reading.Enabled.Value ? "on" : "off";
            items.Add(new ItemState(label, current, wantedWord, reading.Enabled.Value == gpu.Enabled, true));
        }

        if (op.PowerSettings.Count > 0)
        {
            var active = reader.ReadPower().ActiveScheme;
            unknown |= active is null;
            foreach (var setting in op.PowerSettings)
            {
                var current = active is null ? null : reader.ReadPowerSetting(active, setting.Subgroup, setting.Setting);
                items.Add(current is null
                    ? new ItemState(setting.Target, "absent", setting.AcValue.ToString(CultureInfo.InvariantCulture), false, active is null)
                    : new ItemState(setting.Target, current.Value.ToString(CultureInfo.InvariantCulture),
                        setting.AcValue.ToString(CultureInfo.InvariantCulture), current.Value == setting.AcValue, true));
            }
        }

        if (op.PowerPlan is { IsMesuraPlan: true } mesuraPlan)
        {
            MesuraPlanItems(mesuraPlan, reader, items, ref unknown);
        }
        else if (op.PowerPlan is { } plan)
        {
            var power = reader.ReadPower();
            var installed = power.Schemes.Contains(plan.SchemeGuid.ToLowerInvariant());
            if (!installed && !plan.CreateIfMissing)
            {
                return new(op, OperationState.Inapplicable, $"The {plan.Name} scheme isn't installed on this PC.", []);
            }

            unknown |= power.ActiveScheme is null;
            items.Add(new ItemState(plan.Target, power.ActiveScheme ?? "unknown", plan.SchemeGuid.ToLowerInvariant(),
                string.Equals(power.ActiveScheme, plan.SchemeGuid, StringComparison.OrdinalIgnoreCase), true));
        }

        if (unknown)
        {
            return new(op, OperationState.Unknown, "Part of the current state couldn't be read.", items);
        }

        var present = items.Where(i => i.Present).ToList();
        if (present.Count == 0)
        {
            return new(op, OperationState.Inapplicable, "Nothing it changes is present on this system (already removed).", items);
        }

        var absentNote = present.Count < items.Count
            ? $" {items.Count - present.Count} of its components aren't present and are left out."
            : "";
        if (present.All(i => i.Matches))
        {
            if (op.Effect is { } expected)
            {
                if (effect is null)
                {
                    return new(op, OperationState.Unknown, "The value is stored, but whether Windows has it in effect couldn't be read.", items);
                }

                if (!string.Equals(effect, expected.Expect, StringComparison.OrdinalIgnoreCase))
                {
                    items.Add(new ItemState($"in effect ({expected.Kind})", effect, expected.Expect, false, true));
                    var until = op.Activation switch
                    {
                        Activation.SignOut => "sign out and back in",
                        Activation.ExplorerRestart => "restart Explorer or sign out",
                        _ => "restart Windows",
                    };
                    return new(op, OperationState.PendingRestart, $"The value is stored, but Windows reports the setting isn't in effect yet; {until}.", items);
                }
            }

            return new(op, OperationState.Applied, "Already in the target state; nothing to do." + absentNote, items);
        }

        return present.Any(i => i.Matches)
            ? new(op, OperationState.Partial, "Partly in the target state." + absentNote, items)
            : new(op, OperationState.NotApplied, "Not applied." + absentNote, items);
    }

    /// <summary>Whether this PC meets a requirement: yes, no, or <c>null</c> when the reader can't tell.</summary>
    public static bool? RequirementHolds(DeviceRequirement requirement, ISystemReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (requirement is DeviceRequirement.SingleDisplay or DeviceRequirement.DisplayOnGamingGpu or DeviceRequirement.VrrActive or DeviceRequirement.RefreshAtMax or DeviceRequirement.AnyVrrActive)
        {
            // 1.0 P6: read fresh each time (the display, its refresh rate and its variable refresh can change between the plan and the write).
            if (reader.ReadDisplaySync() is not { } facts)
            {
                return null;
            }

            var verdict = Mesura.Core.GpuControl.DisplaySync.Assess(facts);
            return requirement switch
            {
                DeviceRequirement.SingleDisplay => verdict.Single,
                DeviceRequirement.DisplayOnGamingGpu => verdict.OnGamingGpu,
                DeviceRequirement.VrrActive => verdict.VrrActive,
                DeviceRequirement.RefreshAtMax => verdict.AtHighestRefresh,
                _ => verdict.AnyVrrActive,
            };
        }

        return requirement switch
        {
            DeviceRequirement.NoBattery => reader.HasBattery is null ? null : !reader.HasBattery.Value,
            DeviceRequirement.ProEdition => reader.PolicyEdition,
            DeviceRequirement.Ram16Gb => reader.PhysicalMemoryBytes is null ? null : reader.PhysicalMemoryBytes.Value >= 15UL * 1024 * 1024 * 1024,
            DeviceRequirement.HybridCpu => reader.HybridCpu,
            _ => reader.ModernStandby is null ? null : !reader.ModernStandby.Value,
        };
    }

    /// <summary>A GPU state word (<see cref="GpuSetting.DesiredState"/>) as a preview shows it: <c>user:1</c> is "1, set in the profile", <c>on:138</c> is "on at 138 FPS".</summary>
    public static string GpuStateWords(string? state)
    {
        if (state is null)
        {
            return "unknown";
        }

        var (kind, value) = state.IndexOf(':', StringComparison.Ordinal) is var at and > 0 ? (state[..at], state[(at + 1)..]) : (state, "");
        return kind switch
        {
            "user" => $"{value} (set in the Base Profile)",
            "absent" => "not set (the driver's default)",
            "predefined" => $"{value} (NVIDIA's predefined value)",
            "inherited" => $"{value} (inherited from another profile)",
            "on" when value.Length > 0 => $"on at {value} FPS",
            _ => state,
        };
    }

    /// <summary>The plan's reason code for an unmet display requirement (1.0 P6, research 07-H.3); the older requirements are worded by the planner from the operation.</summary>
    private static string? RequirementCode(DeviceRequirement requirement) => requirement switch
    {
        DeviceRequirement.SingleDisplay => Mesura.Core.Profiles.PlanReason.DisplayMulti,
        DeviceRequirement.DisplayOnGamingGpu => Mesura.Core.Profiles.PlanReason.GpuRoleDisplayMismatch,
        DeviceRequirement.VrrActive or DeviceRequirement.AnyVrrActive => Mesura.Core.Profiles.PlanReason.DisplayNotVrr,
        DeviceRequirement.RefreshAtMax => Mesura.Core.Profiles.PlanReason.DisplayRefreshBelowMax,
        _ => null,
    };

    private static (string Unmet, string Unread) RequirementWords(DeviceRequirement requirement) => requirement switch
    {
        DeviceRequirement.NoBattery => ("Meant for PCs without a battery (desktops); this PC has one, so it would cost battery life.",
            "Couldn't tell whether this PC has a battery, so it is left alone."),
        DeviceRequirement.ProEdition => ("This is a Windows Home edition, which doesn't apply this machine policy; the value would be written and ignored.",
            "Couldn't tell which Windows edition this is, so this machine policy is left alone."),
        DeviceRequirement.Ram16Gb => ("This PC has less than 16 GB of memory: the setting trades memory for CPU time, so it is left alone.",
            "Couldn't tell how much memory this PC has, so it is left alone."),
        DeviceRequirement.HybridCpu => ("This PC's processor has one kind of core, so a preference between core types means nothing here.",
            "Couldn't tell whether this processor has more than one kind of core, so it is left alone."),
        DeviceRequirement.SingleDisplay => ("More than one display is active: a driver frame limit is one number for every display, and no single limit is right for two, so the variable-refresh set is left out.",
            "Couldn't read which displays are active, so the variable-refresh set is left alone."),
        DeviceRequirement.DisplayOnGamingGpu => ("The display is connected to another graphics adapter than the one games run on, so how frames reach it is ambiguous; the variable-refresh set is left out.",
            "Couldn't establish which adapter games run on or which drives the display, so the variable-refresh set is left alone."),
        DeviceRequirement.VrrActive => ("Variable refresh (G-SYNC, G-SYNC Compatible or FreeSync) is not on for this display; Mesura fits the driver to variable refresh you turned on, and never limits frames without it.",
            "Couldn't read from the graphics driver whether variable refresh is on for this display, so nothing is changed on a guess."),
        DeviceRequirement.RefreshAtMax => ("The display runs below the highest refresh rate Windows offers; a limit worked out for this rate would be wrong once it is raised, so set the highest rate first.",
            "Couldn't read the display's refresh rate or the highest one offered, so no limit is worked out."),
        DeviceRequirement.AnyVrrActive => ("No display has variable refresh on, so Windows' variable refresh switch would change nothing here.",
            "Couldn't read from the graphics drivers whether any display has variable refresh on, so the switch is left alone."),
        _ => ("This is a Modern Standby PC: Windows offers only the Balanced plan here; use Settings > System > Power > Power mode instead.",
            "Couldn't tell whether this is a Modern Standby PC, so it is left alone."),
    };

    /// <summary>
    /// The state of a Mesura plan: the scheme is installed, it is the active one, and every value that applies to this PC reads as the
    /// plan says (before the scheme exists, the values are read from the Balanced scheme it would be copied from, so the preview shows
    /// what would change). A setting this PC doesn't register is left out, as everywhere else.
    /// </summary>
    private static void MesuraPlanItems(PowerPlanSetting plan, ISystemReader reader, List<ItemState> items, ref bool unknown)
    {
        var power = reader.ReadPower();
        var installed = power.Schemes.Contains(plan.SchemeGuid.ToLowerInvariant());
        unknown |= power.ActiveScheme is null;
        items.Add(new ItemState($"power scheme {plan.Name}", installed ? "installed" : "not installed", "installed", installed, true));
        items.Add(new ItemState(plan.Target, power.ActiveScheme ?? "unknown", plan.SchemeGuid.ToLowerInvariant(),
            string.Equals(power.ActiveScheme, plan.SchemeGuid, StringComparison.OrdinalIgnoreCase), true));
        var scheme = installed ? plan.SchemeGuid : plan.BasedOn!;
        foreach (var value in plan.PlanValues)
        {
            var applies = true;
            foreach (var need in value.Needs)
            {
                // A requirement that can't be read leaves the value out (as the apply does); it doesn't make the whole plan unknown.
                applies &= RequirementHolds(need, reader) == true;
            }

            if (!applies)
            {
                continue;
            }

            foreach (var (wanted, dc) in new[] { (value.Ac, false), (value.Dc, true) })
            {
                if (wanted is not { } target)
                {
                    continue;
                }

                var current = dc ? reader.ReadPowerSettingDc(scheme, value.Subgroup, value.Setting) : reader.ReadPowerSetting(scheme, value.Subgroup, value.Setting);
                var name = $"power: {value.Name} ({(dc ? "on battery" : "on AC")})";
                items.Add(current is null
                    ? new ItemState(name, "absent", target.ToString(CultureInfo.InvariantCulture), false, false)
                    : new ItemState(name, current.Value.ToString(CultureInfo.InvariantCulture), target.ToString(CultureInfo.InvariantCulture), current.Value == target, true));
            }
        }
    }

    /// <summary>Whether a registry reading equals a target value (a DWORD compared as a number).</summary>
    public static bool Matches(RegistryReading reading, RegistryKind kind, string value)
    {
        ArgumentNullException.ThrowIfNull(reading);
        if (!reading.ValueExists || reading.Value is null || reading.Kind != kind)
        {
            return false; // a value of another type isn't the target, even when its text is the same
        }

        return kind switch
        {
            RegistryKind.DWord => uint.TryParse(reading.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var a)
                && uint.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var b) && a == b,
            RegistryKind.Binary => string.Equals(NormalizeHex(reading.Value), NormalizeHex(value), StringComparison.Ordinal),
            _ => string.Equals(reading.Value, value, StringComparison.Ordinal),
        };
    }

    /// <summary>
    /// Whether a registry setting is already in its target state: the target value, or no value at all when the target
    /// is Windows' default (<see cref="RegistrySetting.AbsentMatches"/>).
    /// </summary>
    public static bool IsMet(RegistrySetting setting, RegistryReading reading)
    {
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(reading);
        if (reading.Unreadable)
        {
            return false;
        }

        if (setting.ClearBits != 0)
        {
            return reading.ValueExists ? BitField(reading) is { } bits && (bits & setting.ClearBits) == 0 : setting.AbsentMatches;
        }

        if (setting.SetBits != 0)
        {
            return reading.ValueExists ? BitField(reading) is { } set && (set & setting.SetBits) == setting.SetBits : setting.AbsentMatches;
        }

        return Matches(reading, setting.Kind, setting.Value) || (setting.AbsentMatches && !reading.ValueExists);
    }

    /// <summary>Hex bytes in one spelling (lower case, comma-separated, no spaces) so two readings of the same bytes compare equal.</summary>
    public static string NormalizeHex(string hex) =>
        string.Join(',', hex.Split([',', ' ', '-'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(b => b.ToLowerInvariant().PadLeft(2, '0')));

    /// <summary>A value read as a number (a DWORD, or a decimal string), or <c>null</c> when it isn't one.</summary>
    public static uint? BitField(RegistryReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        return reading.ValueExists && reading.Kind is not null
            && uint.TryParse(reading.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var bits) ? bits : null;
    }

    /// <summary>
    /// The value and type a setting writes over a reading: the catalog value, or for a bit field the value as found with
    /// only the setting's bits cleared, in the type it already has. <c>null</c> when a bit field holds something that isn't
    /// a number, which is left alone.
    /// </summary>
    public static (RegistryKind Kind, string Value)? ValueToWrite(RegistrySetting setting, RegistryReading reading)
    {
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(reading);
        if ((setting.ClearBits == 0 && setting.SetBits == 0) || !reading.ValueExists)
        {
            return (setting.Kind, setting.Value);
        }

        return BitField(reading) is { } bits
            ? (reading.Kind!.Value, ((bits & ~setting.ClearBits) | setting.SetBits).ToString(CultureInfo.InvariantCulture))
            : null;
    }

    private static ItemState RegistryItem(RegistrySetting setting, RegistryReading reading) =>
        new(setting.Target, reading.ValueExists ? reading.Value ?? "" : NotSet,
            setting.ClearBits != 0
                ? $"bit 0x{setting.ClearBits:X} cleared, other bits kept ({(reading.ValueExists ? ValueToWrite(setting, reading)?.Value ?? "not a number" : setting.Value)})"
                : setting.SetBits != 0
                    ? $"bit 0x{setting.SetBits:X} set, other bits kept ({(reading.ValueExists ? ValueToWrite(setting, reading)?.Value ?? "not a number" : setting.Value)})"
                    : setting.AbsentMatches ? $"{setting.Value} or {NotSet} (Windows' default)" : setting.Value,
            IsMet(setting, reading), true);

    private static ItemState ServiceItem(ServiceSetting setting, ServiceReading reading) =>
        reading.Exists
            ? new(setting.Target, StartName(reading.Start), setting.Start.ToString(), reading.Start == (int)setting.Start, true)
            : new(setting.Target, "absent", setting.Start.ToString(), false, false);

    public static string StartName(int? start) => start switch
    {
        0 => "Boot",
        1 => "System",
        2 => "Automatic",
        3 => "Manual",
        4 => "Disabled",
        null => "unknown",
        _ => start.Value.ToString(CultureInfo.InvariantCulture),
    };

    private static OperationEvaluation Observe(WindowsOperation op, ObservationSetting observation, ISystemReader reader)
    {
        var items = new List<ItemState>();
        if (observation.Service is { } name)
        {
            var service = reader.ReadService(name);
            items.Add(new ItemState($"service {name}", service.Exists ? StartName(service.Start) : "absent", "", false, service.Exists));
        }

        foreach (var read in observation.Reads)
        {
            var reading = reader.ReadRegistry(read.Hive, read.Path, read.Name);
            items.Add(new ItemState(read.Target, reading.ValueExists ? reading.Value ?? "" : NotSet, "", false, reading.KeyExists));
        }

        return new(op, OperationState.Observation, $"Shown only; change it in Windows ({observation.OpenUri}).", items);
    }
}
