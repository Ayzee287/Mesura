namespace Mesura.Core.Windows;

/// <summary>
/// A strict, token-preserving view of a Windows <c>Key=Value;Key=Value;</c> string value such as
/// <c>HKCU\Software\Microsoft\DirectX\UserGpuPreferences\DirectXUserGlobalSettings</c> (1.0 P5, research 04 E.2, spike P0-D). Microsoft does not document the format (it is known
/// from observed values), so the parser refuses anything it does not fully understand and such a value is never rewritten. It never reorders, never changes case or spacing, keeps
/// tokens it does not know byte for byte and keeps whether the string ended with <c>;</c>.
/// </summary>
public sealed class TokenString
{
    private readonly List<(string Key, string Value)> _tokens;

    private TokenString(List<(string Key, string Value)> tokens, bool trailingSeparator)
    {
        _tokens = tokens;
        TrailingSeparator = trailingSeparator;
    }

    /// <summary>Whether the string ended with <c>;</c> (an empty or missing value counts as ending with one, so a token added to it is written as <c>Key=Value;</c>).</summary>
    public bool TrailingSeparator { get; }

    public IReadOnlyList<(string Key, string Value)> Tokens => _tokens;

    /// <summary>
    /// Parses a raw value; <c>null</c> (no value) and the empty string parse as no tokens. Refused, with the reason in <paramref name="problem"/>: a segment that is not exactly one
    /// <c>Key=Value</c> (no <c>=</c>, an empty key, a second <c>=</c>, an empty segment), a key with characters outside <c>[A-Za-z0-9_]</c>, and a key that appears twice (which of the two
    /// Windows honours is unknown).
    /// </summary>
    public static TokenString? TryParse(string? raw, out string? problem)
    {
        problem = null;
        if (string.IsNullOrEmpty(raw))
        {
            return new TokenString([], trailingSeparator: true);
        }

        var parts = raw.Split(';');
        var trailing = raw.EndsWith(';');
        var count = trailing ? parts.Length - 1 : parts.Length;
        var tokens = new List<(string Key, string Value)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < count; i++)
        {
            var part = parts[i];
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0 || part.IndexOf('=', eq + 1) >= 0)
            {
                problem = $"segment {i + 1} '{part}' is not Key=Value";
                return null;
            }

            var key = part[..eq];
            if (!IsKey(key))
            {
                problem = $"key '{key}' has characters outside [A-Za-z0-9_]";
                return null;
            }

            if (!seen.Add(key))
            {
                problem = $"key '{key}' appears twice, and which one Windows honours is unknown";
                return null;
            }

