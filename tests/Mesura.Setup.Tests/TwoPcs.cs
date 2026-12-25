using Mesura.Core.Apps;
using Mesura.Core.Setup;
using Mesura.Core.Windows;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Profiles;

namespace Mesura.Setup.Tests;

/// <summary>The process "died" at this app removal: nothing in the engine catches it.</summary>
internal sealed class DiedHere : Exception;

/// <summary>
/// A stand-in PC with packaged apps, a registry and its own history folder, for carrying a PC setup from one to another. The engine, the runner, the record and the file are the real ones; what a
/// test looks at in the end is <see cref="Apps"/> and <see cref="Values"/>, the state the PC is left in, not the plan.
/// </summary>
internal sealed class StandInPc : ISystemReader, IWindowsWriter
{
    private readonly HashSet<string> _staged = new(StringComparer.OrdinalIgnoreCase);

    public StandInPc(string folder, params string[] apps)
    {
        Store = new SetupStore(Path.Combine(folder, Guid.NewGuid().ToString("N")));
        Install(apps);
    }

    public SetupStore Store { get; }

    /// <summary>Installed packaged apps by package name.</summary>
    public HashSet<string> Apps { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, (RegistryKind Kind, string Value)> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the list of installed apps can be read at all.</summary>
    public bool AppsReadable { get; set; } = true;

    /// <summary>The app at whose removal the process dies, before Windows removed it.</summary>
    public string? DiesRemoving { get; set; }

    public int Build => 26100;

    public bool IsElevated => true;

    public UserContext User { get; set; } = new("S-1-5-21-1-1-1-1001", "PC-owner", "", ProcessIsUser: true);

    public bool? HasBattery => false;

    public bool? ModernStandby => false;

    public bool? PolicyEdition => true;

    public void Install(params string[] apps) => Apps.UnionWith(apps);

    private static string FullName(string app) => $"{app}_1.0.0.0_x64__8wekyb3d8bbwe";

    public IReadOnlyList<string>? ReadAppxPackages(string name) => !AppsReadable ? null : Apps.Contains(name) ? [FullName(name)] : [];

    public void RemoveAppx(string packageFullName)
    {
        var app = packageFullName.Split('_')[0];
        if (app.Equals(DiesRemoving, StringComparison.OrdinalIgnoreCase))
        {
            throw new DiedHere();
        }

        Apps.Remove(app);
        _staged.Add(app);
    }

    public void RestoreAppx(string packageFamilyName)
    {
        var app = packageFamilyName.Split('_')[0];
        if (!_staged.Contains(app))
        {
            throw new InvalidOperationException("no staged copy");
        }

        Apps.Add(app);
    }

    private static string Key(string hive, string path, string name) => $@"{hive}\{path}\{name}";

    public RegistryReading ReadRegistry(string hive, string path, string name) =>
        Values.TryGetValue(Key(hive, path, name), out var v) ? new RegistryReading(true, true, v.Kind, v.Value) : new RegistryReading(true, false, null, null);

    public void SetRegistry(string hive, string path, string name, RegistryKind kind, string value) => Values[Key(hive, path, name)] = (kind, value);

    public void DeleteRegistry(string hive, string path, string name) => Values.Remove(Key(hive, path, name));

    public void DeleteRegistryKeyIfEmpty(string hive, string path) { }

    /// <summary>Services by name with their start type (2 automatic, 4 disabled).</summary>
    public Dictionary<string, int> Services { get; } = new(StringComparer.OrdinalIgnoreCase);

    public ServiceReading ReadService(string name) => Services.TryGetValue(name, out var start) ? new ServiceReading(true, start) : ServiceReading.Absent;

    /// <summary>
    /// Gives the PC everything a level reads, as an untouched Windows has it: Windows' Balanced plan with its values, tasks and optional features that are on, services that start by themselves.
    /// Without it only the registry, the services a test names and the apps are there, and no level can be in place.
    /// </summary>
    public StandInPc WithWholeWindows()
    {
        const string Balanced = "381b4222-f694-41f0-9685-ff5bb260df2e";
        var operations = WindowsCatalog.Default.Operations;
        _active = Balanced;
        _schemes.Add(Balanced);
        foreach (var setting in operations.SelectMany(o => o.PowerSettings.Select(s => s.Setting).Concat(o.PowerPlan?.PlanValues.Select(v => v.Setting) ?? [])))
        {
            _power[(Balanced, setting, false)] = 7;
            _power[(Balanced, setting, true)] = 42;
        }

        foreach (var service in operations.SelectMany(o => o.Services))
        {
            Services.TryAdd(service.Name, 2);
        }

        foreach (var task in operations.SelectMany(o => o.Tasks))
        {
            _tasks[task.Path] = FeatureState.Enabled;
        }

        foreach (var feature in operations.SelectMany(o => o.Features))
        {
            _features[feature.Name] = FeatureState.Enabled;
        }

        _system["mmagent:memorycompression"] = "enabled";
        return this;
    }

    private readonly Dictionary<string, FeatureState> _tasks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FeatureState> _features = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _system = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _schemes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Scheme, string Setting, bool Battery), uint> _power = [];
    private string? _active;

