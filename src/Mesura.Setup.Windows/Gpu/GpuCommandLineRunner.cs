using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Mesura.Core.GpuControl;
using Mesura.Core.Windows;
using Mesura.Platform.Windows.Gpu;
using Mesura.Platform.Windows.Windows;

namespace Mesura.Setup.Windows.Gpu;

/// <summary>
/// The one owner of the process launch that lets the window use the GPU drivers' libraries without calling them in its own process (architecture §2.3: process launch only in its owner classes; its
/// neighbours are <c>WindowsWriter</c> and <c>SystemTools</c>). It was <c>AmdCommandLineRunner</c> until 1.0 P1, which renamed it because it now also reads what NVIDIA's library says, for the
/// read-only Graphics page; it has no second owner. It starts Mesura's own <c>cli\mesura.exe</c>, shipped beside the window, with fixed words only: <c>gpu amd --json</c> and <c>gpu vrr --json</c> to read,
/// <c>gpu amd set antilag on|off --gpu N --apply</c> to write, <c>gpu amd changes</c> and <c>gpu amd undo &lt;id&gt; --apply</c> to find and put back a change; since 1.0 P6 also <c>gpu nvidia --json</c>,
/// <c>gpu nvidia set &lt;key&gt; &lt;value&gt; [--vrr-set --refresh &lt;hz&gt;]</c>, <c>gpu amd set frtc|sam|freesync on [--display N] [--fps N]</c>, and <c>gpu nvidia changes|undo</c>. The only variable parts are
/// numbers (a GPU or display index, a header value, a frame rate, a refresh rate), a setting key from the fixed list, a change id the engine made (checked against a pattern), and since 1.0 F7-02 the full path of a game's .exe for the read-only <c>gpu nvidia game --exe &lt;path&gt; --json</c> (checked to be one, passed as a single argument). A crash inside a driver ends that child process and the window goes on, and the writer's record, kept before the write, is how it is put back.
/// </summary>
internal static partial class GpuCommandLineRunner
{
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(30);   // a reading that does not come back in this time is "could not be read": the window is waiting for it
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(120);

    /// <summary>Tests shorten the wait to prove that a command line that never finishes is ended.</summary>
    internal static TimeSpan? TimeoutOverride { get; set; }

    /// <summary>Tests replace the process launch: the arguments in, the exit code and everything printed out (<c>null</c>: it could not run).</summary>
    internal static Func<IReadOnlyList<string>, (int Exit, string Text)?>? RunOverride { get; set; }

    [GeneratedRegex(@"^Change (?<id>\d{8}T\d+Z-gpu-[a-z]+): (?<status>\w+)\.", RegexOptions.Multiline)]
    private static partial Regex ChangeLine();

    [GeneratedRegex(@"^(?<id>\d{8}T\d+Z-gpu-[a-z]+)\s", RegexOptions.Multiline)]
    private static partial Regex ChangeListLine();

    [GeneratedRegex(@"^\d{8}T\d+Z-gpu-[a-z]+$")]
    private static partial Regex ChangeId();

    /// <summary>Whether the command line is there to ask (the window's folder has <c>cli\mesura.exe</c>) or a test stands in for it.</summary>
    public static bool Available => RunOverride is not null || AmdCommandLine.Path is not null;

    /// <summary>
    /// What the AMD driver says about Anti-Lag, read by the command line, for the GPU games run on (1.0 P1): the roles are read here, in the window's process, from Windows alone (no driver library).
    /// Unreadable when the command line could not be run or did not print the report.
    /// </summary>
    public static GpuFeatureReading? ReadAntiLag()
    {
        if (Run(["gpu", "amd", "--json"], ReadTimeout) is not { } answer)
        {
            return GpuFeatureReading.None(GpuAvailability.Unreadable, "The command line that reads the AMD driver could not be run.");
        }

        return AmdCommandLine.ParseReport(answer.Text) is { } report
            ? GpuFeatureReader.FromReport(report, GpuRoleReader.Read())
            : GpuFeatureReading.None(GpuAvailability.Unreadable, "The command line did not print the AMD report.");
    }