            tokens.Add((key, part[(eq + 1)..]));
        }

        return new TokenString(tokens, trailing);
    }

    /// <summary>A token key as the parser accepts it: letters, digits and underscores, 1 to 64 of them.</summary>
    public static bool IsKey(string? key) => key is { Length: > 0 and <= 64 } && key.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    /// <summary>A token value as a parsed string can hold it (no <c>;</c>, no <c>=</c>, no control characters, at most 256 characters); <c>null</c> stands for "no such token".</summary>
    public static bool IsValue(string? value) => value is null || (value.Length <= 256 && value.All(c => c is not (';' or '=') && !char.IsControl(c)));

    /// <summary>The token's value, the key matched without regard to case; <c>null</c> when the string has no such token.</summary>
    public string? Get(string key) => _tokens.FirstOrDefault(t => t.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>The string with one token set: replaced in place (the key keeps the spelling found) or added at the end.</summary>
    public string With(string key, string value)
    {
        var list = new List<(string Key, string Value)>(_tokens);
        var index = list.FindIndex(t => t.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            list[index] = (list[index].Key, value);
        }
        else
        {
            list.Add((key, value));
        }

        return Render(list, index >= 0 ? TrailingSeparator : true);
    }

    /// <summary>The string with one token removed (an undo, when the token wasn't there before).</summary>
    public string Without(string key) =>
        Render([.. _tokens.Where(t => !t.Key.Equals(key, StringComparison.OrdinalIgnoreCase))], TrailingSeparator);

    /// <summary>The tokens other than <paramref name="key"/>, in order, as found.</summary>
    public IEnumerable<(string Key, string Value)> Others(string key) => _tokens.Where(t => !t.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    private static string Render(List<(string Key, string Value)> tokens, bool trailing)
    {
        var body = string.Join(';', tokens.Select(t => $"{t.Key}={t.Value}"));
        return tokens.Count == 0 ? string.Empty : trailing ? body + ";" : body;
    }
}

/// <summary>
/// One token inside a shared string value that an operation sets (1.0 P5, research 04 E.2): the catalog primitive <c>registryToken</c>. Unlike a plain registry value, only this token
/// is changed; every other token of the string (the other Windows graphics settings, Auto HDR among them, and tokens Mesura doesn't know) stays as found. Only the locations, keys and
/// values in <see cref="Allowed"/> exist, so an edited catalog can't reach another value or token: Auto HDR (<see cref="AutoHdr"/>) is shown as a fact only and never written (OD-4).
/// </summary>
public sealed record RegistryTokenSetting(string Hive, string Path, string Name, string Key, string Value)
{
    /// <summary>The per-user DirectX graphics settings (Settings &gt; System &gt; Display &gt; Graphics); the format of the value is not documented by Microsoft.</summary>
    public const string DirectXPath = @"Software\Microsoft\DirectX\UserGpuPreferences";

    public const string DirectXValue = "DirectXUserGlobalSettings";

    /// <summary>"Optimizations for windowed games" (Windows 11).</summary>
    public const string WindowedOptimizations = "SwapEffectUpgradeEnable";

    /// <summary>Windows' own "Variable refresh rate" switch for DirectX 11 full-screen games without their own VRR support.</summary>
    public const string VariableRefreshRate = "VRROptimizeEnable";

    /// <summary>Auto HDR: read and shown only (OD-4); no catalog entry may write it.</summary>
    public const string AutoHdr = "AutoHDREnable";

    /// <summary>The tokens Mesura writes, with the values it may write (on only: research 04 E.1 finds no tuning reason to switch either off).</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Allowed = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
    {
        [WindowedOptimizations] = ["1"],
        [VariableRefreshRate] = ["1"],
    };

    public string Target => $@"{Hive}\{Path}\{Name}: {Key}";

    /// <summary>Whether a value is the one string the token primitive works on.</summary>
    public static bool IsLocation(string? hive, string? path, string? name) =>
        hive == "HKCU" && string.Equals(path, DirectXPath, StringComparison.OrdinalIgnoreCase) && string.Equals(name, DirectXValue, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a location, key and value are among the ones Mesura writes.</summary>
    public static bool IsAllowed(string? hive, string? path, string? name, string? key, string? value) =>
        IsLocation(hive, path, name) && key is not null && value is not null
        && Allowed.TryGetValue(key, out var values) && values.Contains(value, StringComparer.Ordinal);
}

/// <summary>The value and token from before a token was written: the whole raw string (<c>null</c> when there was no value) and the token's own value (<c>null</c> when absent).</summary>
public sealed record TokenBefore(string? RawValue, string? TokenValue);

/// <summary>What writing one token would do: the new raw string, or why nothing is written (<see cref="AlreadySet"/>, or a <see cref="Problem"/> with a value Mesura doesn't understand).</summary>
public sealed record TokenSetPlan(string? NewRaw, TokenBefore Before, bool AlreadySet, string? Problem)
{
    public bool CanWrite => NewRaw is not null;
}

public enum TokenUndoKind
{
    /// <summary>Nothing changed since the write: the exact previous raw value comes back (or the value is deleted, if there was none).</summary>
    RestoreWholeValue,

    /// <summary>Other tokens changed since the write: only Mesura's token is put back, the later changes stay.</summary>
    RestoreTokenOnly,

    /// <summary>Mesura's token was changed since, or the value is no longer understood: nothing is touched.</summary>
    Skip,
}

/// <summary>How to undo one token write, from a fresh reading: the raw value to write (or delete), or why it is left alone.</summary>
public sealed record TokenUndoPlan(TokenUndoKind Kind, string? NewRaw, bool DeleteValue, string Reason);

/// <summary>
/// The write and undo rules for one token inside a shared string (research 04 E.2): the before-image is the whole raw value or its absence, plus the token's own value. An undo puts
/// back the whole raw value only when nothing changed since Mesura wrote it; when other tokens changed, only Mesura's token; when Mesura's token itself was changed (or the value became
/// unreadable as tokens), nothing.
/// </summary>
public static class TokenWrite
{
    public static TokenSetPlan PlanSet(string? currentRaw, string key, string value)
    {
        var parsed = TokenString.TryParse(currentRaw, out var problem);
        if (parsed is null)
        {
            return new(null, new(currentRaw, null), false, problem);
        }

        var before = new TokenBefore(currentRaw, parsed.Get(key));
        return string.Equals(before.TokenValue, value, StringComparison.Ordinal)
            ? new(null, before, true, null)
            : new(parsed.With(key, value), before, false, null);
    }

    /// <param name="currentRaw">The value now (<c>null</c>: there is none).</param>
    /// <param name="writtenRaw">The raw value Mesura wrote (<c>null</c> when what is being undone deleted the value).</param>
    /// <param name="writtenValue">The token's value Mesura wrote (<c>null</c> when it removed the token).</param>
    public static TokenUndoPlan PlanUndo(string? currentRaw, string? writtenRaw, string key, string? writtenValue, TokenBefore before)
    {
        ArgumentNullException.ThrowIfNull(before);
        if (string.Equals(currentRaw, writtenRaw, StringComparison.Ordinal))
        {
            return new(TokenUndoKind.RestoreWholeValue, before.RawValue, before.RawValue is null, "nothing changed since the write: the exact previous value comes back");
        }

        var parsed = TokenString.TryParse(currentRaw, out var problem);
        if (parsed is null)
        {
            return new(TokenUndoKind.Skip, null, false, $"the value is no longer in a form Mesura understands ({problem}), so it is left as it is");
        }

        if (!string.Equals(parsed.Get(key), writtenValue, StringComparison.Ordinal))
        {
            return new(TokenUndoKind.Skip, null, false, $"{key} was changed since Mesura wrote it, so the later choice stays");
        }

        var restored = before.TokenValue is null ? parsed.Without(key) : parsed.With(key, before.TokenValue);

        // Only Mesura's token was left and there was no value before: the value goes, as it was.
        var delete = restored.Length == 0 && before.RawValue is null;
        return new(TokenUndoKind.RestoreTokenOnly, delete ? null : restored, delete, "other tokens changed since the write: only Mesura's token is put back");
    }

    /// <summary>
    /// Whether a recorded token change is one Mesura could have made (the trust rule of the undo, as <see cref="RevertTrust"/> and <c>DrsRules.IsTrustworthy</c>): both raw values parse,
    /// the token values are well formed and differ, each raw value holds the token value the record says, and the two raw values hold exactly the same other tokens in the same order. So
    /// an undo that puts back a raw value can never add, drop or change any other token (Auto HDR among them), however the record was edited.
    /// </summary>
    public static bool IsConsistent(string? beforeRaw, string? afterRaw, string? key, string? tokenBefore, string? tokenAfter, out string? problem)
    {
        problem = null;
        if (!TokenString.IsKey(key))
        {
            problem = "the token name isn't one the format allows";
            return false;
        }

        if (!TokenString.IsValue(tokenBefore) || !TokenString.IsValue(tokenAfter) || string.Equals(tokenBefore, tokenAfter, StringComparison.Ordinal))
        {
            problem = "the token values are malformed or the same";
            return false;
        }

        var before = TokenString.TryParse(beforeRaw, out var beforeProblem);
        var after = TokenString.TryParse(afterRaw, out var afterProblem);
        if (before is null || after is null)
        {
            problem = $"a recorded value isn't in the token format ({beforeProblem ?? afterProblem})";
            return false;
        }

        if (!string.Equals(before.Get(key!), tokenBefore, StringComparison.Ordinal) || !string.Equals(after.Get(key!), tokenAfter, StringComparison.Ordinal))
        {
            problem = "the recorded values don't hold the recorded token";
            return false;
        }

        if (!before.Others(key!).SequenceEqual(after.Others(key!)))
        {
            problem = "the recorded values differ in other tokens";
            return false;
        }

        return true;
    }
}

/// <summary>Windows' own value for a token that has no entry, as far as Mesura knows it on this build (1.0 F0, F4-01).</summary>
public enum TokenDefaultKnowledge
{
    /// <summary>Mesura doesn't treat this token's absence as anything (the behaviour before F4-01): the evaluation compares the missing entry with the wanted value.</summary>
    NotGoverned,

    /// <summary>The default was observed on this exact Windows build; <see cref="TokenDefault.Value"/> is it.</summary>
    Known,

    /// <summary>The token is governed, and its default was never observed on this build: it reads "default not known", and nothing is written on a guess.</summary>
    UnknownOnThisBuild,
}

/// <summary>What a missing token means on this build: whether its default is known, and the value when it is.</summary>
/// <param name="Evidence">Where the default was observed, for the record and the technical view.</param>
public sealed record TokenDefault(TokenDefaultKnowledge Knowledge, string? Value, string? Evidence);

/// <summary>
/// 1.0 F0 (F4-01, owner-approved restore-default behaviour): Windows' default for a token without an entry, by exact Windows build and update revision, only where it was observed. Today one
/// observation exists: on Windows 11 Pro 25H2 build 26200.9457, with no <c>DirectXUserGlobalSettings</c> value at all, Settings showed "Optimizations for windowed games" On; turning it off
/// stored <c>SwapEffectUpgradeEnable=0;</c> and on again <c>SwapEffectUpgradeEnable=1;</c> (HW-W1-2, 2026-12-02, research record). Nothing else is assumed: another revision of the same
/// build, an earlier or later build, and every other token read "default not known". Adding a row needs an observation on that build; a row is never inferred from a neighbour.
/// </summary>
public static class TokenDefaults
{
    /// <summary>One observed default: the token, the exact build and update revision (UBR) it was observed on, the value, and where.</summary>
    public sealed record Observation(string Key, int Build, int Revision, string Value, string Evidence);

    public static IReadOnlyList<Observation> Observed { get; } =
    [
        new(RegistryTokenSetting.WindowedOptimizations, 26200, 9457, "1",
            "HW-W1-2, 2026-12-02: Windows 11 Pro 25H2 26200.9457, no DirectXUserGlobalSettings value, Settings showed the switch On (research record mesura-1.0.0-hw-w1-2-record-2026-12-02)."),
    ];

    /// <summary>The tokens whose missing entry is treated as Windows' default rather than as "not set": only those an owner-approved behaviour covers (windowed optimizations).</summary>
    public static IReadOnlyCollection<string> Governed { get; } = new HashSet<string>([RegistryTokenSetting.WindowedOptimizations], StringComparer.OrdinalIgnoreCase);

    /// <summary>Windows' update revision (UBR) of this installation, read from the registry as every other fact; <c>null</c> when it can't be read.</summary>
    public static int? Revision(ISystemReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var ubr = reader.ReadRegistry("HKLM", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR");
        return ubr is { ValueExists: true, Unreadable: false, Kind: RegistryKind.DWord }
            && int.TryParse(ubr.Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var revision) ? revision : null;
    }

    /// <summary>What a missing entry of <paramref name="key"/> means on this build and revision (a revision that can't be read is never a match).</summary>
    public static TokenDefault For(string key, int build, int? revision)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!Governed.Contains(key))
        {
            return new(TokenDefaultKnowledge.NotGoverned, null, null);
        }

        return Observed.FirstOrDefault(o => o.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && o.Build == build && revision == o.Revision) is { } seen
            ? new(TokenDefaultKnowledge.Known, seen.Value, seen.Evidence)
            : new(TokenDefaultKnowledge.UnknownOnThisBuild, null, null);
    }

    /// <summary>The same for the PC a reader reads.</summary>
    public static TokenDefault For(string key, ISystemReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return Governed.Contains(key) ? For(key, reader.Build, Revision(reader)) : new(TokenDefaultKnowledge.NotGoverned, null, null);
    }
}
