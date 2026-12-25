using Mesura.Core.Windows;

namespace Mesura.Setup.Tests;

/// <summary>
/// An in-memory registry for tests of whole runs: it can stop at an exact write (before or after it is made), as a crash or a click does, refuse a write, and say what Windows still uses for a setting that is
/// stored and waits for a restart or a sign-out. Nothing here reads or writes the real registry.
/// </summary>
internal sealed class MemoryRegistry : ISystemReader, IWindowsWriter
{
    public Dictionary<string, (RegistryKind Kind, string Value)> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What Windows uses now, by effect kind; a kind that isn't here can't be read.</summary>
    public Dictionary<string, string> Effects { get; } = new(StringComparer.OrdinalIgnoreCase);

    public int Writes { get; private set; }

    /// <summary>Called with the number of the write, before it is made; an exception from here is a crash before the write.</summary>
    public Action<int>? Before { get; set; }

    /// <summary>The same after it is made: an exception from here is a crash after the write.</summary>
    public Action<int>? After { get; set; }

    /// <summary>Names of values that can't be written now.</summary>
    public HashSet<string> Refused { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Names of values that are written without an error and don't change.</summary>
    public HashSet<string> Ignored { get; } = new(StringComparer.OrdinalIgnoreCase);

    public int Build => 26200;

    public bool IsElevated => true;

    public UserContext User => new("S-1-5-21-1-1-1-1001", "PC-owner", "");

    public bool? HasBattery => false;

    public bool? ModernStandby => false;

    public bool? PolicyEdition => true;

    public static string Key(string hive, string path, string name) => $@"{hive}\{path}\{name}";

    public static string Key(RegistrySetting change) => Key(change.Hive, change.Path, change.Name);

    public Dictionary<string, (RegistryKind, string)> Copy() => new(Values, StringComparer.OrdinalIgnoreCase);

    /// <summary>The settings that don't hold what they held in <paramref name="original"/>.</summary>
    public IReadOnlyList<string> NotAsIn(Dictionary<string, (RegistryKind, string)> original) =>
        [.. Values.Keys.Union(original.Keys).Where(k => !(Values.TryGetValue(k, out var now) && original.TryGetValue(k, out var was) && now == was)).Order(StringComparer.Ordinal)];

    public string? ReadEffect(string kind) => Effects.GetValueOrDefault(kind);

    public RegistryReading ReadRegistry(string hive, string path, string name) =>
        Values.TryGetValue(Key(hive, path, name), out var v) ? new RegistryReading(true, true, v.Kind, v.Value) : new RegistryReading(true, false, null, null);

    public void SetRegistry(string hive, string path, string name, RegistryKind kind, string value) => Write(name, () => Values[Key(hive, path, name)] = (kind, value));

    public void DeleteRegistry(string hive, string path, string name) => Write(name, () => Values.Remove(Key(hive, path, name)));

    public void DeleteRegistryKeyIfEmpty(string hive, string path) { }

    private void Write(string name, Action make)
    {
        var number = ++Writes;
        Before?.Invoke(number);
        if (Refused.Contains(name))
        {
            throw new UnauthorizedAccessException("Access is denied.");
        }

        if (!Ignored.Contains(name))
        {
            make();
        }

        After?.Invoke(number);
    }

    public ServiceReading ReadService(string name) => ServiceReading.Absent;

    public FeatureState ReadFeature(string name) => FeatureState.Absent;

    public FeatureState ReadTask(string path) => FeatureState.Absent;

    public PowerReading ReadPower() => new(null, new HashSet<string>());

    public uint? ReadPowerSetting(string scheme, string subgroup, string setting) => null;

    public void SetTaskEnabled(string path, bool enabled) => throw new NotSupportedException();

    public void SetTcpGlobal(string name, string value) => throw new NotSupportedException();

    public void SetServiceStart(string name, int start) => throw new NotSupportedException();

    public bool SetFeature(string name, bool enabled) => throw new NotSupportedException();

    public void CreatePowerScheme(string schemeGuid) => throw new NotSupportedException();

    public void ActivatePowerScheme(string schemeGuid) => throw new NotSupportedException();

    public void DeletePowerScheme(string schemeGuid) => throw new NotSupportedException();

    public void SetPowerSetting(string scheme, string subgroup, string setting, uint acValue) => throw new NotSupportedException();
}