    /// <summary>
    /// What the driver says about one GPU setting (1.0 P6), read by the command line and judged here for the GPU games run on: Anti-Lag as before, the other AMD settings from <c>gpu amd --json</c>,
    /// NVIDIA's Base Profile settings from <c>gpu nvidia --json</c>. <c>null</c> for a setting Mesura doesn't write; unreadable when the command line couldn't be run or printed no report.
    /// </summary>
    public static GpuFeatureReading? ReadFeature(string vendor, string feature)
    {
        if (!GpuSetting.Allowed.Any(a => a.Vendor.Equals(vendor, StringComparison.OrdinalIgnoreCase) && a.Feature.Equals(feature, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        if (vendor.Equals(GpuSetting.Nvidia, StringComparison.OrdinalIgnoreCase))
        {
            return ReadNvidia() is { } nvidia
                ? GpuFeatureReader.FromNvidia(nvidia, GpuRoleReader.Read(), feature)
                : GpuFeatureReading.None(GpuAvailability.Unreadable, "The command line that reads the NVIDIA driver could not be run, or printed no report.");
        }

        if (feature.Equals(GpuSetting.AntiLag, StringComparison.OrdinalIgnoreCase))
        {
            return ReadAntiLag();
        }

        return ReadAmd() is { } amd
            ? GpuFeatureReader.FromReport(amd, GpuRoleReader.Read(), feature)
            : GpuFeatureReading.None(GpuAvailability.Unreadable, "The command line that reads the AMD driver could not be run, or printed no report.");
    }

    private static readonly JsonSerializerOptions VrrJson =new() { PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };

    /// <summary>
    /// What the graphics drivers say about variable refresh on each display (1.0 P1, read only), from <c>mesura gpu vrr --json</c>: NVIDIA's and AMD's libraries are loaded by the command line, never by
    /// the window. <c>null</c> with the reason when the command line could not be run or did not print the report; nothing is guessed.
    /// </summary>
    public static VrrAssessment? ReadVrr(out IReadOnlyList<string> notes)
    {
        if (Run(["gpu", "vrr", "--json"], ReadTimeout) is not { } answer)
        {
            notes = ["The command line that reads the graphics drivers could not be run."];
            return null;
        }

        var start = answer.Text.IndexOf('{', StringComparison.Ordinal);
        var end = answer.Text.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            try
            {
                if (JsonSerializer.Deserialize<VrrPrinted>(answer.Text[start..(end + 1)], VrrJson) is { Assessment: { } assessment } printed)
                {
                    notes = printed.Notes ?? [];
                    return assessment;
                }
            }
            catch (JsonException)
            {
                // not the report: said below
            }
        }

        notes = ["The command line did not print the variable-refresh report."];
        return null;
    }

    /// <summary>
    /// What NVIDIA's driver reports (1.0 P3, read only), from <c>mesura gpu nvidia --json</c>: NVAPI is loaded by the command line, never by the window. <c>null</c> when the command line could not be
    /// run or did not print the report.
    /// </summary>
    public static NvidiaReport? ReadNvidia()
    {
        if (Run(["gpu", "nvidia", "--json"], ReadTimeout) is not { } answer)
        {
            return null;
        }

        var start = answer.Text.IndexOf('{', StringComparison.Ordinal);
        var end = answer.Text.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<NvidiaReport>(answer.Text[start..(end + 1)], VrrJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The driver profile NVIDIA applies to one game, its programs and the per-game settings in it (1.0 F7-02, read only), from <c>mesura gpu nvidia game --exe &lt;path&gt; --json</c>. The path is the
    /// only variable part; it is checked to be a full path of an .exe (<see cref="NvidiaGameProfiles.IsFullExePath"/>) and goes to the child as one argument, never through a shell. <c>null</c> when the
    /// path is not one, the command line could not be run or did not print the reading.
    /// </summary>
    public static NvidiaGameReading? ReadNvidiaGame(string exePath)
    {
        if (!NvidiaGameProfiles.IsFullExePath(exePath) || Run(["gpu", "nvidia", "game", "--exe", exePath, "--json"], ReadTimeout) is not { } answer)
        {
            return null;
        }

        var start = answer.Text.IndexOf('{', StringComparison.Ordinal);
        var end = answer.Text.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<GamePrinted>(answer.Text[start..(end + 1)], VrrJson)?.Reading(exePath);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The shape <c>mesura gpu nvidia game --json</c> prints (GpuCli.RunNvidiaGame).</summary>
    private sealed record GamePrinted(GameProfilePrinted? Profile, IReadOnlyList<GameSettingPrinted>? Settings, string? Failure)
    {
        public NvidiaGameReading Reading(string path) => new(
            Profile is { } p ? new NvidiaGameProfile(p.Kind, path, p.Name, p.Predefined, p.ApplicationCount, p.Applications ?? [], p.Status ?? "") : null,
            [.. (Settings ?? []).Select(s => DrsSettings.ByKey(s.Key ?? "") is { } setting
                ? new NvidiaGameSettingReading(setting, s.Kind is { } kind ? new DrsSettingState(kind, s.Value, null) : null, s.Problem)
                : null).OfType<NvidiaGameSettingReading>()],
            Failure);
    }

    private sealed record GameProfilePrinted(NvidiaGameProfileKind Kind, string? Name, bool? Predefined, int? ApplicationCount, IReadOnlyList<NvidiaProfileApplication>? Applications, string? Status);

    private sealed record GameSettingPrinted(string? Key, DrsStateKind? Kind, uint? Value, string? Problem);

    /// <summary>What AMD's driver reports (1.0 P4, read only), from <c>mesura gpu amd --json</c>; <c>null</c> when the command line could not be run or did not print the report.</summary>
    public static AmdAdlxReport? ReadAmd() =>
        Run(["gpu", "amd", "--json"], ReadTimeout) is { } answer ? AmdCommandLine.ParseReport(answer.Text) : null;

    /// <summary>The shape <c>mesura gpu vrr --json</c> prints.</summary>
    private sealed record VrrPrinted(VrrAssessment? Assessment, IReadOnlyList<string>? Notes);

    /// <summary>
    /// Turns the original Anti-Lag on or off through the command line, which keeps its record under <paramref name="changeId"/> (1.0 P2: the engine made the id and journaled the change before
    /// this call). Returns that id and the writer's words, or throws a <see cref="GpuWriteException"/> after putting back what a crashed or unconfirmed run left, saying whether anything remains:
    /// no record under the id means the writer never reached the driver (it keeps its record before the write); a record is undone, and only a confirmed undo leaves nothing.
    /// </summary>
    public static GpuWriteResult SetAntiLag(int gpuIndex, bool enabled, string changeId)
    {
        if (!ChangeId().IsMatch(changeId))
        {
            throw new ArgumentException($"'{changeId}' is not a GPU change id.", nameof(changeId));
        }

        var answer = Run(["gpu", "amd", "set", "antilag", enabled ? "on" : "off", "--gpu", gpuIndex.ToString(System.Globalization.CultureInfo.InvariantCulture), "--change", changeId, "--apply"], WriteTimeout)
            ?? throw new GpuWriteException("The command line that writes the AMD driver could not be run, so nothing was changed.", nothingLeft: true);
        var match = ChangeLine().Match(answer.Text);
        if (match.Success && match.Groups["status"].Value == "Applied" && match.Groups["id"].Value == changeId)
        {
            return new GpuWriteResult(changeId, Words(answer.Text));
        }

        // Not applied, or the command line ended without an answer (a crash inside the driver's library after the write): the record under this id, if the writer got as far as keeping it, is
        // put back. The id is the engine's, so no other record can be taken for it.
        bool nothingLeft;
        var putBack = string.Empty;
        if (ChangeIds() is { } listed && !listed.Contains(changeId, StringComparer.Ordinal))
        {
            nothingLeft = true;
        }
        else
        {
            nothingLeft = Run(["gpu", "amd", "undo", changeId, "--apply"], WriteTimeout) is { } undo && ChangeLine().Match(undo.Text) is { Success: true } undone
                && undone.Groups["status"].Value is "Reverted" or "NotWritten";
            putBack = nothingLeft ? " What the driver changed was put back." : $" Putting it back did not finish; mesura gpu amd undo {changeId} --apply tries again.";
        }

        var said = Words(answer.Text);
        throw new GpuWriteException((said.Length > 0 ? said : $"The command line ended without an answer (exit code {answer.Exit}).") + putBack, nothingLeft);
    }

    /// <summary>
    /// 1.0 P6: writes one GPU setting with a value through the command line, under the engine's <paramref name="changeId"/>, with fixed words only: <c>gpu nvidia set &lt;key&gt; &lt;value&gt;</c> (plus
    /// <c>--vrr-set --refresh &lt;hz&gt;</c> for the variable-refresh set) or <c>gpu amd set &lt;feature&gt; on --gpu N [--display N] [--fps N]</c>, then <c>--change &lt;id&gt; --apply</c>. The same settling as
    /// <see cref="SetAntiLag"/>: a result that isn't applied puts back what the record says, and the exception says whether anything remains.
    /// </summary>
    public static GpuWriteResult SetValue(GpuWriteRequest request, string changeId)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!ChangeId().IsMatch(changeId))
        {
            throw new ArgumentException($"'{changeId}' is not a GPU change id.", nameof(changeId));
        }

        var nvidia = request.Vendor.Equals(GpuSetting.Nvidia, StringComparison.OrdinalIgnoreCase);
        var args = new List<string> { "gpu" };
        if (nvidia)
        {
            if (DrsSettings.ByKey(request.Feature) is not { } setting || request.Value is not { } value || !setting.Allows(value))
            {
                throw new GpuWriteException($"'{request.Feature}' with that value is not an NVIDIA setting Mesura writes; nothing was changed.", nothingLeft: true);
            }

            if (setting.Id == DrsSettings.VerticalSync.Id)
            {
                throw new GpuWriteException("V-Sync is written only inside the variable-refresh set (SetNvidiaSet); nothing was changed.", nothingLeft: true);
            }

            args.AddRange(["nvidia", "set", setting.Key, value.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        }
        else
        {
            var word = request.Feature.ToLowerInvariant() switch
            {
                GpuSetting.FrameRateTarget => "frtc",
                GpuSetting.SmartAccessMemory => "sam",
                GpuSetting.FreeSync => "freesync",
                _ => throw new GpuWriteException($"'{request.Feature}' is not an AMD setting this path writes; nothing was changed.", nothingLeft: true),
            };
            args.AddRange(["amd", "set", word, request.Enabled ? "on" : "off", "--gpu", request.GpuIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
            if (request.DisplayIndex is { } display)
            {
                args.AddRange(["--display", display.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
            }

            if (request.Value is { } fps)
            {
                args.AddRange(["--fps", fps.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
            }
        }

        args.AddRange(["--change", changeId, "--apply"]);
        var maker = nvidia ? "nvidia" : "amd";
        var answer = Run(args, WriteTimeout)
            ?? throw new GpuWriteException($"The command line that writes the {(nvidia ? "NVIDIA" : "AMD")} driver could not be run, so nothing was changed.", nothingLeft: true);
        var match = ChangeLine().Match(answer.Text);
        if (match.Success && match.Groups["status"].Value == "Applied" && match.Groups["id"].Value == changeId)
        {
            return new GpuWriteResult(changeId, Words(answer.Text));
        }

        if (!nvidia && match.Success && match.Groups["status"].Value == "RestartNeeded" && match.Groups["id"].Value == changeId)
        {
            return new GpuWriteResult(changeId, Words(answer.Text), RestartNeeded: true);
        }

        bool nothingLeft;
        var putBack = string.Empty;
        if (ChangeIds(maker) is { } listed && !listed.Contains(changeId, StringComparer.Ordinal))
        {
            nothingLeft = true;
        }
        else
        {
            nothingLeft = Run(["gpu", maker, "undo", changeId, "--apply"], WriteTimeout) is { } undo && ChangeLine().Match(undo.Text) is { Success: true } undone
                && undone.Groups["status"].Value is "Reverted" or "NotWritten";
            putBack = nothingLeft ? " What the driver changed was put back." : $" Putting it back did not finish; mesura gpu {maker} undo {changeId} --apply tries again.";
        }

        var said = Words(answer.Text);
        throw new GpuWriteException((said.Length > 0 ? said : $"The command line ended without an answer (exit code {answer.Exit}).") + putBack, nothingLeft);
    }

    /// <summary>
    /// 1.0 P7: NVIDIA's variable-refresh set through the command line, as one transaction there: <c>gpu nvidia vrr-set --refresh &lt;hz&gt; [--limit &lt;fps&gt; --limit-change &lt;id&gt;]
    /// [--vsync-change &lt;id&gt;] --apply</c>. Applied only when it reports every half applied; otherwise each half the command line recorded is put back from its record, and the exception says
    /// whether anything remains.
    /// </summary>
    public static void SetNvidiaSet(IReadOnlyList<(GpuWriteRequest Request, string ChangeId)> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Any(i => !ChangeId().IsMatch(i.ChangeId)) || items.Count == 0)
        {
            throw new ArgumentException("Not a set of GPU change ids.", nameof(items));
        }

        var refresh = items[0].Request.VrrRefreshHz ?? throw new ArgumentException("The set needs its refresh rate.", nameof(items));
        var args = new List<string> { "gpu", "nvidia", "vrr-set", "--refresh", refresh.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) };
        foreach (var (request, id) in items)
        {
            if (request.Feature == "frame-limit")
            {
                args.AddRange(["--limit", request.Value!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), "--limit-change", id]);
            }
            else
            {
                args.AddRange(["--vsync-change", id]);
            }
        }

        args.Add("--apply");
        var answer = Run(args, WriteTimeout)
            ?? throw new GpuWriteException("The command line that writes the NVIDIA driver could not be run, so nothing was changed.", nothingLeft: true);
        var reported = ChangeLine().Matches(answer.Text).ToDictionary(m => m.Groups["id"].Value, m => m.Groups["status"].Value, StringComparer.Ordinal);
        if (items.All(i => reported.TryGetValue(i.ChangeId, out var status) && status == "Applied"))
        {
            return;
        }

        // Not applied as a whole, or no answer (a crash after the save): each half the writer recorded is put back from its record, newest first.
        var listed = ChangeIds("nvidia");
        var nothingLeft = true;
        foreach (var (_, id) in items.Reverse())
        {
            if (listed is not null && !listed.Contains(id, StringComparer.Ordinal))
            {
                continue;
            }

            nothingLeft &= Run(["gpu", "nvidia", "undo", id, "--apply"], WriteTimeout) is { } undo && ChangeLine().Match(undo.Text) is { Success: true } undone
                && undone.Groups["status"].Value is "Reverted" or "NotWritten";
        }

        var said = Words(answer.Text);
        throw new GpuWriteException((said.Length > 0 ? said : $"The command line ended without an answer (exit code {answer.Exit}).")
            + (nothingLeft ? " What the driver changed was put back." : " Putting it back did not finish; mesura gpu nvidia undo <id> --apply tries again."), nothingLeft);
    }

    /// <summary>Puts a change back through the command line; throws unless it reports the change reverted (or nothing to undo). An NVIDIA change goes to NVIDIA's writer (1.0 P6), any other to AMD's.</summary>
    public static void UndoChange(string changeId)
    {
        if (!ChangeId().IsMatch(changeId))
        {
            throw new ArgumentException($"'{changeId}' is not a GPU change id.", nameof(changeId));
        }

        var maker = changeId.EndsWith("-gpu-nvidia", StringComparison.Ordinal) ? "nvidia" : "amd";
        var answer = Run(["gpu", maker, "undo", changeId, "--apply"], WriteTimeout)
            ?? throw new InvalidOperationException("The command line that writes the AMD driver could not be run, so the change was not put back.");
        var match = ChangeLine().Match(answer.Text);
        if (!match.Success || match.Groups["status"].Value is not ("Reverted" or "NotWritten"))
        {
            throw new InvalidOperationException($"The GPU change {changeId} was not put back: {Words(answer.Text)}");
        }
    }

    /// <summary>The recorded GPU change ids the command line lists, or <c>null</c> when it could not be run (then nothing can be said about a record).</summary>
    private static List<string>? ChangeIds(string maker = "amd") =>
        Run(["gpu", maker, "changes"], ReadTimeout) is { Exit: 0 } answer ? [.. ChangeListLine().Matches(answer.Text).Select(m => m.Groups["id"].Value)] : null;

    /// <summary>The command line's own sentences without the id line and the preview chatter.</summary>
    private static string Words(string text) =>
        string.Join(" ", text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("Change ", StringComparison.Ordinal) && !l.StartsWith("Preview only", StringComparison.Ordinal)
            && !l.StartsWith("Windows catalog:", StringComparison.Ordinal)));

    private static (int Exit, string Text)? Run(IReadOnlyList<string> args, TimeSpan timeout)
    {
        if (RunOverride is { } run)
        {
            return run(args);
        }

        if (AmdCommandLine.Path is not { } exe)
        {
            return null;
        }

        try
        {
            var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args)
            {
                info.ArgumentList.Add(arg);
            }

            // 1.0 F0 (F0-03): while this window holds the machine-wide write lock, its own command line works under it (a write it starts is part of the window's transaction), so the child
            // doesn't wait for a lock its parent holds. Otherwise the variable is removed, so a child never inherits a stale token.
            info.Environment.Remove(SystemWriteLock.InheritVariable);
            if (SystemWriteLock.Shared.HolderToken is { } token)
            {
                info.Environment[SystemWriteLock.InheritVariable] = token;
            }

#pragma warning disable RS0030 // The one launch of Mesura's own command line for the GPU drivers: fixed words, class remarks.
            using var process = Process.Start(info);
#pragma warning restore RS0030
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeoutOverride ?? timeout))
            {
                try
                {
#pragma warning disable RS0030 // Same owner: a command line that does not finish is ended.
                    process.Kill(entireProcessTree: true);
#pragma warning restore RS0030
                }
                catch (InvalidOperationException)
                {
                    // it ended between the wait and the kill
                }

                return null;
            }

            process.WaitForExit();
            return (process.ExitCode, output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult());
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
