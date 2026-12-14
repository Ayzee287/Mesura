using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Mesura.Platform.Windows.Gpu.Nvapi;

namespace Mesura.Platform.Tests.Gpu;

internal sealed record FakeNvDisplay(uint Id, uint Flags, uint VrrFlags, int VrrStatus = 0, string? Gdi = null);

internal sealed record FakeNvSetting(uint Value, int Location = 2, bool Predefined = false, int Type = 0);

/// <summary>1.0 F2 (F2-03): one existing driver profile of the fake (a game's): its name, its programs, the values it holds and NVIDIA's predefined values in it.</summary>
internal sealed class FakeNvProfile
{
    public required string Name { get; init; }

    public bool Predefined { get; init; } = true;

    public List<(string App, string? Friendly, bool Predefined)> Apps { get; } = [];

    /// <summary>The values saved in the profile (user values, or predefined ones written as such).</summary>
    public Dictionary<uint, FakeNvSetting> Settings { get; } = [];

    /// <summary>NVIDIA's predefined values in this profile: what a setting shows when the profile holds no user value (and what DeleteProfileSetting brings back).</summary>
    public Dictionary<uint, uint> PredefinedValues { get; } = [];
}

/// <summary>
/// A stand-in for <c>nvapi64.dll</c> that is real at the ABI level: <c>nvapi_QueryInterface</c> hands out native function pointers by NVIDIA's interface ids, and each function checks the structure
/// version it is given, as the real one does (a wrong version answers INCOMPATIBLE_STRUCT_VERSION). It records every interface id the code asked for, so a test can say that no setter or save function was
/// ever fetched, and counts sessions opened and closed. It proves the layout and the lifetime Mesura assumes against itself; it says nothing about NVIDIA's driver.
/// </summary>
internal static unsafe class FakeNvapi
{
    private static readonly object Gate = new();

    public static string[] GpuNames { get; set; } = ["NVIDIA GeForce RTX 3080"];

    public static List<FakeNvDisplay> Displays { get; } = [];

    public static Dictionary<uint, FakeNvSetting> BaseSettings { get; } = [];

    public static HashSet<uint> Missing { get; } = [];

    public static int InitializeStatus { get; set; }

    public static bool GlobalIsBase { get; set; } = true;

    public static HashSet<uint> Requested { get; } = [];

    public static int UnloadCalls { get; private set; }

    public static int SessionsOpened { get; private set; }

    public static int SessionsDestroyed { get; private set; }

    public static int CallsAfterUnload { get; private set; }

    public static bool Initialised { get; private set; }

    // ---- 1.0 P3: the DRS write functions, with a session that stages changes until SaveSettings, and failures to inject ----------------------------------------

    /// <summary>NVIDIA's predefined values in the Base Profile: what a setting shows when no user value is set (and what DeleteProfileSetting brings back).</summary>
    public static Dictionary<uint, uint> Predefined { get; } = [];

    /// <summary>Values the Base Profile shows from another profile (location 1, global) when it holds none of its own.</summary>
    public static Dictionary<uint, uint> Inherited { get; } = [];

    /// <summary>A status GetSetting answers for a setting instead of reading it.</summary>
    public static Dictionary<uint, int> ReadStatus { get; } = [];

    public static int SetStatus { get; set; }

    public static int DeleteStatus { get; set; }

    public static int SaveStatus { get; set; }

    /// <summary>With a failing <see cref="SaveStatus"/>: the save keeps the changes all the same (a non-atomic save, A4).</summary>
    public static bool SaveKeepsAnyway { get; set; }

    /// <summary>The driver takes SetSetting and SaveSettings and keeps the old value (the write is silently ignored).</summary>
    public static bool IgnoresWrites { get; set; }

    /// <summary>Every DRS write call, in order: <c>set 0x…=…</c>, <c>delete 0x…</c>, <c>save</c>.</summary>
    public static List<string> Writes { get; } = [];

