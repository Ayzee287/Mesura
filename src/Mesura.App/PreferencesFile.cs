using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mesura.Setup.Windows;

namespace Mesura.App;

/// <summary>What Mesura knows about its preferences file.</summary>
public enum PreferencesState
{
    /// <summary>Read whole, or there was none (a first start): preferences are saved as usual.</summary>
    Loaded,

    /// <summary>The file is there and can't be read now: another program holds it, or Windows refuses access. Nothing is written.</summary>
    Held,

    /// <summary>The file was read and isn't preferences, or some of its values make no sense. Nothing is written until the user has it repaired.</summary>
    Damaged,

    /// <summary>The file could be read again later and holds other values than this window works with. Nothing is written until Mesura is started again and uses them.</summary>
    Restart,
}

/// <summary>What the problem is with, as last looked at.</summary>
public enum PreferencesSubject
{
    /// <summary>The preferences file itself.</summary>
    File,

    /// <summary>The file is gone, and its last good copy is what can't be read.</summary>
    Copy,

    /// <summary>The file was read and is damaged; its copy is held by another program, so what it holds isn't known.</summary>
    HeldCopyOfDamaged,
}

/// <summary>
/// The one reader and saver of <see cref="AppSettings"/> (2026-12-25). Until then a file that couldn't be read gave the defaults, and the next save, which opening the window was enough for, wrote those
/// defaults over it. The rules now:
/// <list type="bullet">
/// <item>no file is a first start; a file that is there and can't be read never is;</item>
/// <item>while it can't be read nothing is written over it, whoever asks; <see cref="Repair"/>, which the user asks for, keeps the old file beside the new one first;</item>
/// <item>a save changes only what was changed here and leaves the rest of the file, a newer Mesura's properties included, as it is on the disk; it replaces the file whole or not at all;</item>
/// <item>after every good read or save a copy is kept (<c>app-settings.last-good.json</c>), so a damaged or held file doesn't cost the values; a copy that is needed and can't be read is treated
/// as the file is: never taken for missing, never written over unasked;</item>
/// <item>a value known from neither is the default and is listed in <see cref="Unknown"/>, never passed off as the user's;</item>
/// <item>what couldn't be read at the start and can be by now is for a new start (<see cref="PreferencesState.Restart"/>): neither a save nor a repair writes what is in use here over it.</item>
/// </list>
/// </summary>
public sealed class PreferencesFile
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private static readonly JsonNodeOptions AnyCase = new() { PropertyNameCaseInsensitive = true };

    private readonly SetupStore _store;
    private JsonObject _file = new(AnyCase);     // the last whole content read or written: the base of a save when the file is gone
    private JsonObject _baseline;                // the values as loaded or last saved: what differs from it was changed here
    private HashSet<string> _unknown = new(StringComparer.OrdinalIgnoreCase);
    private bool _onlyCopy;                      // the file was gone at the start, so it isn't expected back

    private PreferencesFile(SetupStore store)
    {
        _store = store;
        Values = new AppSettings();
        _baseline = ToJson(Values);
    }

    /// <summary>The preferences in use. While <see cref="State"/> isn't <see cref="PreferencesState.Loaded"/> a change to them lasts until Mesura closes.</summary>
    public AppSettings Values { get; private set; }

    public PreferencesState State { get; private set; }

    /// <summary>Why the file couldn't be read or saved, for the technical details and the log; <c>null</c> when there is nothing to say.</summary>
    public string? Problem { get; private set; }

    /// <summary>Whether the last save failed although the file itself is fine (no space, no access): what was changed isn't on the disk, and the file is as it was.</summary>
    public bool NotSaved { get; private set; }

    /// <summary>Whether the values in use come, at least partly, from the last good copy.</summary>
    public bool FromCopy { get; private set; }

    /// <summary>Whether the file was gone at the start and its copy gave the values back.</summary>
    public bool CameBack { get; private set; }

    /// <summary>What the last look found the problem with.</summary>
    public PreferencesSubject Subject { get; private set; }

    /// <summary>Whether the copy is needed and was held by another program when last looked at: it may hold what is <see cref="Unknown"/> here.</summary>
    public bool CopyHeld { get; private set; }

    /// <summary>In <see cref="PreferencesState.Restart"/>: whether that is because what couldn't be read is gone, not because it can be read again.</summary>
    public bool Gone { get; private set; }

    /// <summary>The preferences (property names) that couldn't be read anywhere, so they are at their defaults and not the user's.</summary>
    public IReadOnlyCollection<string> Unknown => _unknown;

    /// <summary>Whether the saved values of all of these are known.</summary>
    public bool Knows(params string[] names) => !names.Any(_unknown.Contains);

    /// <summary>Raised when the state or what is said about it changed.</summary>
    public event Action? Changed;

    // ---- reading ---------------------------------------------------------------------------------------------------------

    private enum Reading { Missing, Whole, Partly, Damaged, Held }

    /// <param name="Object">The file's properties without the bad values; <c>null</c> when it isn't an object of preferences at all.</param>
    private sealed record Content(Reading Reading, JsonObject? Object, AppSettings? Typed, IReadOnlyList<string> Bad, byte[]? Bytes, string? Problem);

    /// <summary>Reads the preferences at start. A file another program holds for a moment (a backup, an antivirus) is tried again for about a second.</summary>
    public static PreferencesFile Open(SetupStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        var preferences = new PreferencesFile(store);
        var file = Read(store.ReadAppSettings, attempts: 5);
        if (file.Reading == Reading.Whole)
        {
            preferences.Use(file.Typed!, file.Object!);
            preferences.KeepCopy();
            return preferences;
        }

        // The copy matters now, so it is waited for as the file is, and "it can't be read" is never taken for "there is none".
        var copy = Read(store.ReadAppSettingsCopy, attempts: 5);
        if (file.Reading == Reading.Missing && copy.Reading == Reading.Missing)
        {
            return preferences; // a first start
        }

        if (file.Reading == Reading.Missing && copy.Reading == Reading.Whole)
        {
            // Not a first start: there were preferences, and the file is gone. They come back with the next save, and the user is told (PreferencesNotice).
            preferences.Use(copy.Typed!, copy.Object!);
            (preferences.FromCopy, preferences.CameBack) = (true, true);
            preferences.Problem = "The preferences file is gone; its last good copy is used.";
            return preferences;
        }

        preferences._onlyCopy = file.Reading == Reading.Missing;
        preferences.About(file, copy);
        preferences.State = file.Reading == Reading.Held || preferences.CopyHeld ? PreferencesState.Held : PreferencesState.Damaged;
        preferences.Problem = string.Join(" ", new[] { file.Problem, copy.Problem }.Where(p => p is not null));
        preferences.FromCopy = file.Object is null && copy.Object is not null;
        var known = file.Object ?? copy.Object;
        if (known is null)
        {
            preferences._unknown.UnionWith(preferences._baseline.Select(p => p.Key).Where(n => n != nameof(AppSettings.EffectiveStartupMode)));
        }

        known ??= new JsonObject(AnyCase);
        foreach (var name in file.Object is null ? copy.Bad : file.Bad)
        {
            if (file.Object is not null && copy.Object is { } kept && kept.TryGetPropertyValue(name, out var value))
            {
                known[name] = value?.DeepClone();
                preferences.FromCopy = true;
            }
            else
            {
                preferences._unknown.Add(name);
            }
        }

        preferences.Use(Typed(known), known);
        return preferences;
    }

    private void Use(AppSettings values, JsonObject file)
    {
        Values = values;
        _file = file;
        _baseline = ToJson(values);
    }

    private static Content Read(Func<byte[]?> read, int attempts)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return read() is { } bytes ? Parse(bytes) : new Content(Reading.Missing, null, null, [], null, null);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt >= attempts)
                {
                    return new Content(Reading.Held, null, null, [], null, e.Message);
                }

                Thread.Sleep(200);
            }
        }
    }

    private static Content Parse(byte[] bytes)
    {
        Content Damaged(string why) => new(Reading.Damaged, null, null, [], bytes, why);
        var properties = new JsonObject(AnyCase);
        try
        {
            using var text = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: true);
            using var document = JsonDocument.Parse(text.ReadToEnd());
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return Damaged("It holds JSON, but not Mesura's preferences.");
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                properties[property.Name] = JsonNode.Parse(property.Value.GetRawText()); // the last one of a repeated name counts, as when it is read whole
            }
        }
        catch (Exception e) when (e is JsonException or DecoderFallbackException or InvalidOperationException or ArgumentException)
        {
            return Damaged(e.Message);
        }

        var bad = new List<string>();
        var why = new List<string>();
        foreach (var (name, value) in properties.ToList())
        {
            try
            {
                _ = new JsonObject { [name] = value?.DeepClone() }.Deserialize<AppSettings>(Options);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException)
            {
                bad.Add(name); // InvalidOperationException: text that spells half a character ("\ud83d")
                why.Add(e.Message);
                properties.Remove(name);
            }
        }

        return bad.Count == 0
            ? new Content(Reading.Whole, properties, Typed(properties), [], bytes, null)
            : new Content(Reading.Partly, properties, null, bad, bytes, string.Join(" ", why));
    }

    private static AppSettings Typed(JsonObject properties) => properties.Deserialize<AppSettings>(Options)!.WithDefaults();

    private static JsonObject ToJson(AppSettings values) => JsonSerializer.SerializeToNode(values, Options)!.AsObject();

    // ---- saving ----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Saves what was changed since the preferences were read. The file is read again first: one that can't be read, or that turned out to hold other values than this window works with, stays as it is.
    /// </summary>
    /// <returns>Why nothing was saved, or <c>null</c>.</returns>
    public string? Save()
    {
        if (State == PreferencesState.Restart)
        {
            return "The preferences file holds values this Mesura hasn't loaded; it has to be started again first.";
        }

        var now = ToJson(Values);
        var file = Read(_store.ReadAppSettings, attempts: 2);
        switch (file.Reading)
        {
            case Reading.Held:
                return Suspend(PreferencesState.Held, file.Problem);

            case not Reading.Whole when State != PreferencesState.Loaded:
                return LookAgain(file, Read(_store.ReadAppSettingsCopy, attempts: 2));

            case Reading.Partly or Reading.Damaged:
                return Suspend(PreferencesState.Damaged, file.Problem);

            case Reading.Whole when State != PreferencesState.Loaded:
                if (_unknown.Count > 0 || ToJson(file.Typed!).Any(p => !JsonNode.DeepEquals(p.Value, _baseline[p.Key])))
                {
                    return Suspend(PreferencesState.Restart, "The preferences file can be read again and holds other values than the ones in use.");
                }

                State = PreferencesState.Loaded;
                break;
        }

        var target = (file.Object ?? _file).DeepClone().AsObject();
        var changed = now.Where(p => file.Reading == Reading.Missing || !JsonNode.DeepEquals(p.Value, _baseline[p.Key])).ToList();
        foreach (var (name, value) in changed)
        {
            target[name] = value?.DeepClone();
        }

        return changed.Count == 0 ? Settled() : Write(target, now);
    }

    /// <summary>
    /// What is left to do when the file is still damaged, or is gone, after a start that couldn't read everything. Whatever can be read by now and isn't what this window works with goes first: a new
    /// start uses it, and until then nothing is written over it, not even by a repair.
    /// </summary>
    private string LookAgain(Content file, Content copy)
    {
        About(file, copy);
        if (Holds(file, differing: true) || Holds(copy, differing: false))
        {
            return Suspend(PreferencesState.Restart, "What couldn't be read of the preferences can be read again; a new start uses it.");
        }

        if (file.Reading == Reading.Missing && (!_onlyCopy || copy.Reading is Reading.Missing or Reading.Whole))
        {
            // What couldn't be read was taken away, by the user or by whatever held it. What is in use here isn't known to be what it held, so a new start decides.
            Gone = true;
            return Suspend(PreferencesState.Restart, "The preferences file that couldn't be read is gone.");
        }

        return copy.Reading == Reading.Held && _unknown.Count > 0
            ? Suspend(PreferencesState.Held, copy.Problem)
            : Suspend(PreferencesState.Damaged, file.Problem ?? copy.Problem);
    }

    /// <summary>Whether this file has a readable value for a preference that isn't known here or, when asked, a value that differs from the one that was read or last saved here.</summary>
    private bool Holds(Content content, bool differing)
    {
        if (content.Object is not { } there)
        {
            return false;
        }

        var values = ToJson(Typed(there));
        return _baseline.Any(p => p.Key != nameof(AppSettings.EffectiveStartupMode) && there.ContainsKey(p.Key)   // that one is worked out from two others, not saved
            && (_unknown.Contains(p.Key) || (differing && !JsonNode.DeepEquals(values[p.Key], p.Value))));
    }

    private void About(Content file, Content copy)
    {
        CopyHeld = copy.Reading == Reading.Held;
        Subject = file.Reading == Reading.Missing ? PreferencesSubject.Copy
            : CopyHeld && file.Reading != Reading.Held ? PreferencesSubject.HeldCopyOfDamaged
            : PreferencesSubject.File;
    }

    /// <summary>Tries again after a problem: the same as a save, so what was changed meanwhile is saved as soon as it can be.</summary>
    public string? TryAgain() => Save();

    /// <summary>
    /// What the user can ask for when the file is damaged: the file as it is goes beside the new one under a name of its own, is read back, and only then the values in use are written. When any of that
    /// fails the damaged file stays where it is, unchanged. What can be read by now and wasn't at the start is never replaced: that takes a new start, not a repair.
    /// </summary>
    /// <param name="keptAs">The full path of the old file's copy, or <c>null</c> when none was needed or made.</param>
    /// <returns>Why it wasn't repaired, or <c>null</c>.</returns>
    public string? Repair(out string? keptAs)
    {
        keptAs = null;
        var file = Read(_store.ReadAppSettings, attempts: 2);
        var copy = Read(_store.ReadAppSettingsCopy, attempts: 2);
        var copyUnread = copy.Reading is Reading.Partly or Reading.Damaged;
        if (State != PreferencesState.Damaged || !(file.Reading is Reading.Partly or Reading.Damaged || (_onlyCopy && file.Reading == Reading.Missing && copyUnread)))
        {
            return Save(); // it was mended, taken away or is held now: the ordinary rules
        }

        var why = LookAgain(file, copy);
        if (State != PreferencesState.Damaged)
        {
            return why;
        }

        try
        {
            // The copy is written anew too, so one that can't be read is kept as well: it may hold what the file lost.
            if (copy.Reading == Reading.Held)
            {
                return Fail($"The copy of the preferences can't be read now, so nothing was repaired: {copy.Problem}");
            }

            var moment = DateTimeOffset.UtcNow;
            var copyKept = copyUnread ? _store.KeepUnreadableAppSettingsCopy(copy.Bytes!, moment) : null;
            keptAs = file.Bytes is { } bytes ? _store.KeepUnreadableAppSettings(bytes, moment) : copyKept;
            if (!Same(Read(_store.ReadAppSettings, attempts: 1).Bytes, file.Bytes))
            {
                return Fail("The preferences file changed meanwhile, so it was left as it is.");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Fail($"The damaged file couldn't be kept, so it was left as it is: {e.Message}");
        }

        var now = ToJson(Values);
        var target = (file.Object ?? _file).DeepClone().AsObject();
        foreach (var (name, value) in now)
        {
            target[name] = value?.DeepClone();
        }

        return Write(target, now);
    }

    private static bool Same(byte[]? one, byte[]? other) => one is null ? other is null : other is not null && one.AsSpan().SequenceEqual(other);

    private string? Write(JsonObject target, JsonObject now)
    {
        try
        {
            _store.WriteAppSettings(target.ToJsonString(Options));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Fail(e.Message);
        }

        (_file, _baseline) = (target, now);
        KeepCopy();
        State = PreferencesState.Loaded;
        return Settled();
    }

    private string? Settled()
    {
        (NotSaved, Problem, FromCopy, CopyHeld, Gone, _onlyCopy) = (false, null, false, false, false, false);
        Subject = PreferencesSubject.File;
        _unknown = new(StringComparer.OrdinalIgnoreCase);
        Changed?.Invoke();
        return null;
    }

    private string Fail(string why)
    {
        (NotSaved, Problem) = (true, why);
        Changed?.Invoke();
        return why;
    }

    private string Suspend(PreferencesState state, string? why)
    {
        (State, Problem, NotSaved) = (state, why, false);
        Changed?.Invoke();
        return why ?? "The preferences file can't be read.";
    }

    /// <summary>Keeps the copy equal to what was just read or saved whole. Without it Mesura works as well, so a failure costs nothing now.</summary>
    private void KeepCopy()
    {
        try
        {
            var text = _file.ToJsonString(Options);
            if (_store.ReadAppSettingsCopy() is not { } kept || !kept.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(text)))
            {
                _store.WriteAppSettingsCopy(text);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            CopyProblem = e.Message;
        }
    }

    /// <summary>Why the last good copy couldn't be kept, for the log.</summary>
    public string? CopyProblem { get; private set; }
}
