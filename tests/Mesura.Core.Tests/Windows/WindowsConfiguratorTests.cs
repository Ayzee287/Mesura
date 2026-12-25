using Mesura.Core.Setup;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Windows;

/// <summary>The process "died" at this write (0.8 crash tests): nothing in the engine catches it.</summary>
internal sealed class SimulatedCrash(int write) : Exception($"simulated crash at write {write}");

/// <summary>An in-memory Windows: registry values, service start types, features and power schemes, read and written.</summary>
internal sealed class FakeWindows : ISystemReader, IWindowsWriter
{
    public Dictionary<string, (RegistryKind Kind, string Value)> Registry { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> Services { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, FeatureState> Features { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Schemes { get; } = new(StringComparer.OrdinalIgnoreCase) { "381b4222-f694-41f0-9685-ff5bb260df2e" };
    public string? Active { get; set; } = "381b4222-f694-41f0-9685-ff5bb260df2e";
    public HashSet<string> Protected { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Writes { get; } = [];

    /// <summary>
    /// Simulates the process dying (0.8 crash tests): the write with this number (1 = the first write call of any kind) throws
    /// <see cref="SimulatedCrash"/> before it takes effect, an exception no engine code catches, as a killed process never returns.
    /// </summary>
    public int? CrashAtWrite { get; set; }

    /// <summary>How many write calls were made (of any kind).</summary>
    public int WriteCalls { get; private set; }

    /// <summary>1.0 F0 (F0-03): the lease the engine gets for a transaction; unlocked unless a test makes another Mesura change hold it.</summary>
    public IWriteLease Lease { get; set; } = WriteLease.Unlocked;

    /// <summary>What each transaction asked the lease for, in order.</summary>
    public List<string> LeasePurposes { get; } = [];

    public IWriteLease BeginWrites(string purpose)
    {
        LeasePurposes.Add(purpose);
        return Lease;
    }

    private void Tick()
    {
        WriteCalls++;
        if (WriteCalls == CrashAtWrite)
        {
            throw new SimulatedCrash(WriteCalls);
        }
    }

    public int Build { get; set; } = 26100;
    public bool IsElevated { get; set; } = true;
    /// <summary>The signed-in user, and this process runs as them (0.9: what app removal needs; a test of another account sets its own).</summary>
    public UserContext User { get; set; } = new("S-1-5-21-1-1-1-1001", "PC-owner", "", ProcessIsUser: true);

    /// <summary>A desktop by default: no battery, not Modern Standby.</summary>
    public bool? HasBattery { get; set; } = false;

    public bool? ModernStandby { get; set; } = false;

    /// <summary>A processor with one kind of core by default.</summary>
    public bool? HybridCpu { get; set; } = false;
    public bool? PolicyEdition { get; set; } = true;

    /// <summary>Installed memory; unread by default, as before the profile tests needed it.</summary>
    public ulong? PhysicalMemoryBytes { get; set; }

    private static string Key(string hive, string path, string name) => $@"{hive}\{path}\{name}";

    public RegistryReading ReadRegistry(string hive, string path, string name) =>
        Unreadable.Contains(Key(hive, path, name)) ? RegistryReading.Failed
        : Registry.TryGetValue(Key(hive, path, name), out var v)
            ? new RegistryReading(true, true, ExpandKeys.Contains(Key(hive, path, name)) ? null : v.Kind, v.Value)
            : new RegistryReading(KeyExists(hive, path), false, null, null);

    /// <summary>Values whose read fails (access denied): nothing is known about them.</summary>
    public HashSet<string> Unreadable { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Values whose write is refused before it takes effect (a locked key).</summary>
    public HashSet<string> RefuseWrite { get; } = new(StringComparer.OrdinalIgnoreCase);

    public ServiceReading ReadService(string name) => Services.TryGetValue(name, out var s) ? new ServiceReading(true, s) : ServiceReading.Absent;

    public FeatureState ReadFeature(string name) => Features.GetValueOrDefault(name, FeatureState.Absent);

    /// <summary>Scheduled tasks by full path; a task not listed is absent.</summary>
    public Dictionary<string, FeatureState> Tasks { get; } = new(StringComparer.OrdinalIgnoreCase);

    public FeatureState ReadTask(string path) => Tasks.GetValueOrDefault(path, FeatureState.Absent);

    public void SetTaskEnabled(string path, bool enabled)
    {
        Tick();
        Writes.Add("task " + path);
        Tasks[path] = enabled ? FeatureState.Enabled : FeatureState.Disabled;
    }

    /// <summary>Global TCP settings by netsh name; one not listed can't be read. <see cref="TcpKeeps"/> false: writes don't stick.</summary>
    public Dictionary<string, string> Tcp { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool TcpKeeps { get; set; } = true;

    public string? ReadTcpGlobal(string name) => Tcp.TryGetValue(name, out var value) ? value : null;

    public void SetTcpGlobal(string name, string value)
    {
        Tick();
        if (!TcpGlobalSetting.IsAllowed(name, value))
        {
            throw new ArgumentException($"not allowed: {name}={value}");
        }

        Writes.Add($"tcp {name}={value}");
        if (TcpKeeps)
        {
            Tcp[name] = value;
        }
    }

    /// <summary>Asked at every reading of the power plans: <c>true</c> means Windows didn't answer, which the system reader reports as no active plan and an empty list.</summary>
    public Func<bool>? PowerUnreadable { get; set; }

    public PowerReading ReadPower() => PowerUnreadable?.Invoke() == true ? new(null, new HashSet<string>()) : new(Active, Schemes);

    /// <summary>Power settings by "scheme|setting" (the subgroup isn't needed to tell them apart in the fake).</summary>
    public Dictionary<string, uint> PowerSettings { get; } = new(StringComparer.OrdinalIgnoreCase);

    public uint? ReadPowerSetting(string scheme, string subgroup, string setting) =>
        PowerSettings.TryGetValue($"{scheme}|{setting}", out var v) ? v : null;

    public void SetPowerSetting(string scheme, string subgroup, string setting, uint acValue)
    {
        Tick();
        Writes.Add($"power {setting}={acValue}");
        PowerSettings[$"{scheme}|{setting}"] = acValue;
    }

    /// <summary>What Windows reports for an effect check (gpuScheduling, ntfsLastAccess): enabled, disabled, unsupported or null (unreadable).</summary>
    public string? Effect { get; set; }

    public string? ReadEffect(string kind) => Effect;

    /// <summary>Battery (DC) values by "scheme|setting".</summary>
    public Dictionary<string, uint> PowerSettingsDc { get; } = new(StringComparer.OrdinalIgnoreCase);

    public uint? ReadPowerSettingDc(string scheme, string subgroup, string setting) =>
        PowerSettingsDc.TryGetValue($"{scheme}|{setting}", out var v) ? v : null;

    /// <summary>When set, writing this setting to a scheme fails (a tool that refuses).</summary>
    public string? FailSchemeValue { get; set; }

    public void DuplicatePowerScheme(string sourceGuid, string newGuid, string name, string description)
    {
        Tick();
        if (!Schemes.Contains(sourceGuid))
        {
            throw new InvalidOperationException($"powercfg couldn't copy {sourceGuid} (exit code 1).");
        }

        Writes.Add($"duplicate {sourceGuid} -> {newGuid} '{name}'");
        Schemes.Add(newGuid);
        foreach (var (key, value) in PowerSettings.Where(p => p.Key.StartsWith(sourceGuid + "|", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            PowerSettings[newGuid + key[sourceGuid.Length..]] = value;
        }

        foreach (var (key, value) in PowerSettingsDc.Where(p => p.Key.StartsWith(sourceGuid + "|", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            PowerSettingsDc[newGuid + key[sourceGuid.Length..]] = value;
        }
    }

    public void SetSchemeValue(string scheme, string subgroup, string setting, uint value, bool dc)
    {
        Tick();
        if (string.Equals(FailSchemeValue, setting, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("powercfg refused");
        }

        Writes.Add($"scheme {scheme} {(dc ? "dc" : "ac")} {setting}={value}");
        (dc ? PowerSettingsDc : PowerSettings)[$"{scheme}|{setting}"] = value;
    }

    /// <summary>The network adapters the fake reports; <c>null</c>: they can't be read.</summary>
    public List<AdapterReading>? Adapters { get; set; } = [];

    /// <summary>False: the driver accepts a write and then reports the old value again.</summary>
    public bool DriverKeeps { get; set; } = true;

    /// <summary>True: an adapter whose setting changed does not come back up.</summary>
    public bool AdapterStaysDown { get; set; }

    /// <summary>A setting whose write the tool refuses (a driver that rejects the value).</summary>
    public string? FailAdapterKey { get; set; }

    /// <summary>
    /// With <see cref="FailAdapterKey"/>: the exception the writer throws, as <c>WindowsWriter</c> does with the PowerShell error it decoded (product quality
    /// Phase 1, MQ-07); <c>null</c>: a plain one without a cause.
    /// </summary>
    public WindowsWriteException? FailAdapterWith { get; set; }

    /// <summary>Called after each registry value write took effect, with the value's full key (a test changes the PC between the write and its read-back).</summary>
    public Action<string>? AfterRegistryWrite { get; set; }

    public IReadOnlyList<AdapterReading>? ReadAdapters() => Adapters?.ToList();

    /// <summary>What the GPU driver says about Anti-Lag (the only GPU switch there is); <c>null</c>: no driver can be asked.</summary>
    public GpuFeatureReading? Gpu { get; set; }

    /// <summary>True: the GPU writer answers success and the driver keeps the old state.</summary>
    public bool GpuIgnoresWrites { get; set; }

    /// <summary>True: the GPU writer throws, as it does when its own independent reading does not confirm the change.</summary>
    public bool GpuWriterRefuses { get; set; }

    private bool? _gpuBefore;

    /// <summary>Called on each GPU reading with how many came before it; a test can make the PC change between the evaluation and the write (1.0 P1).</summary>
    public Func<int, GpuFeatureReading?, GpuFeatureReading?>? GpuReadHook { get; set; }

    private int _gpuReads;

    /// <summary>How many GPU readings came before the first GPU write (so a test knows which reading is the one the engine takes just before it writes).</summary>
    public int? GpuReadsAtWrite { get; private set; }

    public GpuFeatureReading? ReadGpuFeature(string vendor, string feature)
    {
        if (!GpuSetting.IsAllowed(vendor, feature))
        {
            // 1.0 P6: the other GPU settings, each by "vendor feature"; one not listed can't be asked.
            if (!GpuValues.TryGetValue($"{vendor} {feature}", out var value))
            {
                return null;
            }

            return GpuReadHook is { } valueHook ? valueHook(_gpuReads++, value) : Count(value);
        }

        return GpuReadHook is { } hook ? hook(_gpuReads++, Gpu) : Count(Gpu);
    }

    /// <summary>1.0 P6: the facts of the variable-refresh set's conditions; <c>null</c>: they can't be read.</summary>
    public Mesura.Core.GpuControl.DisplaySyncFacts? DisplaySync { get; set; }

    /// <summary>Called on each display reading with how many came before it (a test changes the display between the plan and the write).</summary>
    public Func<int, Mesura.Core.GpuControl.DisplaySyncFacts?, Mesura.Core.GpuControl.DisplaySyncFacts?>? DisplayReadHook { get; set; }

    private int _displayReads;

    public Mesura.Core.GpuControl.DisplaySyncFacts? ReadDisplaySync() => DisplayReadHook is { } hook ? hook(_displayReads++, DisplaySync) : DisplaySync;

    /// <summary>1.0 P6: what the drivers say about each other GPU setting, by "vendor feature" (<c>nvidia power-mode</c>), with its state words.</summary>
    public Dictionary<string, GpuFeatureReading> GpuValues { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every value write the engine asked for, in order.</summary>
    public List<GpuWriteRequest> GpuRequests { get; } = [];

    /// <summary>Settings ("vendor feature") whose writer refuses with nothing changed, or changes and fails without putting it back.</summary>
    public HashSet<string> GpuValueRefuses { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> GpuValueLeavesItChanged { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Settings whose writer says the driver needs a restart (AMD SAM, ADLX_RESET_NEEDED).</summary>
    public HashSet<string> GpuValueRestartNeeded { get; } = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, (string Key, string? State)> _valueBefore = new(StringComparer.Ordinal);

    public GpuWriteResult SetGpuValue(GpuWriteRequest request, string changeId)
    {
        Tick();
        GpuReadsAtWrite ??= _gpuReads;
        GpuChangeIds.Add(changeId);
        GpuRequests.Add(request);
        Events?.Add($"write {changeId}");
        var key = $"{request.Vendor} {request.Feature}";
        Writes.Add($"gpu {key}={request.Value?.ToString(global::System.Globalization.CultureInfo.InvariantCulture) ?? (request.Enabled ? "on" : "off")}");
        if (GpuValueRefuses.Contains(key))
        {
            throw new GpuWriteException("The driver refused the change.", nothingLeft: true);
        }

        var reading = GpuValues[key];
        _valueBefore[changeId] = (key, reading.State);
        if (GpuValueRestartNeeded.Contains(key))
        {
            // The driver took it and needs a restart: the reading still shows the state from before.
            return new GpuWriteResult(changeId, "restart needed", RestartNeeded: true);
        }

        var state = request.Vendor == GpuSetting.Nvidia ? $"user:{request.Value}"
            : request.Feature == GpuSetting.FrameRateTarget ? $"on:{request.Value}"
            : request.Enabled ? "on" : "off";
        if (!GpuIgnoresWrites)
        {
            GpuValues[key] = reading with { State = state };
        }

        if (GpuValueLeavesItChanged.Contains(key))
        {
            throw new GpuWriteException("The driver took the change and the read-back failed; putting it back did not finish.", nothingLeft: false);
        }

        return new GpuWriteResult(changeId, "ok");
    }

    private GpuFeatureReading? Count(GpuFeatureReading? reading)
    {
        _gpuReads++;
        return reading;
    }

    /// <summary>True: the GPU writer changes the switch and then fails without being able to put it back (a <see cref="GpuWriteException"/> that leaves something).</summary>
    public bool GpuWriterLeavesItChanged { get; set; }

    /// <summary>With <see cref="GpuWriterLeavesItChanged"/>: the writer wrongly says nothing is left (the engine must not believe it without its own reading).</summary>
    public bool GpuWriterClaimsNothingLeft { get; set; }

    /// <summary>Every GPU change id the writer was handed, in order (1.0 P2: the engine makes them).</summary>
    public List<string> GpuChangeIds { get; } = [];

    /// <summary>Where a test logs what happened in order (the journal's records and the driver writes), to check that the journal comes first.</summary>
    public List<string>? Events { get; set; }

    public GpuWriteResult SetGpuFeature(string vendor, string feature, int gpuIndex, bool enabled, string changeId)
    {
        Tick();   // the process can die here, before the driver is touched (0.8 crash tests; GPU writes count since 1.0 P2)
        GpuReadsAtWrite ??= _gpuReads;
        GpuChangeIds.Add(changeId);
        Events?.Add($"write {changeId}");
        Writes.Add($"gpu {vendor} {feature} #{gpuIndex}={enabled}");
        if (GpuWriterRefuses)
        {
            // The real writer's refusal: the driver said no, and its record was put back and read back.
            throw new GpuWriteException("The driver refused the change (NotSupported).", nothingLeft: true);
        }

        _gpuBefore = Gpu!.Enabled;
        if (!GpuIgnoresWrites)
        {
            Gpu = Gpu with { Enabled = enabled };
        }

        if (GpuWriterLeavesItChanged)
        {
            throw new GpuWriteException("The driver took the change and the read-back failed; putting it back did not finish.", nothingLeft: GpuWriterClaimsNothingLeft);
        }

        return new GpuWriteResult(changeId, "ok");
    }

    /// <summary>The sets the engine handed over (1.0 P7), each as its list of requests.</summary>
    public List<IReadOnlyList<GpuWriteRequest>> GpuSets { get; } = [];

    /// <summary>
    /// 1.0 P7: NVIDIA's variable-refresh set as the model of one transaction: a refusal of any half changes nothing (nothing is saved); otherwise every half takes, and a setting in
    /// <see cref="GpuValueLeavesItChanged"/> makes the writer fail afterwards with something left.
    /// </summary>
    public void SetGpuSet(IReadOnlyList<(GpuWriteRequest Request, string ChangeId)> items)
    {
        Tick();
        GpuReadsAtWrite ??= _gpuReads;
        GpuSets.Add([.. items.Select(i => i.Request)]);
        foreach (var (request, changeId) in items)
        {
            GpuChangeIds.Add(changeId);
            GpuRequests.Add(request);
            Events?.Add($"write {changeId}");
        }

        if (items.Any(i => GpuValueRefuses.Contains($"{i.Request.Vendor} {i.Request.Feature}")))
        {
            throw new GpuWriteException("The driver refused the set; nothing was saved.", nothingLeft: true);
        }

        foreach (var (request, changeId) in items)
        {
            var key = $"{request.Vendor} {request.Feature}";
            Writes.Add($"gpu {key}={request.Value?.ToString(global::System.Globalization.CultureInfo.InvariantCulture)}");
            _valueBefore[changeId] = (key, GpuValues[key].State);
            if (!GpuIgnoresWrites)
            {
                GpuValues[key] = GpuValues[key] with { State = $"user:{request.Value}" };
            }
        }

        if (items.Any(i => GpuValueLeavesItChanged.Contains($"{i.Request.Vendor} {i.Request.Feature}")))
        {
            throw new GpuWriteException("The save was not confirmed and putting it back did not finish.", nothingLeft: false);
        }
    }

    public void UndoGpuChange(string changeId)
    {
        Writes.Add($"gpu undo {changeId}");
        if (GpuUndoRefuses.Contains(changeId))
        {
            // 1.0 F3 (F3-05): the writer's undo not confirmed (a refused put-back, a read-back that doesn't show it): WindowsWriter throws, as here.
            throw new InvalidOperationException($"The GPU change {changeId} was not put back: Put back, but a new reading differs from the state before.");
        }

        GpuOpen[changeId] = false;   // the writer's record now says Reverted
        if (_valueBefore.TryGetValue(changeId, out var before))
        {
            GpuValues[before.Key] = GpuValues[before.Key] with { State = before.State };
            return;
        }

        if (Gpu is not null)
        {
            Gpu = Gpu with { Enabled = _gpuBefore ?? Gpu.Enabled };
        }
    }

    /// <summary>1.0 F3 (F3-05): the ids whose undo the writer doesn't confirm (it throws).</summary>
    public HashSet<string> GpuUndoRefuses { get; } = new(StringComparer.Ordinal);

    /// <summary>1.0 F3 (F3-05): what the writer's records say about each id (open, closed, or absent = can't tell); a confirmed undo closes it.</summary>
    public Dictionary<string, bool?> GpuOpen { get; } = new(StringComparer.Ordinal);

    public bool? GpuChangeOpen(string changeId) => GpuOpen.TryGetValue(changeId, out var open) ? open : null;

    private void ChangeAdapter(string guid, Func<AdapterReading, AdapterReading> change)
    {
        var at = Adapters!.FindIndex(a => string.Equals(a.InterfaceGuid, guid, StringComparison.OrdinalIgnoreCase));
        Assert.True(at >= 0, "the writer was asked for an adapter the PC doesn't have: " + guid);
        var changed = DriverKeeps ? change(Adapters[at]) : Adapters[at];
        Adapters[at] = AdapterStaysDown ? changed with { Up = false } : changed;
    }

    public void SetAdapterProperty(string interfaceGuid, string keyword, string registryValue)
    {
        Tick();
        if (string.Equals(FailAdapterKey, keyword, StringComparison.OrdinalIgnoreCase))
        {
            throw FailAdapterWith ?? new InvalidOperationException("Windows couldn't change the adapter");
        }

        Writes.Add($"adapter {interfaceGuid} {keyword}={registryValue}");
        ChangeAdapter(interfaceGuid, a => a with
        {
            Properties = a.Properties.ToDictionary(p => p.Key, p => p.Key == keyword ? p.Value with { RegistryValue = registryValue } : p.Value, StringComparer.OrdinalIgnoreCase),
        });
    }

    public void SetAdapterBinding(string interfaceGuid, string componentId, bool enabled)
    {
        Tick();
        Writes.Add($"adapter {interfaceGuid} {componentId}={enabled}");
        ChangeAdapter(interfaceGuid, a => a with
        {
            Bindings = a.Bindings.ToDictionary(b => b.Key, b => b.Key == componentId ? enabled : b.Value, StringComparer.OrdinalIgnoreCase),
        });
    }

    public void SetAdapterPower(string interfaceGuid, bool allowTurnOff)
    {
        Tick();
        Writes.Add($"adapter {interfaceGuid} power={allowTurnOff}");
        ChangeAdapter(interfaceGuid, a => a with { AllowTurnOff = allowTurnOff });
    }

    /// <summary>The values written as REG_EXPAND_SZ (the cursor bonus); the fake reads them back as plain strings, as the real reader does.</summary>
    public List<string> ExpandWrites { get; } = [];

    /// <summary>Keys that hold a REG_EXPAND_SZ value: the real reader returns such a value without a kind, and so does the fake.</summary>
    public HashSet<string> ExpandKeys { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void SetRegistryExpandString(string hive, string path, string name, string value)
    {
        SetRegistry(hive, path, name, RegistryKind.String, value);
        ExpandWrites.Add(Key(hive, path, name));
        ExpandKeys.Add(Key(hive, path, name));
    }

    public void SetRegistry(string hive, string path, string name, RegistryKind kind, string value)
    {
        Tick();
        var key = Key(hive, path, name);
        if (RefuseWrite.Contains(key))
        {
            throw new UnauthorizedAccessException("access denied");
        }

        Writes.Add(key);
        Keys.Add($@"{hive}\{path}");
        if (!Protected.Contains(key))
        {
            Registry[key] = (kind, value); // a protected value silently refuses, as a policy-owned key does
            ExpandKeys.Remove(key);
        }

        AfterRegistryWrite?.Invoke(key);
        if (FailAfterWrite.Contains(key))
        {
            throw new IOException("the write took effect, then the call failed");
        }
    }

    /// <summary>Runs just before a token string is compared and replaced (1.0 P5): a test makes another program change the value in between.</summary>
    public Action? BeforeReplace { get; set; }

    /// <summary>The token string writes, as "expected -> replacement" (null shown as &lt;none&gt;).</summary>
    public List<string> Replacements { get; } = [];

    public void ReplaceRegistryString(string hive, string path, string name, string? expected, string? replacement)
    {
        Tick();
        if (!RegistryTokenSetting.IsLocation(hive, path, name))
        {
            throw new ArgumentException("not the token string");
        }

        BeforeReplace?.Invoke();
        var key = Key(hive, path, name);
        if (RefuseWrite.Contains(key))
        {
            throw new UnauthorizedAccessException("access denied");
        }

        var exists = Registry.TryGetValue(key, out var found);
        var same = expected is null ? !exists : exists && found.Kind == RegistryKind.String && found.Value == expected && !ExpandKeys.Contains(key);
        if (!same)
        {
            throw new InvalidOperationException("changed since Mesura read it");
        }

        Writes.Add(key);
        Replacements.Add($"{expected ?? "<none>"} -> {replacement ?? "<none>"}");
        if (Protected.Contains(key))
        {
            return; // silently refused, as a policy-owned value is
        }

        if (replacement is null)
        {
            Registry.Remove(key);
        }
        else
        {
            Keys.Add($@"{hive}\{path}");
            Registry[key] = (RegistryKind.String, replacement);
        }

        if (FailAfterWrite.Contains(key))
        {
            throw new IOException("the write took effect, then the call failed");
        }
    }

    /// <summary>Values whose write takes effect and then reports a failure (a tool that half-worked).</summary>
    public HashSet<string> FailAfterWrite { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void DeleteRegistry(string hive, string path, string name)
    {
        Tick();
        Writes.Add("delete " + Key(hive, path, name));
        Registry.Remove(Key(hive, path, name));
        ExpandKeys.Remove(Key(hive, path, name));
    }

    public void SetServiceStart(string name, int start)
    {
        Tick();
        Writes.Add("service " + name);
        Services[name] = start;
    }

    public bool SetFeature(string name, bool enabled)
    {
        Tick();
        Writes.Add("feature " + name);
        Features[name] = enabled ? FeatureState.Enabled : FeatureState.Disabled;
        return true;
    }

    public void CreatePowerScheme(string schemeGuid)
    {
        Tick();
        Writes.Add("create " + schemeGuid);
        Schemes.Add(schemeGuid);
    }

    public void ActivatePowerScheme(string schemeGuid)
    {
        Tick();
        if (!Schemes.Contains(schemeGuid))
        {
            throw new InvalidOperationException($"powercfg couldn't make {schemeGuid} active (exit code 1)."); // as powercfg does for a plan that isn't there
        }

        Writes.Add("activate " + schemeGuid);
        Active = schemeGuid;
    }

    public void DeletePowerScheme(string schemeGuid)
    {
        Tick();
        if (!Schemes.Contains(schemeGuid) || string.Equals(Active, schemeGuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"powercfg couldn't delete {schemeGuid} (exit code 1)."); // nor does it delete one that isn't there or is in use
        }

        Writes.Add("delete scheme " + schemeGuid);
        Schemes.Remove(schemeGuid);
    }

    /// <summary>Keys the fake knows exist without a value in them (e.g. a policy key created by a write).</summary>
    public HashSet<string> Keys { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> EnumerateSubKeys(string hive, string path)
    {
        var prefix = $@"{hive}\{path}\";
        return [.. Registry.Keys.Concat(Keys).Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(k => k[prefix.Length..].Split('\\')[0]).Where(n => n.Length > 0 && !Registry.ContainsKey(prefix + n)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Tool-backed settings by "kind:name"; one not listed can't be read.</summary>
    public Dictionary<string, string> System { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string? ReadSystemSetting(string kind, string name) => System.TryGetValue($"{kind}:{name}", out var v) ? v : null;

    public void SetSystemSetting(string kind, string name, string value)
    {
        Tick();
        if (!SystemSetting.IsAllowed(kind, name, value))
        {
            throw new ArgumentException($"not allowed: {kind}:{name}={value}");
        }

        Writes.Add($"system {kind}:{name}={value}");
        System[$"{kind}:{name}"] = value;
    }

    /// <summary>Installed packaged apps by full name; staged ones (still on the PC after a removal) by family.</summary>
    public HashSet<string> Apps { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> StagedFamilies { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string>? ReadAppxPackages(string name) =>
        [.. Apps.Where(a => a.StartsWith(name + "_", StringComparison.OrdinalIgnoreCase))];

    public void RemoveAppx(string packageFullName)
    {
        Tick();
        Writes.Add("remove " + packageFullName);
        Apps.Remove(packageFullName);
        StagedFamilies.Add(AppxSetting.FamilyOf(packageFullName)!);
    }

    public void RestoreAppx(string packageFamilyName)
    {
        Tick();
        Writes.Add("restore " + packageFamilyName);
        if (!StagedFamilies.Contains(packageFamilyName))
        {
            throw new InvalidOperationException("no staged copy");
        }

        Apps.Add($"{packageFamilyName.Split('_')[0]}_4.1.0.0_x64__{packageFamilyName.Split('_')[1]}");
    }

    public bool KeyExists(string hive, string path) =>
        Keys.Contains($@"{hive}\{path}") || Registry.Keys.Any(k => k.StartsWith($@"{hive}\{path}\", StringComparison.OrdinalIgnoreCase));

    public void DeleteRegistryKeyIfEmpty(string hive, string path)
    {
        Writes.Add($@"delete key {hive}\{path}");
        if (!Registry.Keys.Any(k => k.StartsWith($@"{hive}\{path}\", StringComparison.OrdinalIgnoreCase)))
        {
            Keys.Remove($@"{hive}\{path}");
        }
    }
}

public sealed class WindowsConfiguratorTests
{
    private const string Adv = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string Theme = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private static readonly WindowsCatalog Catalog = WindowsCatalog.Default;

    private static WindowsOperation Op(string id) => EngineFixtures.Op(id);

    [Fact]
    public void The_built_in_catalog_loads_and_every_preset_resolves_to_applicable_documented_operations()
    {
        Assert.NotEmpty(Catalog.Operations);
        foreach (var preset in Catalog.Presets)
        {
            var ops = Catalog.Resolve(preset);
            Assert.Equal(preset.OperationIds.Count, ops.Count);
            Assert.All(ops, o => Assert.True(o.Applicable && o.Risk != RiskClass.Undocumented));
        }

        // The security status entries (category "Security (information)") are only observed, with a link to Windows Security. The protections an owner chooses to switch off live in the separate, individually selected "Security" category (0.7.0, advanced, in no profile).
        Assert.All(Catalog.Operations.Where(o => o.Category.StartsWith("Security (", StringComparison.Ordinal)),
            o => Assert.Equal(RiskClass.Observe, o.Risk));
    }

    [Fact]
    public void Apply_changes_only_what_differs_and_records_the_exact_before_image()
    {
        var pc = new FakeWindows();
        pc.Registry[$@"{Theme}\AppsUseLightTheme"] = (RegistryKind.DWord, "0"); // already as wanted
        var op = Op("appearance.dark-mode");                                 // AppsUseLightTheme + SystemUsesLightTheme

        var outcome = new WindowsConfigurator(pc, pc).Apply([op], TestContext.Current.CancellationToken).Single();

        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        var change = Assert.Single(outcome.Changes);                          // only SystemUsesLightTheme was written
        Assert.EndsWith("SystemUsesLightTheme", change.Target, StringComparison.Ordinal);
        Assert.Null(change.Before);                                           // it didn't exist
        Assert.Equal("0", change.After);
        Assert.Single(pc.Writes);
    }

    [Fact]
    public void An_operation_already_in_place_reports_already_applied_and_writes_nothing()
    {
        var pc = new FakeWindows();
        pc.Registry[$@"{Adv}\ShowTaskViewButton"] = (RegistryKind.DWord, "0");

        var outcome = new WindowsConfigurator(pc, pc).Apply([Op("taskbar.hide-task-view")], TestContext.Current.CancellationToken).Single();

        Assert.Equal(WindowsOpStatus.AlreadyApplied, outcome.Status);
        Assert.Empty(pc.Writes);
    }

    [Fact]
    public void Absent_components_are_left_out_and_an_operation_with_none_present_is_not_applicable()
    {
        var pc = new FakeWindows();
        pc.Services["Spooler"] = 2; // Fax is absent, as on a trimmed image

        var print = new WindowsConfigurator(pc, pc).Apply([Op("services.print-off")], TestContext.Current.CancellationToken).Single();
        Assert.Equal(WindowsOpStatus.Applied, print.Status);
        Assert.Equal(4, pc.Services["Spooler"]);
        Assert.Contains("service Fax", print.Detail, StringComparison.Ordinal);

        var xbox = new WindowsConfigurator(pc, pc).Apply([Op("services.xbox-off")], TestContext.Current.CancellationToken).Single();
        Assert.Equal(WindowsOpStatus.Inapplicable, xbox.Status); // every Xbox service removed
    }

    [Fact]
    public void Machine_wide_operations_wait_for_elevation_and_builds_outside_the_range_are_not_applicable()
    {
        var pc = new FakeWindows { IsElevated = false, Build = 19045 };
        pc.Services["Spooler"] = 2;
        var outcomes = new WindowsConfigurator(pc, pc).Apply([Op("services.print-off"), Op("taskbar.align-left")], TestContext.Current.CancellationToken);

        Assert.Equal(WindowsOpStatus.NeedsElevation, outcomes[0].Status);
        Assert.Equal(WindowsOpStatus.Inapplicable, outcomes[1].Status); // a Windows 11 setting on Windows 10
        Assert.Empty(pc.Writes);
    }

    [Fact]
    public void A_value_Windows_refuses_fails_the_operation_and_puts_back_what_it_changed()
    {
        var pc = new FakeWindows();
        pc.Registry[$@"{Theme}\AppsUseLightTheme"] = (RegistryKind.DWord, "1");
        pc.Protected.Add($@"{Theme}\SystemUsesLightTheme");

        var outcome = new WindowsConfigurator(pc, pc).Apply([Op("appearance.dark-mode")], TestContext.Current.CancellationToken).Single();

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Equal("1", pc.Registry[$@"{Theme}\AppsUseLightTheme"].Value); // the first write was undone
        Assert.Contains("put back", outcome.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Revert_restores_before_images_deletes_values_that_were_absent_and_leaves_later_changes_alone()
    {
        var pc = new FakeWindows();
        pc.Registry[$@"{Theme}\AppsUseLightTheme"] = (RegistryKind.DWord, "1");
        var configurator = new WindowsConfigurator(pc, pc);
        var applied = configurator.Apply([Op("appearance.dark-mode"), Op("power.ultimate-performance")], TestContext.Current.CancellationToken);
        Assert.Equal("e9a42b02-d5df-448d-aa00-03f14749eb61", pc.Active);

        pc.Registry[$@"{Theme}\AppsUseLightTheme"] = (RegistryKind.DWord, "1"); // the user turned this back on since

        var reverted = configurator.Revert(applied);

        Assert.Equal("381b4222-f694-41f0-9685-ff5bb260df2e", pc.Active);           // previous plan back
        Assert.False(pc.Registry.ContainsKey($@"{Theme}\SystemUsesLightTheme"));           // didn't exist before: deleted
        Assert.Equal("1", pc.Registry[$@"{Theme}\AppsUseLightTheme"].Value);           // the user's later choice kept
        var dark = reverted.Single(r => r.OperationId == "appearance.dark-mode");
        Assert.Equal(WindowsOpStatus.Reverted, dark.Status);
        // Product quality, Phase 2: the setting the user put back by hand reads as before the run, and the undo says exactly that (not "changed since").
        var left = Assert.Single(dark.Left!);
        Assert.Equal(LeftReason.AlreadyBack, left.Why);
        Assert.Contains("AppsUseLightTheme", left.Target, StringComparison.Ordinal);
        Assert.Contains("already as before the run", dark.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_run_with_windows_steps_round_trips_and_an_older_record_without_them_still_reads()
    {
        var pc = new FakeWindows();
        var steps = new WindowsConfigurator(pc, pc).Apply([Op("taskbar.hide-task-view")], TestContext.Current.CancellationToken);
        var run = SetupRun.Create("20261019T000000Z-windows-apply", "windows-apply", null, "a", "b", [], [], steps);

        var back = SetupRun.FromJson(run.ToJson());
        Assert.Equal(steps.Single().Changes.Single(), back.WindowsSteps.Single().Changes.Single());

        var older = SetupRun.FromJson("""
            { "kind": "Mesura.SetupRun", "schemaVersion": 1, "id": "x", "operation": "apps-install", "startedUtc": "a",
              "finishedUtc": "b", "apps": [], "config": [] }
            """);
        Assert.Empty(older.WindowsSteps);
        Assert.True(older.Ok);
    }

    [Fact]
    public void Reverting_removes_a_key_the_run_created_and_a_power_scheme_it_installed()
    {
        var pc = new FakeWindows();
        var configurator = new WindowsConfigurator(pc, pc);
        var applied = configurator.Apply([Op("search.no-box-suggestions"), Op("power.ultimate-performance")], TestContext.Current.CancellationToken);
        Assert.True(pc.KeyExists("HKCU", @"Software\Policies\Microsoft\Windows\Explorer"));
        Assert.Contains("e9a42b02-d5df-448d-aa00-03f14749eb61", pc.Schemes);

        configurator.Revert(applied);

        Assert.False(pc.KeyExists("HKCU", @"Software\Policies\Microsoft\Windows\Explorer"));
        Assert.DoesNotContain("e9a42b02-d5df-448d-aa00-03f14749eb61", pc.Schemes);
        Assert.Equal("381b4222-f694-41f0-9685-ff5bb260df2e", pc.Active);
    }

    [Fact]
    public void Per_user_policy_values_need_elevation_and_revert_follows_the_same_rule()
    {
        var pc = new FakeWindows { IsElevated = false };
        var configurator = new WindowsConfigurator(pc, pc);

        Assert.Equal(WindowsOpStatus.NeedsElevation, configurator.Apply([Op("search.no-box-suggestions")], TestContext.Current.CancellationToken).Single().Status);

        var power = configurator.Apply([Op("power.high-performance")], TestContext.Current.CancellationToken); // allowed unelevated
        pc.Schemes.Add("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
        power = configurator.Apply([Op("power.high-performance")], TestContext.Current.CancellationToken);
        Assert.Equal(WindowsOpStatus.Applied, power.Single().Status);
        Assert.Equal(WindowsOpStatus.Reverted, configurator.Revert(power).Single().Status); // and revertible unelevated
    }

    [Fact]
    public void A_value_with_the_right_text_but_the_wrong_type_is_not_already_applied()
    {
        var pc = new FakeWindows();
        pc.Registry[$@"{Adv}\ShowTaskViewButton"] = (RegistryKind.String, "0");

        var outcome = new WindowsConfigurator(pc, pc).Apply([Op("taskbar.hide-task-view")], TestContext.Current.CancellationToken).Single();

        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        Assert.Equal(RegistryKind.DWord, pc.Registry[$@"{Adv}\ShowTaskViewButton"].Kind);
        Assert.Equal(RegistryKind.String, outcome.Changes.Single().RegistryKind); // before-image keeps the old type
    }

    [Fact]
    public void A_failure_that_cannot_be_undone_keeps_the_stuck_changes_in_the_record()
    {
        var pc = new ThrowingOnUndo();
        pc.Registry[$@"{Theme}\AppsUseLightTheme"] = (RegistryKind.DWord, "1");
        pc.Protected.Add($@"{Theme}\SystemUsesLightTheme");

        var outcome = new WindowsConfigurator(pc, pc).Apply([Op("appearance.dark-mode")], TestContext.Current.CancellationToken).Single();

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Contains(outcome.Changes, c => c.Target.EndsWith("AppsUseLightTheme", StringComparison.Ordinal));
    }

    [Fact]
    public void Reverting_a_revert_run_restores_the_original_change_including_a_value_that_was_absent()
    {
        var pc = new FakeWindows();
        var configurator = new WindowsConfigurator(pc, pc);
        var applied = configurator.Apply([Op("appearance.dark-mode")], TestContext.Current.CancellationToken);
        var reverted = configurator.Revert(applied);
        Assert.False(pc.Registry.ContainsKey($@"{Theme}\SystemUsesLightTheme"));

        var again = configurator.Revert(reverted).Single();

        Assert.Equal(WindowsOpStatus.Reverted, again.Status);
        Assert.Equal("0", pc.Registry[$@"{Theme}\SystemUsesLightTheme"].Value);
    }

    /// <summary>A fake whose writes fail once the first registry value has been written, so an undo can't run.</summary>
    private sealed class ThrowingOnUndo : ISystemReader, IWindowsWriter
    {
        private readonly FakeWindows _inner = new();
        private int _writes;

        public Dictionary<string, (RegistryKind Kind, string Value)> Registry => _inner.Registry;
        public HashSet<string> Protected => _inner.Protected;
        public int Build => _inner.Build;
        public bool IsElevated => true;
        public UserContext User => _inner.User;
        public bool? HasBattery => _inner.HasBattery;
        public bool? ModernStandby => _inner.ModernStandby;
        public bool? PolicyEdition => _inner.PolicyEdition;
        public RegistryReading ReadRegistry(string hive, string path, string name) => _inner.ReadRegistry(hive, path, name);
        public ServiceReading ReadService(string name) => _inner.ReadService(name);
        public FeatureState ReadFeature(string name) => _inner.ReadFeature(name);
        public FeatureState ReadTask(string path) => _inner.ReadTask(path);
        public void SetTaskEnabled(string path, bool enabled) => _inner.SetTaskEnabled(path, enabled);
        public void SetTcpGlobal(string name, string value) => _inner.SetTcpGlobal(name, value);
        public PowerReading ReadPower() => _inner.ReadPower();
        public uint? ReadPowerSetting(string scheme, string subgroup, string setting) => _inner.ReadPowerSetting(scheme, subgroup, setting);
        public void SetPowerSetting(string scheme, string subgroup, string setting, uint acValue) => _inner.SetPowerSetting(scheme, subgroup, setting, acValue);

        public void SetRegistry(string hive, string path, string name, RegistryKind kind, string value)
        {
            if (++_writes > 2)
            {
                throw new UnauthorizedAccessException("access denied");
            }

            _inner.SetRegistry(hive, path, name, kind, value);
        }

        public void DeleteRegistry(string hive, string path, string name) => throw new UnauthorizedAccessException("access denied");
        public void DeleteRegistryKeyIfEmpty(string hive, string path) => throw new UnauthorizedAccessException("access denied");
        public void SetServiceStart(string name, int start) => _inner.SetServiceStart(name, start);
        public bool SetFeature(string name, bool enabled) => _inner.SetFeature(name, enabled);
        public void CreatePowerScheme(string schemeGuid) => _inner.CreatePowerScheme(schemeGuid);
        public void ActivatePowerScheme(string schemeGuid) => _inner.ActivatePowerScheme(schemeGuid);
        public void DeletePowerScheme(string schemeGuid) => _inner.DeletePowerScheme(schemeGuid);
    }

    [Fact]
    public void Per_user_operations_are_blocked_when_the_signed_in_user_is_unknown_while_machine_ones_still_run()
    {
        // e.g. an elevated run where the session's user couldn't be established
        var pc = new FakeWindows { User = UserContext.Resolve("S-1-5-21-9-9-9-500", null, "", false) };
        pc.Services["Spooler"] = 2;

        var outcomes = new WindowsConfigurator(pc, pc).Apply([Op("taskbar.hide-task-view"), Op("services.print-off")], TestContext.Current.CancellationToken);

        Assert.Equal(WindowsOpStatus.Blocked, outcomes[0].Status);
        Assert.Equal(WindowsOpStatus.Applied, outcomes[1].Status);
        Assert.DoesNotContain(pc.Writes, w => w.StartsWith("HKCU", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("S-1", "S-1", false, true)]  // same account: target it
    [InlineData("S-500", "S-1", true, true)] // elevated as another admin, signed-in user's hive loaded: target the signed-in user
    [InlineData("S-500", "S-1", false, false)] // their hive not reachable: blocked
    [InlineData("S-500", null, false, false)]  // no signed-in user (service, remote shell): blocked
    public void The_per_user_target_is_always_the_signed_in_user_or_nobody(string process, string? session, bool hiveLoaded, bool resolved)
    {
        var context = UserContext.Resolve(process, session, "PC-owner", hiveLoaded);

        Assert.Equal(resolved, context.Resolved);
        Assert.Equal(resolved ? session : null, context.Sid); // never the process's own account when it differs
    }

    [Fact]
    public void A_per_user_change_recorded_for_one_user_is_not_reverted_into_another()
    {
        var pc = new FakeWindows();
        var applied = new WindowsConfigurator(pc, pc).Apply([Op("appearance.dark-mode")], TestContext.Current.CancellationToken);
        Assert.Equal("S-1-5-21-1-1-1-1001", applied.Single().Changes.First().UserSid);

        pc.User = new UserContext("S-1-5-21-1-1-1-1002", "PC-other", "");
        var reverted = new WindowsConfigurator(pc, pc).Revert(applied).Single();

        Assert.Equal(WindowsOpStatus.Blocked, reverted.Status);
        Assert.True(pc.Registry.ContainsKey($@"{Theme}\SystemUsesLightTheme")); // left as the run wrote it
    }

    [Fact]
    public void Power_settings_change_the_active_plan_on_AC_skip_absent_settings_and_revert_exactly()
    {
        const string balanced = "381b4222-f694-41f0-9685-ff5bb260df2e";
        var pc = new FakeWindows();
        pc.PowerSettings[$"{balanced}|48e6b7a6-50f5-4782-a5d4-53bb8f07e226"] = 1; // USB selective suspend on
        // USB 3 link power management isn't on this machine: it is left out, not forced.
        var op = Op("power.usb-keep-awake") with { PowerSettings = [.. Op("power.usb-keep-awake").PowerSettings, .. Op("power.usb3-link-power-off").PowerSettings] };
        var configurator = new WindowsConfigurator(pc, pc);

        var applied = configurator.Apply([op], TestContext.Current.CancellationToken).Single();

        Assert.Equal(WindowsOpStatus.Applied, applied.Status);
        Assert.Equal(0u, pc.PowerSettings[$"{balanced}|48e6b7a6-50f5-4782-a5d4-53bb8f07e226"]);
        var change = Assert.Single(applied.Changes);
        Assert.Equal(ChangeKind.PowerSetting, change.Kind);
        Assert.Equal(balanced, change.Scheme);
        Assert.Contains("not present", applied.Detail, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(WindowsOpStatus.Reverted, configurator.Revert([applied]).Single().Status);
        Assert.Equal(1u, pc.PowerSettings[$"{balanced}|48e6b7a6-50f5-4782-a5d4-53bb8f07e226"]);
    }

    [Fact]
    public void A_plan_switch_in_the_same_batch_runs_before_power_settings_so_they_land_in_the_new_plan()
    {
        const string high = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
        const string usb = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226";
        var pc = new FakeWindows();
        pc.Schemes.Add(high);
        pc.PowerSettings[$"{high}|{usb}"] = 1;

        // Settings first, plan second: the order a hand-written profile or a CLI --id list can give.
        var outcomes = new WindowsConfigurator(pc, pc).Apply([Op("power.usb-keep-awake"), Op("power.high-performance")], TestContext.Current.CancellationToken);

        Assert.Equal(["power.high-performance", "power.usb-keep-awake"], outcomes.Select(o => o.OperationId));
        Assert.Equal(high, pc.Active);
        Assert.Equal(0u, pc.PowerSettings[$"{high}|{usb}"]);
    }

    [Fact]
    public void The_sign_in_entry_targets_this_executable_corrects_a_moved_one_and_is_refused_without_a_user()
    {
        const string exe = @"C:\Tools\Mesura\Mesura.exe";
        var pc = new FakeWindows();
        var entry = new StartupEntry(pc, pc);
        Assert.False(entry.IsOn(exe));

        entry.Set(exe, on: true);
        Assert.True(entry.IsOn(exe));
        Assert.Equal("\"C:\\Tools\\Mesura\\Mesura.exe\" --tray", pc.Registry[$@"HKCU\{StartupEntry.RunKey}\{StartupEntry.ValueName}"].Value);
        Assert.False(entry.PointsElsewhere(exe));
        Assert.True(entry.PointsElsewhere(@"D:\Mesura\Mesura.exe")); // Mesura moved: the old entry is shown as such
        entry.Set(@"D:\Mesura\Mesura.exe", on: true);                  // and turning it on corrects it
        Assert.True(entry.IsOn(@"D:\Mesura\Mesura.exe"));

        entry.Set(@"D:\Mesura\Mesura.exe", on: false);
        Assert.False(pc.Registry.ContainsKey($@"HKCU\{StartupEntry.RunKey}\{StartupEntry.ValueName}"));

        pc.User = new UserContext(null, "", "no interactive session");
        Assert.Throws<InvalidOperationException>(() => entry.Set(exe, on: true));
    }

    [Fact]
    public void Telemetry_tasks_are_turned_off_where_present_left_out_where_removed_and_turned_back_on_by_revert()
    {
        const string consolidator = @"\Microsoft\Windows\Customer Experience Improvement Program\Consolidator";
        const string appraiser = @"\Microsoft\Windows\Customer Experience Improvement Program\UsbCeip"; // removed by the image
        var op = Op("tasks.telemetry-off");
        Assert.True(op.NeedsElevation);
        Assert.True(op.MachineWide);
        var pc = new FakeWindows();
        foreach (var task in op.Tasks.Where(t => t.Path != appraiser))
        {
            pc.Tasks[task.Path] = FeatureState.Enabled; // a trimmed image: one task is gone, the rest still run
        }

        const string dmClient = @"\Microsoft\Windows\Feedback\Siuf\DmClient";
        const string unrelated = @"\Microsoft\Windows\Defrag\ScheduledDefrag";
        pc.Tasks[dmClient] = FeatureState.Disabled;  // already off before Mesura: its state must be kept, not "restored" to on
        pc.Tasks[unrelated] = FeatureState.Enabled;  // a Windows task the operation doesn't list

        var configurator = new WindowsConfigurator(pc, pc);
        Assert.Equal(OperationState.Partial, WindowsEvaluator.Evaluate(op, pc).State);
        var applied = configurator.Apply([op], TestContext.Current.CancellationToken).Single();

        Assert.Equal(WindowsOpStatus.Applied, applied.Status);
        Assert.Equal(FeatureState.Disabled, pc.Tasks[consolidator]);
        Assert.False(pc.Tasks.ContainsKey(appraiser));                  // absent: left out, never created
        Assert.Contains("not present", applied.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(op.Tasks.Count - 2, applied.Changes.Count);         // not the absent one, not the one already off
        Assert.DoesNotContain(applied.Changes, c => c.Path == dmClient);
        Assert.All(applied.Changes, c => Assert.Equal((ChangeKind.Task, "Enabled", "Disabled"), (c.Kind, c.Before, c.After)));
        Assert.All(pc.Writes, w => Assert.Contains(op.Tasks, t => w == "task " + t.Path)); // only listed tasks are written
        Assert.Equal(FeatureState.Enabled, pc.Tasks[unrelated]);
        Assert.Equal(OperationState.Applied, WindowsEvaluator.Evaluate(op, pc).State);

        pc.Tasks[consolidator] = FeatureState.Enabled;                  // turned back on by hand since: left alone
        var reverted = configurator.Revert([applied]).Single();
        Assert.Equal(WindowsOpStatus.Reverted, reverted.Status);
        Assert.All(op.Tasks.Where(t => t.Path != appraiser && t.Path != dmClient), t => Assert.Equal(FeatureState.Enabled, pc.Tasks[t.Path]));
        Assert.Equal(FeatureState.Disabled, pc.Tasks[dmClient]);         // its earlier "off" survives the revert
        Assert.False(pc.Tasks.ContainsKey(appraiser));
        Assert.Contains("Consolidator", reverted.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_task_whose_state_cannot_be_read_stops_the_operation_before_anything_changes()
    {
        var op = Op("tasks.telemetry-off");
        var pc = new FakeWindows();
        foreach (var task in op.Tasks)
        {
            pc.Tasks[task.Path] = FeatureState.Enabled;
        }

        pc.Tasks[op.Tasks[3].Path] = FeatureState.Unknown;

        var outcome = new WindowsConfigurator(pc, pc).Apply([op], TestContext.Current.CancellationToken).Single();

        Assert.Equal(WindowsOpStatus.Unknown, outcome.Status);
        Assert.Empty(pc.Writes);
        Assert.Empty(outcome.Changes);
    }

    [Theory]
    [InlineData(@"\Vendor\Updater")]
    [InlineData(@"\Microsoft\Windows")]
    [InlineData(@"Microsoft\Windows\Defrag\ScheduledDefrag")]
    public void A_catalog_task_outside_Windows_own_tasks_is_refused(string path)
    {
        var json = System.IO.File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", "engine-fixtures.catalog.json"));
        var edited = json.Replace(@"\\Microsoft\\Windows\\Customer Experience Improvement Program\\Consolidator",
            path.Replace(@"\", @"\\", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.NotEqual(json, edited);
        var e = Assert.Throws<FormatException>(() => WindowsCatalog.Parse(edited));
        Assert.Contains("Windows' own tasks", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void No_preset_holds_two_operations_that_write_the_same_value_differently()
    {
        foreach (var preset in Catalog.Presets)
        {
            var writes = Catalog.Resolve(preset)
                .SelectMany(o => o.Registry.Select(r => (Key: $@"{r.Hive}\{r.Path}\{r.Name}".ToUpperInvariant(), r.Value, o.Id)))
                .GroupBy(w => w.Key)
                .Where(g => g.Select(w => w.Value).Distinct().Count() > 1)
                .Select(g => $"{preset.Id}: {string.Join(" vs ", g.Select(w => w.Id))}")
                .ToList();
            Assert.Empty(writes);
        }
    }

    [Fact]
    public void A_target_that_is_Windows_default_counts_a_missing_value_as_met_and_only_corrects_a_changed_one()
    {
        const string key = @"Software\Microsoft\GameBar";
        var op = WindowsCatalog.Parse("""
            { "kind": "Mesura.WindowsCatalog", "schemaVersion": 1, "operations": [
              { "id": "a", "name": "A", "description": "d", "risk": "userPreference",
                "registry": [ { "hive": "HKCU", "path": "Software\\Microsoft\\GameBar", "name": "AutoGameModeEnabled", "type": "dword", "value": "1", "absentMatches": true } ] } ] }
            """).Operations.Single();
        var pc = new FakeWindows();
        var configurator = new WindowsConfigurator(pc, pc);

        Assert.Equal(OperationState.Applied, WindowsEvaluator.Evaluate(op, pc).State); // a fresh install: nothing written yet
        Assert.Equal(WindowsOpStatus.AlreadyApplied, configurator.Apply([op], TestContext.Current.CancellationToken).Single().Status);
        Assert.Empty(pc.Writes);

        pc.Registry[$@"HKCU\{key}\AutoGameModeEnabled"] = (RegistryKind.DWord, "0"); // turned off by a tweak tool
        Assert.Equal(OperationState.NotApplied, WindowsEvaluator.Evaluate(op, pc).State);
        var applied = configurator.Apply([op], TestContext.Current.CancellationToken).Single();
        Assert.Equal(WindowsOpStatus.Applied, applied.Status);
        Assert.Equal("1", pc.Registry[$@"HKCU\{key}\AutoGameModeEnabled"].Value);

        Assert.Equal(WindowsOpStatus.Reverted, configurator.Revert([applied]).Single().Status);
        Assert.Equal("0", pc.Registry[$@"HKCU\{key}\AutoGameModeEnabled"].Value); // the exact earlier value comes back
    }

    [Fact]
    public void Power_settings_need_elevation_and_are_machine_wide()
    {
        var op = Op("power.usb-keep-awake");
        Assert.True(op.NeedsElevation);
        Assert.True(op.MachineWide);
        Assert.False(op.PerUser);
    }

    [Theory]
    [InlineData("""{ "id": "a", "name": "A", "description": "d", "risk": "userPreference" }""", "exactly one")]
    [InlineData("""{ "id": "a", "name": "A", "description": "d", "risk": "userPreference", "registry": [ { "hive": "HKCR", "path": "x", "name": "y", "type": "dword", "value": "1" } ] }""", "HKCU or HKLM")]
    [InlineData("""{ "id": "a", "name": "A", "description": "d", "risk": "userPreference", "registry": [ { "hive": "HKCU", "path": "x\\\\y", "name": "n", "type": "dword", "value": "1" } ] }""", "malformed")]
    [InlineData("""{ "id": "a", "name": "A", "description": "d", "risk": "userPreference", "registry": [ { "hive": "HKCU", "path": "x", "name": "n", "type": "dword", "value": "on" } ] }""", "not a number")]
    [InlineData("""{ "id": "a", "name": "A", "description": "d", "risk": "manual", "registry": [ { "hive": "HKCU", "path": "x", "name": "n", "type": "dword", "value": "1" } ] }""", "risk 'manual'")]
    public void Inconsistent_operations_are_rejected_with_a_pointed_message(string operation, string expected)
    {
        var json = "{ \"kind\": \"Mesura.WindowsCatalog\", \"schemaVersion\": 1, \"operations\": [ " + operation + " ] }";
        var e = Assert.Throws<FormatException>(() => WindowsCatalog.Parse(json));
        Assert.Contains(expected, e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "id": "a", "name": "A", "description": "d", "risk": "systemConfiguration", "powerPlan": { "scheme": "381b4222-f694-41f0-9685-ff5bb260df2e" }, "powerSettings": [ { "subgroup": "2a737441-1930-4402-8d77-b2bebba308a3", "setting": "48e6b7a6-50f5-4782-a5d4-53bb8f07e226", "ac": 0 } ] }""", "not both")]
    [InlineData("""{ "id": "a", "name": "A", "description": "d", "risk": "userPreference", "registry": [ { "hive": "HKCU", "path": "x", "name": "Flags", "type": "string", "value": "510", "clearBits": 4 } ] }""", "clears bits")]
    [InlineData("""{ "id": "a", "name": "A", "description": "d", "risk": "userPreference", "registry": [ { "hive": "HKCU", "path": "x", "name": "Flags", "type": "string", "value": "on", "clearBits": 4 } ] }""", "clears bits")]
    [InlineData("""{ "id": "a", "name": "A", "description": "d", "risk": "systemConfiguration", "requires": [ "laptop" ], "registry": [ { "hive": "HKLM", "path": "x", "name": "n", "type": "dword", "value": "1" } ] }""", "unknown requirement")]
    public void Catalog_extensions_are_validated_too(string operation, string expected) =>
        Inconsistent_operations_are_rejected_with_a_pointed_message(operation, expected);

    private const string Sticky = @"HKCU\Control Panel\Accessibility\StickyKeys";

    [Theory]
    [InlineData("510", "506")] // Windows' default: only the shortcut bit goes
    [InlineData("511", "507")] // Sticky Keys turned on by its user: stays on
    [InlineData(null, "506")]  // missing: the default minus the shortcut bit
    public void An_accessibility_shortcut_bit_is_cleared_and_every_other_bit_is_kept(string? before, string written)
    {
        var op = Op("input.accessibility-shortcuts-off");
        var pc = new FakeWindows { Effect = "enabled" }; // the session still has the shortcuts on
        if (before is not null)
        {
            pc.Registry[$@"{Sticky}\Flags"] = (RegistryKind.String, before);
        }

        var configurator = new WindowsConfigurator(pc, pc);
        var applied = configurator.Apply([op], TestContext.Current.CancellationToken).Single();

        Assert.Equal(WindowsOpStatus.Applied, applied.Status);
        Assert.Equal((RegistryKind.String, written), pc.Registry[$@"{Sticky}\Flags"]);
        Assert.Equal(OperationState.PendingRestart, WindowsEvaluator.Evaluate(op, pc).State); // stored, but the session isn't using it until the next sign-in
        pc.Effect = "disabled";
        Assert.Equal(OperationState.Applied, WindowsEvaluator.Evaluate(op, pc).State);

        configurator.Revert([applied]);
        Assert.Equal(before is null, !pc.Registry.ContainsKey($@"{Sticky}\Flags"));
        if (before is not null)
        {
            Assert.Equal(before, pc.Registry[$@"{Sticky}\Flags"].Value); // the exact earlier value
        }
    }

    [Fact]
    public void A_bit_field_with_the_shortcut_already_off_is_applied_and_one_that_is_not_a_number_is_left_alone()
    {
        var op = Op("input.accessibility-shortcuts-off");
        var pc = new FakeWindows { Effect = "disabled" };
        foreach (var setting in op.Registry)
        {
            pc.Registry[$@"{setting.Hive}\{setting.Path}\{setting.Name}"] = (RegistryKind.String, "26"); // PC-000's Sticky Keys value
        }

        Assert.Equal(OperationState.Applied, WindowsEvaluator.Evaluate(op, pc).State);

        pc.Registry[$@"{Sticky}\Flags"] = (RegistryKind.String, "fast");
        pc.Registry[@"HKCU\Control Panel\Accessibility\ToggleKeys\Flags"] = (RegistryKind.String, "62");
        var outcome = new WindowsConfigurator(pc, pc).Apply([op], TestContext.Current.CancellationToken).Single();

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Equal("fast", pc.Registry[$@"{Sticky}\Flags"].Value);
        Assert.Equal("62", pc.Registry[@"HKCU\Control Panel\Accessibility\ToggleKeys\Flags"].Value); // all or nothing
    }

    [Theory]
    [InlineData(true, false, OperationState.Inapplicable)]  // a laptop
    [InlineData(false, true, OperationState.Inapplicable)]  // a Modern Standby desktop: Windows offers only Balanced
    [InlineData(null, false, OperationState.Unknown)]       // can't tell: left alone
    [InlineData(false, false, OperationState.NotApplied)]   // a desktop
    public void Power_plans_apply_only_to_PCs_without_a_battery_or_Modern_Standby(bool? battery, bool? modernStandby, OperationState expected)
    {
        var pc = new FakeWindows { HasBattery = battery, ModernStandby = modernStandby };
        pc.Schemes.Add("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

        Assert.Equal(expected, WindowsEvaluator.Evaluate(Op("power.high-performance"), pc).State);
        var outcome = new WindowsConfigurator(pc, pc).Apply([Op("power.high-performance")], TestContext.Current.CancellationToken).Single();
        Assert.Equal(expected == OperationState.NotApplied ? WindowsOpStatus.Applied : expected == OperationState.Unknown ? WindowsOpStatus.Unknown : WindowsOpStatus.Inapplicable,
            outcome.Status);
    }

    [Fact]
    public void Operations_that_set_one_setting_two_ways_are_refused_together_and_the_rest_still_runs()
    {
        var pc = new FakeWindows();
        pc.Schemes.Add("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
        var ops = new[] { Op("taskbar.search-icon-only"), Op("taskbar.hide-task-view"), Op("taskbar.hide-search"), Op("power.balanced"), Op("power.high-performance") };

        var conflicts = WindowsConfigurator.Conflicts(ops);
        var outcomes = new WindowsConfigurator(pc, pc).Apply(ops, TestContext.Current.CancellationToken);

        Assert.Equal(2, conflicts.Count);
        Assert.Contains(conflicts, c => c.Contains("'taskbar.search-icon-only' and 'taskbar.hide-search'", StringComparison.Ordinal));
        Assert.All(outcomes.Where(o => o.OperationId != "taskbar.hide-task-view"), o => Assert.Equal(WindowsOpStatus.Failed, o.Status));
        Assert.Equal(WindowsOpStatus.Applied, outcomes.Single(o => o.OperationId == "taskbar.hide-task-view").Status);
        Assert.DoesNotContain(pc.Writes, w => w.Contains("SearchboxTaskbarMode", StringComparison.Ordinal) || w.StartsWith("activate", StringComparison.Ordinal));
        Assert.Empty(WindowsConfigurator.Conflicts([Op("taskbar.hide-search"), Op("taskbar.hide-task-view")]));
    }

    [Fact]
    public void A_write_that_takes_effect_and_then_fails_is_still_put_back()
    {
        var pc = new FakeWindows();
        pc.Registry[$@"{Theme}\AppsUseLightTheme"] = (RegistryKind.DWord, "1");
        pc.FailAfterWrite.Add($@"{Theme}\SystemUsesLightTheme");

        var outcome = new WindowsConfigurator(pc, pc).Apply([Op("appearance.dark-mode")], TestContext.Current.CancellationToken).Single();

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Equal("1", pc.Registry[$@"{Theme}\AppsUseLightTheme"].Value);
        Assert.False(pc.Registry.ContainsKey($@"{Theme}\SystemUsesLightTheme")); // written, then the failure: removed again
        Assert.Empty(outcome.Changes);
    }

    [Fact]
    public void Reverting_a_revert_installs_the_power_scheme_again_before_making_it_active()
    {
        const string ultimate = "e9a42b02-d5df-448d-aa00-03f14749eb61";
        var pc = new FakeWindows();
        var configurator = new WindowsConfigurator(pc, pc);
        var applied = configurator.Apply([Op("power.ultimate-performance")], TestContext.Current.CancellationToken);
        var reverted = configurator.Revert(applied);
        Assert.DoesNotContain(ultimate, pc.Schemes);

        var again = configurator.Revert(reverted).Single();

        Assert.Equal(WindowsOpStatus.Reverted, again.Status);
        Assert.Contains(ultimate, pc.Schemes);
        Assert.Equal(ultimate, pc.Active);
    }

    [Fact]
    public void The_recommended_preset_holds_only_confirmed_settings_with_no_service_task_feature_power_or_hardware_condition()
    {
        var preset = Catalog.PresetById("recommended-gaming")!;
        var ops = Catalog.Resolve(preset);

        Assert.Equal(preset.OperationIds.Count, ops.Count);
        Assert.Equal("recommended-gaming", Catalog.Presets[0].Id); // shown first
        Assert.All(ops, o =>
        {
            Assert.True(o.Risk is RiskClass.UserPreference or RiskClass.SystemConfiguration, o.Id);

            // The one power entry is the Balanced Mesura plan (the owner's decision, 2026-11): mains-only, battery side Balanced's.
            // 0.9 Phase 4 (D058): the CEIP and feedback-question tasks are Reference's only scheduled tasks; still no service and no feature.
            Assert.True(o.PowerSettings.Count == 0 && o.Services.Count == 0 && o.Features.Count == 0, o.Id);
            Assert.True(o.Tasks.Count == 0 || o.Id is "tasks.ceip-off" or "tasks.feedback-off", o.Id);
            Assert.True(o.PowerPlan is null || o.Id == "power.mesura-balanced-plan", o.Id);
            Assert.DoesNotContain(DeviceRequirement.NoBattery, o.Requirements);
            Assert.DoesNotContain(DeviceRequirement.NoModernStandby, o.Requirements);

            // A machine policy is there only where Windows honours it, so it is never written and ignored (Home).
            // (Edge and OneDrive read their own policy keys on every edition, so those need no Windows edition.)
            if (o.Registry.Any(r => r.Machine && r.Path.Contains("Policies", StringComparison.OrdinalIgnoreCase)
                    && !r.Path.Contains(@"Policies\Microsoft\Edge", StringComparison.OrdinalIgnoreCase) && !r.Path.Contains(@"Policies\Microsoft\OneDrive", StringComparison.OrdinalIgnoreCase)))
            {
                Assert.Contains(DeviceRequirement.ProEdition, o.Requirements);
            }
        });
        Assert.Empty(WindowsConfigurator.Conflicts(ops));
    }

    [Fact]
    public void Entries_known_only_from_the_community_are_in_no_profiles_automatic_selection()
    {
        // Documented, or verified read-only on a Windows build (docs/value-verification-2026-10.md). A community-only entry
        // stays selectable one by one and in the opt-in collections.
        foreach (var id in new[] { "recommended-gaming", "maximum-performance" })
        {
            // 2026-11-02: also a value Windows itself confirms in effect after it is written (an effect check), which is how Maximum performance holds hardware-accelerated
            // GPU scheduling and the pointer-precision switch by default.
            Assert.All(Catalog.Resolve(Catalog.PresetById(id)!), o =>
                Assert.True(o.Basis is ValueBasis.Documented or ValueBasis.Verified or ValueBasis.MakerDocumented || o.Effect is not null, $"{o.Id} in {id} is {o.Basis?.ToString() ?? "not assessed"}"));
        }

        Assert.DoesNotContain(Catalog.Presets.Where(p => p.Tier == PresetTier.Primary), p => p.OperationIds.Contains("gaming.background-recording-off"));
        Assert.All(Catalog.Operations.Where(o => o.Basis == ValueBasis.Verified), o =>
            Assert.Contains("docs/value-verification-2026-10.md", o.Source, StringComparison.Ordinal)); // every 'verified' says where the check is
    }

    [Fact]
    public void On_an_untouched_Windows_the_recommended_defaults_and_repairs_already_read_as_done()
    {
        var pc = new FakeWindows();
        pc.Registry[@"HKLM\SYSTEM\CurrentControlSet\Services\NlaSvc\Parameters\Internet\EnableActiveProbing"] = (RegistryKind.DWord, "1");

        foreach (var id in new[] { "gaming.background-recording-off", "gaming.game-mode-on", "repair.ncsi-active-probing", "repair.threaded-dpc" })
        {
            Assert.Equal(OperationState.Applied, WindowsEvaluator.Evaluate(Op(id), pc).State);
        }

        pc.Unreadable.Add(@"HKCU\Software\Microsoft\GameBar\AutoGameModeEnabled"); // access denied is not "missing"
        Assert.Equal(OperationState.Unknown, WindowsEvaluator.Evaluate(Op("gaming.game-mode-on"), pc).State);

        pc.Registry[@"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\kernel\ThreadDpcEnable"] = (RegistryKind.DWord, "0"); // tweak residue
        var repaired = new WindowsConfigurator(pc, pc).Apply([Op("repair.threaded-dpc")], TestContext.Current.CancellationToken).Single();
        Assert.Equal(WindowsOpStatus.Applied, repaired.Status);
        Assert.Equal("1", pc.Registry[@"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\kernel\ThreadDpcEnable"].Value);
    }

    [Fact]
    public void A_write_refused_before_it_took_effect_leaves_no_record_of_a_change()
    {
        var pc = new FakeWindows();
        pc.Registry[$@"{Theme}\AppsUseLightTheme"] = (RegistryKind.DWord, "1");
        pc.RefuseWrite.Add($@"{Theme}\AppsUseLightTheme");

        var outcome = new WindowsConfigurator(pc, pc).Apply([Op("appearance.dark-mode")], TestContext.Current.CancellationToken).Single();

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Empty(outcome.Changes);                                         // nothing changed, so nothing to revert later
        Assert.DoesNotContain("couldn't be put back", outcome.Detail, StringComparison.Ordinal);
        Assert.Equal("1", pc.Registry[$@"{Theme}\AppsUseLightTheme"].Value);
    }

    [Fact]
    public void An_operation_that_cant_act_on_this_PC_conflicts_with_nothing()
    {
        var laptop = new FakeWindows { HasBattery = true };
        laptop.Schemes.Add("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
        var ops = new[] { Op("power.high-performance"), Op("power.balanced") };

        Assert.Single(WindowsConfigurator.Conflicts(ops));                  // as a selection, anywhere
        Assert.Empty(WindowsConfigurator.Conflicts(ops, laptop));            // here High performance doesn't apply
        var outcomes = new WindowsConfigurator(laptop, laptop).Apply(ops, TestContext.Current.CancellationToken);
        Assert.Equal(WindowsOpStatus.Inapplicable, outcomes.Single(o => o.OperationId == "power.high-performance").Status);
        Assert.Equal(WindowsOpStatus.AlreadyApplied, outcomes.Single(o => o.OperationId == "power.balanced").Status);
    }
}