    /// <summary>Called on each SetSetting before it takes effect (a test changes the driver between steps here).</summary>
    public static Action? OnSet { get; set; }

    private static Dictionary<uint, FakeNvSetting>? _staged;

    // ---- 1.0 F2 (F2-03): game profiles, found by program path, and the read functions that find them ----------------------------------------------------------

    private const nint FirstGameHandle = 0x4000;

    /// <summary>The game profiles by handle (from 0x4000); a session stages changes to them until SaveSettings, like the Base Profile.</summary>
    public static Dictionary<nint, FakeNvProfile> Profiles { get; } = [];

    /// <summary>A status FindApplicationByName answers instead of looking (an unknown "not found" code, U-N3).</summary>
    public static int? FindStatus { get; set; }

    /// <summary>FindApplicationByName answers OK with this handle (the Base or the global profile) instead of a game's.</summary>
    public static nint? FindAnswersHandle { get; set; }

    public static int ProfileInfoStatus { get; set; }

    private static Dictionary<nint, Dictionary<uint, FakeNvSetting>>? _stagedGames;

    public static nint AddProfile(FakeNvProfile profile)
    {
        var handle = FirstGameHandle + Profiles.Count;
        Profiles[handle] = profile;
        return handle;
    }

    private static Dictionary<uint, FakeNvSetting> GameSettings(nint profile) => _stagedGames?[profile] ?? Profiles[profile].Settings;

    public static void Reset()
    {
        GpuNames = ["NVIDIA GeForce RTX 3080"];
        Displays.Clear();
        Displays.Add(new FakeNvDisplay(0x80061088, Flags: (1u << 2) | (1u << 6), VrrFlags: 0, Gdi: @"\\.\DISPLAY1"));
        BaseSettings.Clear();
        Missing.Clear();
        Requested.Clear();
        InitializeStatus = 0;
        GlobalIsBase = true;
        UnloadCalls = SessionsOpened = SessionsDestroyed = CallsAfterUnload = 0;
        Initialised = false;
        Predefined.Clear();
        Inherited.Clear();
        ReadStatus.Clear();
        SetStatus = DeleteStatus = SaveStatus = 0;
        SaveKeepsAnyway = IgnoresWrites = false;
        Writes.Clear();
        OnSet = null;
        _staged = null;
        Profiles.Clear();
        FindStatus = null;
        FindAnswersHandle = null;
        ProfileInfoStatus = 0;
        _stagedGames = null;
    }

    public static NvapiEntryPoints EntryPoints() => new(&QueryInterface);