    /// <summary>Everything on this PC but its apps, in words, to compare the state before and after.</summary>
    public string[] Settings() =>
    [
        .. Values.Select(v => $"{v.Key}={v.Value.Value}").Concat(Services.Select(s => $"service {s.Key}={s.Value}")).Concat(_tasks.Select(t => $"task {t.Key}={t.Value}"))
            .Concat(_features.Select(f => $"feature {f.Key}={f.Value}")).Concat(_system.Select(s => $"{s.Key}={s.Value}")).Concat(_schemes.Select(s => $"plan {s}"))
            .Concat(_power.Select(p => $"power {p.Key}={p.Value}")).Append($"active plan {_active}").Order(StringComparer.Ordinal),
    ];

    /// <summary>With <see cref="WithWholeWindows"/>: read, and there are none (a network preset has nothing to set).</summary>
    public IReadOnlyList<AdapterReading>? ReadAdapters() => _active is null ? null : [];

    public ulong? PhysicalMemoryBytes => 32UL << 30;

    public bool? HybridCpu => false;

    /// <summary>What Windows says of the settings it is asked about: on until a level turned them off.</summary>
    public string? Effect { get; set; } = "enabled";

    public string? ReadEffect(string kind) => Effect;

    public string? ReadSystemSetting(string kind, string name) => _system.GetValueOrDefault($"{kind}:{name}");

    public void SetSystemSetting(string kind, string name, string value) => _system[$"{kind}:{name}"] = value;

    public FeatureState ReadFeature(string name) => _features.GetValueOrDefault(name, FeatureState.Absent);

    public FeatureState ReadTask(string path) => _tasks.GetValueOrDefault(path, FeatureState.Absent);

    public PowerReading ReadPower() => new(_active, _schemes);

    public uint? ReadPowerSetting(string scheme, string subgroup, string setting) => _power.TryGetValue((scheme, setting, false), out var value) ? value : null;

    public uint? ReadPowerSettingDc(string scheme, string subgroup, string setting) => _power.TryGetValue((scheme, setting, true), out var value) ? value : null;

    public void SetTaskEnabled(string path, bool enabled) => _tasks[path] = enabled ? FeatureState.Enabled : FeatureState.Disabled;

    public void SetTcpGlobal(string name, string value) => throw new NotSupportedException();

    public void SetServiceStart(string name, int start) => Services[name] = start;

    /// <summary>Takes at once: no restart is waited for.</summary>
    public bool SetFeature(string name, bool enabled)
    {
        _features[name] = enabled ? FeatureState.Enabled : FeatureState.Disabled;
        return false;
    }

    public void CreatePowerScheme(string schemeGuid) => throw new NotSupportedException();

    public void DuplicatePowerScheme(string sourceGuid, string newGuid, string name, string description)
    {
        _schemes.Add(newGuid);
        foreach (var (key, value) in _power.Where(p => p.Key.Scheme.Equals(sourceGuid, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _power[key with { Scheme = newGuid }] = value;
        }
    }

    public void ActivatePowerScheme(string schemeGuid) => _active = schemeGuid;

    public void DeletePowerScheme(string schemeGuid)
    {
        _schemes.Remove(schemeGuid);
        foreach (var key in _power.Keys.Where(k => k.Scheme.Equals(schemeGuid, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _power.Remove(key);
        }
    }

    public void SetPowerSetting(string scheme, string subgroup, string setting, uint acValue) => _power[(scheme, setting, false)] = acValue;

    public void SetSchemeValue(string scheme, string subgroup, string setting, uint value, bool dc) => _power[(scheme, setting, dc)] = value;
}

/// <summary>winget with nothing of the catalog installed; it never installs anything.</summary>
internal sealed class NoWingetApps : IWingetRunner
{
    public bool IsAvailable() => true;

    public WingetRunResult List(AppPackage package) => new(true, WingetOutput.NoApplicationsFound);

    public WingetRunResult Install(AppPackage package, Action<string>? onOutput, CancellationToken cancellationToken) => throw new NotSupportedException();
}
