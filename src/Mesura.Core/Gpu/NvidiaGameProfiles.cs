namespace Mesura.Core.GpuControl;

/// <summary>What the driver answered when asked which profile it applies to one program (1.0 F2, F2-03).</summary>
public enum NvidiaGameProfileKind
{
    /// <summary>The driver applies an existing profile of its own (NVIDIA's predefined, or one the user or another tool made) to the program: per-game settings may go there.</summary>
    Found,

    /// <summary>The driver has no profile for the program (<c>NVAPI_EXECUTABLE_NOT_FOUND</c>). Per-game is unavailable; Mesura never creates one (OD-2 = C).</summary>
    NoProfile,

    /// <summary>The path matched more than one program (<c>NVAPI_EXECUTABLE_PATH_IS_AMBIGUOUS</c>). Unavailable.</summary>
    Ambiguous,

    /// <summary>
    /// The driver answered something that doesn't say whether a profile exists (any other status: research U-N3, the documented <c>NVAPI_APPLICATION_NOT_FOUND</c> has no value in the header), or
    /// the profile it named could not be read. Unavailable, and not the same as "no profile": nothing is concluded, and nothing is created.
    /// </summary>
    Unreadable,

    /// <summary>
    /// The driver answered with its Base Profile or its current global profile instead of a profile of the program's own. A write there would change every program, so it is not a per-game
    /// profile: unavailable, never a silent fall-back to the global settings.
    /// </summary>
    NotPerGame,
}

/// <summary>One program of a driver profile, as <c>NvAPI_DRS_EnumApplications</c> gives it.</summary>
public sealed record NvidiaProfileApplication(string Name, string? FriendlyName, bool Predefined);

/// <summary>
/// The driver profile NVIDIA applies to one program (1.0 F2, F2-03), read with <c>NvAPI_DRS_FindApplicationByName</c> on the full path ("If a fully qualified path is provided, this function will always
/// return the profile the driver will apply"), and the profile's programs: a change there acts on all of them. Only <see cref="NvidiaGameProfileKind.Found"/> allows a write.
/// </summary>
/// <param name="Status">NVAPI's answer, by name, for the record.</param>
/// <param name="Applications">The profile's programs, as far as they could be read (<see cref="ApplicationCount"/> is what the profile says it has).</param>
public sealed record NvidiaGameProfile(NvidiaGameProfileKind Kind, string Path, string? ProfileName, bool? Predefined, int? ApplicationCount, IReadOnlyList<NvidiaProfileApplication> Applications, string Status)
{
    public bool Usable => Kind == NvidiaGameProfileKind.Found && ProfileName is { Length: > 0 };

    /// <summary>Why per-game is not available for the program, in English, for the command line and logs; <c>null</c> when it is.</summary>
    public string? Unavailable => Kind switch
    {
        NvidiaGameProfileKind.Found when Usable => null,
        NvidiaGameProfileKind.NoProfile => "NVIDIA's driver has no profile for this program. Mesura does not create driver profiles or add programs to them, so only the settings for the whole graphics card are available.",
        NvidiaGameProfileKind.Ambiguous => "The path matches more than one program in NVIDIA's driver profiles, so the profile the driver applies can't be singled out. Nothing is changed.",
        NvidiaGameProfileKind.NotPerGame => "NVIDIA's driver answered with its global settings, not a profile of this program's own; a change there would act on every program, so per-game is not available. Nothing is changed.",
        _ => $"NVIDIA's driver didn't say which profile it applies to this program ({Status}); that is not the same as having none. Nothing is concluded and nothing is changed.",
    };
}

/// <summary>The pure rules of per-game NVIDIA (1.0 F2, F2-03, OD-2 = C).</summary>
public static class NvidiaGameProfiles
{
    /// <summary>The longest profile or program name NVAPI holds (<c>NvAPI_UnicodeString</c>, 2048 UTF-16 units with the terminator).</summary>
    public const int MaxName = 2047;

    public const int StatusExecutableNotFound = -166;
    public const int StatusPathAmbiguous = -182;

    /// <summary>
    /// Whether a path is the full path of a program, as <c>FindApplicationByName</c> needs to answer with "the profile the driver will apply": rooted with a drive or share, ending in <c>.exe</c>,
    /// without wildcards or control characters, and short enough for NVAPI. The file itself is not opened: the path is only handed to the driver.
    /// </summary>
    public static bool IsFullExePath(string? path) =>
        path is { Length: > 4 and <= MaxName }
        && System.IO.Path.IsPathFullyQualified(path)
        && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
        && path.IndexOfAny(['*', '?', '"', '<', '>', '|']) < 0
        && !path.Any(char.IsControl);

    /// <summary>What a status of <c>FindApplicationByName</c> means. Only OK can lead to a write; every unknown code is <see cref="NvidiaGameProfileKind.Unreadable"/>, never "create".</summary>
    public static NvidiaGameProfileKind KindOf(int findStatus) => findStatus switch
    {
        DrsRules.StatusOk => NvidiaGameProfileKind.Found,
        StatusExecutableNotFound => NvidiaGameProfileKind.NoProfile,
        StatusPathAmbiguous => NvidiaGameProfileKind.Ambiguous,
        _ => NvidiaGameProfileKind.Unreadable,
    };
}