    private static void Use()
    {
        lock (Gate)
        {
            if (!Initialised)
            {
                CallsAfterUnload++;
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint QueryInterface(uint id)
    {
        lock (Gate)
        {
            Requested.Add(id);
            if (Missing.Contains(id))
            {
                return 0;
            }
        }

        return id switch
        {
            0x0150e828 => (nint)(delegate* unmanaged[Cdecl]<int>)&Initialize,
            0xd22bdd7e => (nint)(delegate* unmanaged[Cdecl]<int>)&Unload,
            0x2926aaad => (nint)(delegate* unmanaged[Cdecl]<uint*, byte*, int>)&DriverVersion,
            0xe5ac921f => (nint)(delegate* unmanaged[Cdecl]<nint*, uint*, int>)&EnumGpus,
            0xceee8e9f => (nint)(delegate* unmanaged[Cdecl]<nint, byte*, int>)&GpuName,
            0x0078dba2 => (nint)(delegate* unmanaged[Cdecl]<nint, byte*, uint*, uint, int>)&ConnectedIds,
            0xdf8fda57 => (nint)(delegate* unmanaged[Cdecl]<uint, byte*, int>)&VrrInfo,
            0xae457190 => (nint)(delegate* unmanaged[Cdecl]<byte*, uint*, int>)&DisplayIdByName,
            0x0694d52e => (nint)(delegate* unmanaged[Cdecl]<nint*, int>)&DrsCreate,
            0xdad9cff8 => (nint)(delegate* unmanaged[Cdecl]<nint, int>)&DrsDestroy,
            0x375dbd6b => (nint)(delegate* unmanaged[Cdecl]<nint, int>)&DrsLoad,
            0xda8466a0 => (nint)(delegate* unmanaged[Cdecl]<nint, nint*, int>)&DrsBase,
            0x617bff9f => (nint)(delegate* unmanaged[Cdecl]<nint, nint*, int>)&DrsGlobal,
            0x73bf8338 => (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, byte*, int>)&DrsGetSetting,
            0x577dd202 => (nint)(delegate* unmanaged[Cdecl]<nint, nint, byte*, int>)&DrsSetSetting,
            0xe4a26362 => (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, int>)&DrsDeleteProfileSetting,
            0xfcbc7e14 => (nint)(delegate* unmanaged[Cdecl]<nint, int>)&DrsSave,
            0xeee566b2 => (nint)(delegate* unmanaged[Cdecl]<nint, char*, nint*, byte*, int>)&DrsFindApplicationByName,
            0x7e4a9a0b => (nint)(delegate* unmanaged[Cdecl]<nint, char*, nint*, int>)&DrsFindProfileByName,
            0x61cd6fd6 => (nint)(delegate* unmanaged[Cdecl]<nint, nint, byte*, int>)&DrsGetProfileInfo,
            0x7fa2173a => (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, uint*, byte*, int>)&DrsEnumApplications,
            _ => 0, // an id the fake does not know: any setter, save or restore function lands here and is recorded in Requested
        };
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Initialize()
    {
        if (InitializeStatus == 0)
        {
            Initialised = true;
        }

        return InitializeStatus;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Unload()
    {
        UnloadCalls++;
        Initialised = false;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int DriverVersion(uint* version, byte* branch)
    {
        Use();
        *version = 61088;
        var text = "r610_85"u8;
        for (var i = 0; i < text.Length; i++)
        {
            branch[i] = text[i];
        }

        branch[text.Length] = 0;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int EnumGpus(nint* handles, uint* count)
    {
        Use();
        for (var i = 0; i < GpuNames.Length; i++)
        {
            handles[i] = i + 1;
        }

        *count = (uint)GpuNames.Length;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int GpuName(nint handle, byte* text)
    {
        Use();
        var bytes = System.Text.Encoding.ASCII.GetBytes(GpuNames[(int)handle - 1] + "\0");
        for (var i = 0; i < bytes.Length; i++)
        {
            text[i] = bytes[i];
        }

        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int ConnectedIds(nint gpu, byte* ids, uint* count, uint flags)
    {
        Use();
        if (ids == null)
        {
            *count = (uint)Displays.Count;
            return 0;
        }

        for (var i = 0; i < Displays.Count; i++)
        {
            var element = ids + (i * 16);
            if (*(uint*)element != 0x00030010)
            {
                return NvapiStatus.IncompatibleStructVersion; // the real driver refuses a wrong version
            }

            *(uint*)(element + 8) = Displays[i].Id;
            *(uint*)(element + 12) = Displays[i].Flags;
        }

        *count = (uint)Displays.Count;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int VrrInfo(uint displayId, byte* info)
    {
        Use();
        if (*(uint*)info != 0x00010018)
        {
            return NvapiStatus.IncompatibleStructVersion;
        }

        var display = Displays.First(d => d.Id == displayId);
        if (display.VrrStatus != 0)
        {
            return display.VrrStatus;
        }

        *(uint*)(info + 4) = display.VrrFlags;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int DisplayIdByName(byte* name, uint* id)
    {
        Use();
        var text = Marshal.PtrToStringAnsi((nint)name);
        var found = Displays.FirstOrDefault(d => d.Gdi == text);
        if (found is null)
        {
            return -6;
        }

        *id = found.Id;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int DrsCreate(nint* session)
    {
        Use();
        SessionsOpened++;
        *session = 0x1000;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int DrsDestroy(nint session)
    {
        SessionsDestroyed++;
        _staged = null;   // what the session did not save is gone
        _stagedGames = null;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int DrsLoad(nint session)
    {
        _staged = new Dictionary<uint, FakeNvSetting>(BaseSettings);   // a session works on its own copy until it saves
        _stagedGames = Profiles.ToDictionary(p => p.Key, p => new Dictionary<uint, FakeNvSetting>(p.Value.Settings));
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int DrsSetSetting(nint session, nint profile, byte* setting)
    {
        Use();
        if (*(uint*)setting != 0x00013020)
        {
            return NvapiStatus.IncompatibleStructVersion;
        }

        var id = *(uint*)(setting + 4100);
        var value = *(uint*)(setting + 8220);
        Writes.Add(Profiles.TryGetValue(profile, out var named) ? $"set 0x{id:X8}={value} @{named.Name}" : $"set 0x{id:X8}={value}");
        OnSet?.Invoke();
        if (*(int*)(setting + 4104) != 0)
        {
            return -168; // DATATYPE_MISMATCH
        }

        if (SetStatus != 0)
        {
            return SetStatus;
        }

        if (Profiles.ContainsKey(profile) && _stagedGames is not null)
        {
            if (!IgnoresWrites)
            {
                _stagedGames[profile][id] = new FakeNvSetting(value, Location: 0);
            }

            return 0;
        }

        if (profile != 0x2000 || _staged is null)
        {
            return -163; // PROFILE_NOT_FOUND
        }

        if (!IgnoresWrites)
        {
            _staged[id] = new FakeNvSetting(value);
        }

        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int DrsDeleteProfileSetting(nint session, nint profile, uint id)
    {
        Use();
        Writes.Add(Profiles.TryGetValue(profile, out var named) ? $"delete 0x{id:X8} @{named.Name}" : $"delete 0x{id:X8}");
        if (DeleteStatus != 0)
        {
            return DeleteStatus;
        }

        if (named is not null)
        {
            _stagedGames?[profile].Remove(id);
            return 0;
        }

        _staged?.Remove(id);
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int DrsSave(nint session)
    {
        Use();
        Writes.Add("save");
        if (SaveStatus != 0 && !SaveKeepsAnyway)
        {
            return SaveStatus;
        }

        if (_staged is not null)
        {
            BaseSettings.Clear();
            foreach (var (k, v) in _staged)
            {
                BaseSettings[k] = v;
            }
        }

        if (_stagedGames is not null)
        {
            foreach (var (handle, settings) in _stagedGames)
            {
                Profiles[handle].Settings.Clear();
                foreach (var (k, v) in settings)
                {
                    Profiles[handle].Settings[k] = v;
                }
            }
        }

        return SaveStatus;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int DrsFindApplicationByName(nint session, char* name, nint* profile, byte* application)
    {
        Use();
        if (*(uint*)application != 0x0004500C)
        {
            return NvapiStatus.IncompatibleStructVersion;
        }

        if (FindStatus is { } forced)
        {
            return forced;
        }

        if (FindAnswersHandle is { } global)
        {
            *profile = global;
            return 0;
        }

        var path = new string(name);
        foreach (var (handle, game) in Profiles)
        {
            var app = game.Apps.FirstOrDefault(a => a.App.Equals(path, StringComparison.OrdinalIgnoreCase) || a.App.Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase));
            if (app.App is not null)
            {
                *profile = handle;
                Write(application + 8, app.App);
                return 0;
            }
        }

        return -166; // EXECUTABLE_NOT_FOUND
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int DrsFindProfileByName(nint session, char* name, nint* profile)
    {
        Use();
        var wanted = new string(name);
        foreach (var (handle, game) in Profiles.Where(p => p.Value.Name == wanted))
        {
            *profile = handle;
            return 0;
        }

        return -163; // PROFILE_NOT_FOUND
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int DrsGetProfileInfo(nint session, nint profile, byte* info)
    {
        Use();
        if (*(uint*)info != 0x00011014)
        {
            return NvapiStatus.IncompatibleStructVersion;
        }

        if (ProfileInfoStatus != 0)
        {
            return ProfileInfoStatus;
        }

        if (!Profiles.TryGetValue(profile, out var game))
        {
            return -163;
        }

        Write(info + 4, game.Name);
        *(uint*)(info + 4104) = game.Predefined ? 1u : 0u;
        *(uint*)(info + 4108) = (uint)game.Apps.Count;
        *(uint*)(info + 4112) = (uint)GameSettings(profile).Count;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int DrsEnumApplications(nint session, nint profile, uint start, uint* count, byte* application)
    {
        Use();
        if (*(uint*)application != 0x0004500C || *count < 1)
        {
            return NvapiStatus.IncompatibleStructVersion;
        }

        if (!Profiles.TryGetValue(profile, out var game))
        {
            return -163;
        }

        if (start >= game.Apps.Count)
        {
            return -7; // END_ENUMERATION
        }

        var app = game.Apps[(int)start];
        *(uint*)(application + 4) = app.Predefined ? 1u : 0u;
        Write(application + 8, app.App);
        Write(application + 4104, app.Friendly ?? string.Empty);
        *count = 1;
        return 0;
    }

    private static void Write(byte* target, string text)
    {
        var chars = (char*)target;
        for (var i = 0; i < text.Length; i++)
        {
            chars[i] = text[i];
        }

        chars[text.Length] = ' ';
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int DrsBase(nint session, nint* profile)
    {
        *profile = 0x2000;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int DrsGlobal(nint session, nint* profile)
    {
        *profile = GlobalIsBase ? 0x2000 : 0x3000;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int DrsGetSetting(nint session, nint profile, uint id, byte* setting)
    {
        Use();
        if (*(uint*)setting != 0x00013020)
        {
            return NvapiStatus.IncompatibleStructVersion;
        }

        if (ReadStatus.TryGetValue(id, out var forced))
        {
            return forced;
        }

        var source = _staged ?? BaseSettings;
        if (Profiles.TryGetValue(profile, out var game))
        {
            // A game's profile: its own value (location 0), NVIDIA's predefined value in it, else what the Base Profile gives (location 2) or another profile (1), else not found.
            FakeNvSetting? seen = GameSettings(profile).TryGetValue(id, out var own) ? own with { Location = 0 }
                : game.PredefinedValues.TryGetValue(id, out var predefinedHere) ? new FakeNvSetting(predefinedHere, Location: 0, Predefined: true)
                : source.TryGetValue(id, out var fromBase) ? fromBase with { Location = 2 }
                : Predefined.TryGetValue(id, out var basePredefined) ? new FakeNvSetting(basePredefined, Location: 2, Predefined: true)
                : Inherited.TryGetValue(id, out var global) ? new FakeNvSetting(global, Location: 1)
                : null;
            if (seen is null)
            {
                return NvapiStatus.SettingNotFound;
            }

            *(int*)(setting + 4104) = seen.Type;
            *(int*)(setting + 4108) = seen.Location;
            *(uint*)(setting + 4112) = seen.Predefined ? 1u : 0u;
            *(uint*)(setting + 8220) = seen.Value;
            return 0;
        }

        if (profile != 0x2000)
        {
            return NvapiStatus.SettingNotFound;
        }

        if (!source.TryGetValue(id, out var found))
        {
            if (Predefined.TryGetValue(id, out var predefined))
            {
                found = new FakeNvSetting(predefined, Location: 2, Predefined: true);
            }
            else if (Inherited.TryGetValue(id, out var inherited))
            {
                found = new FakeNvSetting(inherited, Location: 1);
            }
            else
            {
                return NvapiStatus.SettingNotFound;
            }
        }

        *(int*)(setting + 4104) = found.Type;               // 0 = a DWORD setting
        *(int*)(setting + 4108) = found.Location;
        *(uint*)(setting + 4112) = found.Predefined ? 1u : 0u;
        *(uint*)(setting + 8220) = found.Value;
        return 0;
    }
}
