using System.Text.Json;
using System.Text.Json.Serialization;
using Mesura.Core.Firmware;
using Mesura.Core.GpuControl;
using Mesura.Core.Windows;
using Mesura.Platform.Windows.Gpu;
using Mesura.Platform.Windows.Windows;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Gpu;
using Mesura.Setup.Windows.Windows;

namespace Mesura.Cli.Setup;

/// <summary>
/// <c>mesura gpu amd [--json]</c>: what AMD's driver reports through ADLX about the Radeon GPUs (0.6, read only; no setter is ever called). It runs ADLX in this process, so a crash inside AMD's
/// DLL ends this command and nothing else: a caller that must survive one (the window) starts this command as a child process. Exit 0 when ADLX answered, 3 when it is not available here.
/// </summary>
internal static class GpuCli
{
    public const string Usage = """
        mesura gpu amd [--json]
          mesura gpu amd set <antilag|sam|freesync|frtc> <on|off> [--gpu N] [--display N] [--fps N] [--change <id>] [--apply]
          mesura gpu amd undo <change id> [--apply]
          mesura gpu amd changes [--json]
          mesura gpu nvidia [--json]
          mesura gpu nvidia set <power-mode|low-latency|frame-limit|shader-cache-size> <value> [--change <id>] [--apply]
          mesura gpu nvidia game --exe <full path of the game's .exe> [--json]
          mesura gpu nvidia undo <change id> [--apply]
          mesura gpu nvidia changes [--json]
          mesura gpu vrr [--json]
          mesura gpu bar [--json]
          mesura gpu roles [--json]
          mesura gpu graphics [--json]
        """;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static int Run(string[] args)
    {
        if (args.Length >= 1 && args[0].Equals("nvidia", StringComparison.OrdinalIgnoreCase))
        {
            return RunNvidia(args.Skip(1).ToArray());
        }

        if (args.Length >= 1 && args[0].Equals("bar", StringComparison.OrdinalIgnoreCase))
        {
            return RunBar(args.Skip(1).ToArray());
        }

        if (args.Length >= 1 && args[0].Equals("vrr", StringComparison.OrdinalIgnoreCase))
        {
            return RunVrr(args.Skip(1).ToArray());
        }

        if (args.Length >= 1 && args[0].Equals("roles", StringComparison.OrdinalIgnoreCase))
        {
            return RunRoles(args.Skip(1).ToArray());
        }

        if (args.Length >= 1 && args[0].Equals("graphics", StringComparison.OrdinalIgnoreCase))
        {
            return RunGraphics(args.Skip(1).ToArray());
        }

        if (args.Length >= 2 && args[0].Equals("amd", StringComparison.OrdinalIgnoreCase) && args[1] is "set" or "undo" or "changes")
        {
            return RunChange(args[1..]);
        }

        var json = args.Contains("--json", StringComparer.OrdinalIgnoreCase);
        if (args.Length == 0 || !args[0].Equals("amd", StringComparison.OrdinalIgnoreCase) || args.Skip(1).Any(a => !a.Equals("--json", StringComparison.OrdinalIgnoreCase)))
        {
            Console.Error.WriteLine($"Usage: {Usage}");
            return 2;
        }

        var report = AmdGpuReader.Read();
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(report, Json));
            return report.Availability == AmdAvailability.Available ? 0 : 3;
        }

        Console.WriteLine("ADLX report (read only; nothing was changed).");
        if (report.Availability != AmdAvailability.Available)
        {
            Console.WriteLine($"  ADLX is not available here: {report.Availability} ({report.Failure}). No AMD driver with ADLX, or it would not start.");
            return 3;
        }

        Console.WriteLine($"  Driver's ADLX {report.DllVersion}; asked for {report.AskedVersion}; {report.Gpus.Count} GPU(s).");
        if (report.Failure is { } failure)
        {
            Console.WriteLine($"  Problem: {failure}");
        }

        foreach (var gpu in report.Gpus)
        {
            Console.WriteLine();
            Console.WriteLine($"GPU {gpu.Index}: {gpu.Name ?? "unknown"}  (vendor {gpu.VendorId ?? "?"}, device {gpu.DeviceId ?? "?"}, revision {gpu.RevisionId ?? "?"}), {gpu.VramMb?.ToString() ?? "?"} MB {gpu.VramType}, BIOS {gpu.BiosVersion ?? "?"}");
            Console.WriteLine($"  Anti-Lag {Show(gpu.AntiLag)}{(gpu.AntiLagLevel is { } level ? $", level {level}" : "")}; Chill {Show(gpu.Chill)}; Boost {Show(gpu.Boost)}; Image Sharpening {Show(gpu.ImageSharpening)}; Enhanced Sync {Show(gpu.EnhancedSync)}");
            Console.WriteLine($"  Frame rate target {Show(gpu.FrameRateTarget)}{(gpu.FrameRateTargetFps is { } frtcFps ? $" at {frtcFps} FPS" : string.Empty)}; SmartAccess Memory {Show(gpu.SmartAccessMemory)}");
            Console.WriteLine($"  V-Sync mode: {gpu.VerticalRefreshMode ?? "unknown"} (the setting's own flag: {Show(gpu.VerticalRefresh)}; the mode is what counts); Radeon Super Resolution {Show(gpu.RadeonSuperResolution)}{(gpu.SuperResolutionSharpness is { } sharp ? $", sharpness {sharp}" : "")}");
            if (gpu.Tessellation is { Supported: true } tess)
            {
                Console.WriteLine($"  Tessellation: {tess.Mode ?? "?"}, level {tess.Level?.ToString() ?? "?"}");
            }
            if (gpu.Tuning is { } t)
            {
                Console.WriteLine($"  Tuning exists: auto {Flag(t.Auto)}, preset {Flag(t.Preset)}, manual GFX {Flag(t.ManualGfx)}, VRAM {Flag(t.ManualVram)}, fan {Flag(t.ManualFan)}, power {Flag(t.ManualPower)}; at factory {Flag(t.AtFactory)}");
            }

            if (gpu.Metrics is { } m)
            {
                Console.WriteLine($"  Now: {m.ClockMhz?.ToString() ?? "?"} MHz, memory {m.MemoryClockMhz?.ToString() ?? "?"} MHz, {m.TemperatureC?.ToString("0.#") ?? "?"} C, {m.PowerW?.ToString("0.#") ?? "?"} W, fan {m.FanRpm?.ToString() ?? "?"} rpm, usage {m.UsagePercent?.ToString("0.#") ?? "?"} %");
            }

            foreach (var problem in gpu.Problems)
            {
                Console.WriteLine($"  (unknown) {problem}");
            }
        }

        if (report.HybridGraphics is { } hybrid)
        {
            Console.WriteLine();
            Console.WriteLine($"Hybrid graphics: {hybrid}");
        }

        foreach (var d in report.Displays)
        {
            Console.WriteLine();
            Console.WriteLine($"Display {d.Index}: {d.Name ?? "unknown"}  ({d.Type ?? "?"}, {d.Connector ?? "?"}), {d.NativeWidth?.ToString() ?? "?"}x{d.NativeHeight?.ToString() ?? "?"} at {d.RefreshHz?.ToString("0.##") ?? "?"} Hz, {d.ScanType ?? "?"}");
            Console.WriteLine($"  FreeSync {Show(d.FreeSync)}; Virtual Super Resolution {Show(d.VirtualSuperResolution)}; GPU scaling {Show(d.GpuScaling)}; integer scaling {Show(d.IntegerScaling)}");
            Console.WriteLine($"  Scaling mode {d.ScalingMode ?? "unknown"}; colour depth {d.ColorDepth ?? "unknown"}; pixel format {d.PixelFormat ?? "unknown"}");
            foreach (var problem in d.Problems)
            {
                Console.WriteLine($"  (unknown) {problem}");
            }
        }

        return 0;
    }

    /// <summary>
    /// <c>set</c>, <c>undo</c> and <c>changes</c> (0.6): a GPU switch is previewed unless <c>--apply</c> is given; nothing is written without it, and every written change is recorded first and read again by a new ADLX session.
    /// </summary>
    private static int RunChange(string[] args)
    {
        var apply = args.Contains("--apply", StringComparer.OrdinalIgnoreCase);

        // 1.0 F0 (F0-03): a write or an undo takes the machine-wide write lock (inherited when the window started this command for its own transaction); a preview and the list don't.
        using var lease = apply && args[0] is "set" or "undo" ? WriteLockCli.Enter($"gpu amd {args[0]}") : WriteLease.Unlocked;
        if (lease is null)
        {
            return WriteLockCli.Busy;
        }

        var store = new SetupStore();
        var changer = new AmdGpuChanger(store);
        switch (args[0])
        {
            case "changes":
                var ids = store.ListGpuChanges();
                if (args.Contains("--json", StringComparer.OrdinalIgnoreCase))
                {
                    Console.WriteLine(RecordsJson(ids, store.ReadGpuChange)); // 1.0 F6 (F6-02): every read verb answers in JSON too
                    return 0;
                }

                Console.WriteLine(ids.Count == 0 ? $"No GPU changes recorded yet ({store.GpuFolder})." : string.Join(Environment.NewLine, ids.Select(id =>
                    GpuChangeRecord.FromJson(store.ReadGpuChange(id) ?? string.Empty) is { } r ? $"{id}  {r.Status,-16}  {r.Feature} {(r.Requested ? "on" : "off")}  {r.GpuName}{(r.DisplayName is { } d ? $" / {d}" : string.Empty)}" : $"{id}  (unreadable)")));
                return 0;
            case "undo" when args.Length >= 2:
                return Print(changer.Revert(args[1], apply), apply, undo: true);
            case "set" when args.Length >= 3 && Feature(args[1]) is { } feature && args[2] is "on" or "off":
                var gpu = Number(args, "--gpu") ?? 0;
                var display = Number(args, "--display");
                if (feature == GpuFeature.FreeSync && display is null)
                {
                    Console.Error.WriteLine("FreeSync is a display setting: give --display N (the numbers are those of 'mesura gpu amd').");
                    return 2;
                }

                // 1.0 P2: the profile engine passes the id it made and journaled before the write (--change); without it the writer makes its own, as before.
                var changeAt = Array.FindIndex(args, a => a.Equals("--change", StringComparison.OrdinalIgnoreCase));
                var changeId = changeAt >= 0 && changeAt + 1 < args.Length ? args[changeAt + 1] : null;
                if (changeAt >= 0 && !GpuChangeId.IsValid(changeId))
                {
                    Console.Error.WriteLine("--change needs a GPU change id (yyyyMMddTHHmmss…Z-gpu-<feature>).");
                    return 2;
                }

                var fps = Number(args, "--fps");
                if (feature == GpuFeature.FrameRateTarget && args[2] == "on" && fps is null)
                {
                    Console.Error.WriteLine("The frame-rate target needs a value: give --fps N (within the driver's range; see the preview).");
                    return 2;
                }

                // F5-02 (owner decision D1): every AMD write is held back until its hardware procedure passes (Anti-Lag HW-A1, SAM HW-A3, FreeSync HW-A5, the frame rate target HW-A4), before ADLX
                // is loaded; the writer checks the same rule again itself.
                if (apply && HeldBack("amd", args[1].ToLowerInvariant()) is { } amdHeld)
                {
                    return amdHeld;
                }

                var change = new AmdChange(feature, gpu, display, args[2] == "on", feature == GpuFeature.FrameRateTarget ? fps : null);
                return Print(apply ? changer.Apply(change, changeId) : changer.Preview(change), apply, undo: false);
            default:
                Console.Error.WriteLine($"Usage: {Usage}");
                return 2;
        }
    }

    /// <summary><c>mesura gpu nvidia</c>: what NVIDIA's driver says through NVAPI (read only), like <c>mesura gpu amd</c>; exit 3 when there is no NVIDIA driver.</summary>
    private static int RunNvidia(string[] rest)
    {
        if (rest.Length >= 1 && rest[0].Equals("game-set", StringComparison.OrdinalIgnoreCase))
        {
            // Owner decision Q-1 (2026-12-05, with OD-6): per game is read only. The 1.0 development command is answered, not written: no NVAPI, no write lock, no record, with or without --apply
            // and whatever switch is on. NvidiaDrsWriter has no per-game write left to call.
            Console.Error.WriteLine("Per-game NVIDIA settings are read only in Mesura (owner decision Q-1): power mode and Low Latency are set in the Base Profile only (OD-6), and Mesura never "
                + "writes a game's driver profile. Nothing was changed. 'mesura gpu nvidia game --exe <path>' shows a game's profile; 'mesura gpu nvidia undo <id> --apply' still undoes a per-game change recorded earlier.");
            return 2;
        }

        if (rest.Length >= 1 && rest[0] is "set" or "undo" or "changes" or "vrr-set" or "game")
        {
            return RunNvidiaChange(rest);
        }

        if (rest.Any(a => !a.Equals("--json", StringComparison.OrdinalIgnoreCase)))
        {
            Console.Error.WriteLine($"Usage: {Usage}");
            return 2;
        }

        var report = NvidiaGpuReader.Read();
        if (rest.Length > 0)
        {
            Console.WriteLine(JsonSerializer.Serialize(report, Json));
            return report.Availability == NvidiaAvailability.Available ? 0 : 3;
        }

        Console.WriteLine("NVAPI report (read only; nothing was changed).");
        if (report.Availability != NvidiaAvailability.Available)
        {
            Console.WriteLine($"  NVAPI is not available here: {report.Availability} ({report.Failure}). No NVIDIA driver, or it would not start.");
            return 3;
        }

        Console.WriteLine($"  Driver {report.DriverVersion} ({report.Branch}); {report.Gpus.Count} GPU(s).");
        foreach (var gpu in report.Gpus)
        {
            Console.WriteLine($"GPU {gpu.Index}: {gpu.Name ?? "unknown"}");
            foreach (var d in gpu.Displays)
            {
                Console.WriteLine($"  Display {d.Index} ({d.GdiName ?? "no Windows output matched"}): variable refresh {Three(d.VrrPossible, "possible", "not possible")}, {Three(d.VrrEnabled, "on", "off")}{(d.VrrRequested is true ? ", requested" : string.Empty)}{(d.Problem is { } p ? $" ({p})" : string.Empty)}");
            }
        }

        foreach (var profile in report.Profiles)
        {
            Console.WriteLine($"Profile '{profile.Kind}'{(profile.SameAsBase is true ? ": the same as the Base Profile" : string.Empty)}{(profile.Problem is { } pp ? $": {pp}" : string.Empty)}");
            foreach (var s in profile.Settings)
            {
                Console.WriteLine($"  {s.Label,-34} {(s.Set is true ? $"set: 0x{s.Value:X8} ({s.Source})" : s.Set is false ? "not set (the driver's default applies)" : $"unknown ({s.Status})")}");
            }
        }

        return 0;
    }

    /// <summary>
    /// <c>mesura gpu nvidia set|undo|changes</c> (1.0 P3): one core setting of the NVIDIA Base Profile (<see cref="DrsSettings"/>), previewed unless <c>--apply</c> is given; every written change is
    /// recorded first and read again by a new session, and undo puts back exactly the state from before, only while the setting still holds Mesura's value. Never a profile reset, never a new profile.
    /// </summary>
    private static int RunNvidiaChange(string[] args)
    {
        var apply = args.Contains("--apply", StringComparer.OrdinalIgnoreCase);

        // 1.0 F0 (F0-03): as for AMD; the variable-refresh set is one transaction too.
        using var lease = apply && args[0] is "set" or "undo" or "vrr-set" ? WriteLockCli.Enter($"gpu nvidia {args[0]}") : WriteLease.Unlocked;
        if (lease is null)
        {
            return WriteLockCli.Busy;
        }

        var store = new SetupStore();
        var writer = new NvidiaDrsWriter(store);
        switch (args[0])
        {
            case "changes":
                var ids = store.ListNvidiaChanges();
                if (args.Contains("--json", StringComparer.OrdinalIgnoreCase))
                {
                    Console.WriteLine(RecordsJson(ids, store.ReadNvidiaChange));
                    return 0;
                }

                Console.WriteLine(ids.Count == 0 ? $"No NVIDIA changes recorded yet ({store.NvidiaFolder})." : string.Join(Environment.NewLine, ids.Select(id =>
                    NvidiaChangeRecord.FromJson(store.ReadNvidiaChange(id) ?? string.Empty) is { } r && DrsSettings.ById(r.SettingId) is { } s
                        ? $"{id}  {r.Status,-16}  {s.Key} = {s.Describe(r.Requested)}  (before: {r.Before.Describe(s)}){(r.IsGame ? $"  in profile \"{r.Profile}\" for {r.Application}" : string.Empty)}"
                        : $"{id}  (unreadable)")));
                return 0;
            case "undo" when args.Length >= 2:
                return PrintNvidia(writer.Revert(args[1], apply), apply);
            case "game":
                return RunNvidiaGame(writer, args);
            case "vrr-set":
                return apply && HeldBack("nvidia", "vsync") is { } setHeld ? setHeld : RunNvidiaSet(writer, args, apply);
            case "set" when args.Length >= 3 && DrsSettings.ByKey(args[1]) is { } setting:
                if (setting.Parse(args[2]) is not { } value)
                {
                    Console.Error.WriteLine($"'{args[2]}' is not a value NVIDIA's header allows for {setting.Label}: {setting.Min}..{setting.Max}" +
                        (setting.Named.Count > 0 ? $" or {string.Join(", ", setting.Named.Keys)}" : string.Empty) + ".");
                    return 2;
                }

                // 1.0 P6: the profile engine passes the id it made and journaled (--change). V-Sync is never written here: only inside the variable-refresh set (vrr-set, 1.0 P7).
                var nvidiaChangeAt = Array.FindIndex(args, a => a.Equals("--change", StringComparison.OrdinalIgnoreCase));
                var nvidiaChangeId = nvidiaChangeAt >= 0 && nvidiaChangeAt + 1 < args.Length ? args[nvidiaChangeAt + 1] : null;
                if (nvidiaChangeAt >= 0 && !GpuChangeId.IsValid(nvidiaChangeId))
                {
                    Console.Error.WriteLine("--change needs a GPU change id (yyyyMMddTHHmmss…Z-gpu-nvidia).");
                    return 2;
                }

                if (apply && HeldBack("nvidia", setting.Key) is { } nvidiaHeld)
                {
                    return nvidiaHeld;
                }

                var change = new NvidiaChange(setting, value);
                return PrintNvidia(apply ? writer.Apply(change, nvidiaChangeId) : writer.Preview(change), apply);
            default:
                Console.Error.WriteLine($"Usage: {Usage}");
                Console.Error.WriteLine($"Settings: {string.Join(", ", DrsSettings.Core.Select(s => s.Key + (s.Writable ? string.Empty : " (read only)")))}.");
                return 2;
        }
    }

    private static string? Option(string[] args, string name)
    {
        var at = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    /// <summary>
    /// <c>mesura gpu nvidia game --exe &lt;path&gt; [--json]</c> (1.0 F2, F2-03): the driver profile NVIDIA applies to one game, its programs and the per-game settings in it; read only. With no
    /// profile it says so: Mesura never creates one (OD-2 = C). Exit 0 when the driver answered (a profile or none), 2 for a path that is not a full .exe path, 3 when NVAPI could not be used.
    /// </summary>
    private static int RunNvidiaGame(NvidiaDrsWriter writer, string[] args)
    {
        var path = Option(args, "--exe");
        if (!NvidiaGameProfiles.IsFullExePath(path))
        {
            Console.Error.WriteLine("game needs --exe <full path of the game's .exe>, for example --exe \"C:\\Games\\Game\\game.exe\".");
            return 2;
        }

        var reading = writer.ReadGame(path!);
        if (args.Contains("--json", StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                path,
                profile = reading.Profile is { } p ? new { kind = p.Kind, name = p.ProfileName, predefined = p.Predefined, applicationCount = p.ApplicationCount, applications = p.Applications, status = p.Status, unavailable = p.Unavailable } : null,
                settings = reading.Settings.Select(s => new { key = s.Setting.Key, id = $"0x{s.Setting.Id:X8}", kind = s.State?.Kind, value = s.State?.Value, problem = s.Problem }),
                validation = GraphicsValidation.Sentence(GraphicsValidation.NvidiaPerGame),
                failure = reading.Failure,
            }, Json));
            return reading.Profile is null ? 3 : 0;
        }

        if (reading.Profile is not { } profile)
        {
            Console.WriteLine(reading.Failure);
            return 3;
        }

        if (profile.Unavailable is { } why)
        {
            Console.WriteLine(why);
            return 0;
        }

        Console.WriteLine($"NVIDIA's driver applies the profile \"{profile.ProfileName}\" ({(profile.Predefined == true ? "NVIDIA's own" : "made outside Mesura")}) to {profile.Path}.");
        Console.WriteLine($"Programs in the profile ({profile.ApplicationCount?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"}): "
            + (profile.Applications.Count == 0 ? "(none could be read)" : string.Join(", ", profile.Applications.Select(a => a.FriendlyName is { Length: > 0 } f ? $"{f} ({a.Name})" : a.Name))));
        foreach (var s in reading.Settings)
        {
            Console.WriteLine($"  {s.Setting.Key,-12} {(s.State is { } state ? state.Describe(s.Setting) : $"unreadable ({s.Problem})")}");
        }

        Console.WriteLine(GraphicsValidation.Sentence(GraphicsValidation.NvidiaPerGame));
        return 0;
    }

    /// <summary>
    /// <c>mesura gpu nvidia vrr-set --refresh &lt;hz&gt; [--limit &lt;fps&gt; --limit-change &lt;id&gt;] [--vsync-change &lt;id&gt;] --apply</c> (1.0 P7): the profile engine's way to NVIDIA's variable-refresh
    /// set, written as one transaction (one DRS session, one save) under the ids the engine journaled. Not offered in the usage: the set is planned by Maximum, and the writer checks its conditions
    /// itself (one active display with variable refresh on, the cap for that refresh rate, V-Sync only FORCEON). Without <c>--apply</c> nothing is written.
    /// </summary>
    private static int RunNvidiaSet(NvidiaDrsWriter writer, string[] args, bool apply)
    {
        string? Value(string name)
        {
            var at = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
            return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
        }

        if (!double.TryParse(Value("--refresh"), System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var refresh) || DisplaySync.Cap(refresh) is null)
        {
            Console.Error.WriteLine("vrr-set needs --refresh <Hz> (30–1000).");
            return 2;
        }

        var items = new List<(NvidiaChange, string)>();
        if (Value("--limit-change") is { } limitId)
        {
            if (!uint.TryParse(Value("--limit"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var limit) || !GpuChangeId.IsValid(limitId))
            {
                Console.Error.WriteLine("--limit-change needs --limit <fps> and a GPU change id.");
                return 2;
            }

            items.Add((new NvidiaChange(DrsSettings.FrameRateLimit, limit, refresh), limitId));
        }

        if (Value("--vsync-change") is { } vsyncId)
        {
            if (!GpuChangeId.IsValid(vsyncId))
            {
                Console.Error.WriteLine("--vsync-change needs a GPU change id.");
                return 2;
            }

            items.Add((new NvidiaChange(DrsSettings.VerticalSync, DrsSettings.VerticalSync.Named["FORCEON"], refresh), vsyncId));
        }

        if (items.Count == 0 || !apply)
        {
            Console.WriteLine(items.Count == 0 ? "Nothing named: give --limit-change and/or --vsync-change." : "Preview only: nothing was changed. The set is written with --apply (administrator rights are needed).");
            return items.Count == 0 ? 2 : 0;
        }

        var outcome = writer.ApplySet(items);
        Console.WriteLine(outcome.Message);
        foreach (var r in outcome.Records)
        {
            Console.WriteLine($"Change {r.Id}: {r.Status}.");
        }

        return outcome.Status is GpuChangeStatus.Applied or GpuChangeStatus.NotWritten ? 0 : 1;
    }

    /// <summary>
    /// 1.0 P7 (OD-5): a command-line write of a GPU setting not yet validated on hardware is held back like its catalog operation, before any driver library is loaded: exit 2 with the reason.
    /// The engine, when validation turned the switch on, passes it on to this process; previews, readings and undo are never held back.
    /// </summary>
    private static int? HeldBack(string vendor, string feature)
    {
        if (!GraphicsValidation.CommandLineWriteHeldBack(vendor, feature))
        {
            return null;
        }

        Console.Error.WriteLine($"Writing this {vendor.ToUpperInvariant()} setting is held back in this build until it is validated on real hardware (OD-5); nothing was changed. "
            + "Without --apply the preview still shows what it would do, and a change made earlier can still be undone.");
        return 2;
    }

    private static int PrintNvidia(NvidiaChangeOutcome outcome, bool apply)
    {
        foreach (var note in outcome.Notes)
        {
            Console.WriteLine($"  Note: {note}");
        }

        Console.WriteLine(outcome.Message);
        if (outcome.Record is { } r)
        {
            Console.WriteLine($"Change {r.Id}: {r.Status}.{(r.Status == GpuChangeStatus.Applied ? $" Undo with: mesura gpu nvidia undo {r.Id} --apply" : string.Empty)}");
        }

        if (!apply && outcome.Status == GpuChangeStatus.NotWritten && outcome.Record is null && outcome.Current is not null && outcome.Message.StartsWith("Would", StringComparison.Ordinal))
        {
            Console.WriteLine("Preview only: nothing was changed. Add --apply to write it (administrator rights are needed).");
        }

        return outcome.Status is GpuChangeStatus.Failed or GpuChangeStatus.NotConfirmed or GpuChangeStatus.RevertIncomplete ? 1 : 0;
    }

    /// <summary>
    /// <c>mesura gpu roles</c> (1.0 P1): every graphics adapter Windows lists with its role (gaming, display only, idle, unknown), the gaming adapter and why, from Windows alone (DXCore and the display
    /// paths), and, when Windows lists an AMD adapter, which GPU the AMD Anti-Lag reading targets (that one step loads ADLX, read only, as <c>mesura gpu amd</c> does). Exit 0 when the adapters were read,
    /// 3 when Windows' adapter list could not be read.
    /// </summary>
    private static int RunRoles(string[] rest)
    {
        if (rest.Any(a => !a.Equals("--json", StringComparison.OrdinalIgnoreCase)))
        {
            Console.Error.WriteLine($"Usage: {Usage}");
            return 2;
        }

        var roles = GpuRoleReader.Read();
        GpuFeatureReading? antiLag = null;
        List<DriverGpuLine>? amdGpus = null;
        if (roles.Adapters.Any(a => a.Adapter.VendorId == GpuRoles.AmdVendorId))
        {
            antiLag = new SystemStateReader().ReadGpuFeature(GpuSetting.Amd, GpuSetting.AntiLag);

            // The driver's own list with the ids exactly as given, so the Anti-Lag target can be confirmed by eye on a real PC (read only, as mesura gpu amd).
            var report = AmdGpuReader.Read();
            amdGpus = report.Availability != AmdAvailability.Available ? [] : [.. report.Gpus.Select(g =>
            {
                var identity = AmdGpuIdentity.Of(g, out var problem);
                var pnp = AmdGpuIdentity.WithoutInstance(g.PnpString);
                return new DriverGpuLine(g.Index, g.Name, $"VendorId '{g.VendorId ?? "none"}', DeviceId '{g.DeviceId ?? "none"}', RevisionId '{g.RevisionId ?? "none"}', PnP '{pnp ?? "none"}'",
                    identity?.ToString(), problem, roles.Gaming is { } gaming && AmdGpuIdentity.Matches(g, gaming.Adapter));
            })];
        }

        Console.WriteLine(rest.Length > 0 ? JsonSerializer.Serialize(new { roles, antiLag, amdGpus }, Json) : GpuRoleText.Render(roles, antiLag, amdGpus).TrimEnd());
        return roles.Basis == GpuRoleBasis.AdaptersUnreadable ? 3 : 0;
    }

    /// <summary>
    /// <c>mesura gpu graphics [--json]</c> (1.0 F6, F6-01): the Graphics page's facts from the command line, read only (no driver write, no lock): adapters and roles, displays, variable refresh, Windows'
    /// graphics settings with the stored value and what it means here, the findings, the drift findings of what Mesura changed, and every graphics writer's validation status (<see cref="GraphicsReport"/>).
    /// NVIDIA's library is loaded only when Windows lists an NVIDIA adapter. Exit 0 when the adapters were read, 3 when Windows' adapter list could not be read.
    /// </summary>
    private static int RunGraphics(string[] rest)
    {
        if (rest.Any(a => !a.Equals("--json", StringComparison.OrdinalIgnoreCase)))
        {
            Console.Error.WriteLine($"Usage: {Usage}");
            return 2;
        }

        var problems = new List<string>();
        var roles = GpuRoleReader.Read();
        var displays = GpuRoleReader.ReadDisplays(out var displayProblem);
        if (displayProblem is { Length: > 0 })
        {
            problems.Add(displayProblem);
        }

        var assessment = DisplayVrr.Assess(VrrFactsReader.Read(out var notes));
        var reader = new SystemStateReader(new SystemTools());
        var scheduling = reader.ReadEffect(EffectCheck.GpuScheduling);
        var directX = reader.ReadRegistry("HKCU", GraphicsOverviewBuilder.DirectXSettingsPath, GraphicsOverviewBuilder.DirectXSettingsValue);
        uint? vsync = null;
        if (roles.Adapters.Any(a => a.Adapter.VendorId == DrsSettings.NvidiaVendorId))
        {
            // The Base Profile's V-Sync as the driver holds it (F1-03's finding); unread or not set gives none, as on the page.
            vsync = NvidiaGpuReader.Read().Profiles.FirstOrDefault(p => p.Kind == "base" && p.Problem is null)?.Settings
                .FirstOrDefault(s => string.Equals(s.Id, $"0x{DrsSettings.VerticalSync.Id:X8}", StringComparison.OrdinalIgnoreCase)) is { Set: true, Value: { } v } ? v : null;
        }

        var overview = GraphicsOverviewBuilder.Build(roles, displays, new GraphicsVrr(assessment, notes), scheduling, directX, reader.Build, TokenDefaults.Revision(reader), vsync);

        // The drift findings of what Mesura changed and still owns, from the history and a fresh reading (as the page and the plan show them).
        var store = new SetupStore();
        var runs = new List<Mesura.Core.Setup.SetupRun>();
        foreach (var id in store.ListRuns())
        {
            try
            {
                if (store.ReadRunRecord(id) is { } json)
                {
                    runs.Add(Mesura.Core.Setup.SetupRun.FromJson(json));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException)
            {
                problems.Add($"The history record {id} could not be read ({e.Message}); its changes are not in the drift findings.");
            }
        }

        var drift = DriftFindings.Owned(runs).Count == 0 ? [] : DriftFindings.From(runs, reader.ForEvaluationPass(), WindowsCatalog.Default);
        var report = GraphicsReport.From(overview, drift, WindowsCatalog.IsHeldBack, problems);
        Console.WriteLine(rest.Length > 0 ? report.ToJson() : report.ToText());
        return roles.Basis == GpuRoleBasis.AdaptersUnreadable ? 3 : 0;
    }

    /// <summary><c>mesura gpu vrr</c>: every display a driver reports, whether variable refresh is on, can be turned on or is not possible, and why (read only).</summary>
    private static int RunVrr(string[] rest)
    {
        if (rest.Any(a => !a.Equals("--json", StringComparison.OrdinalIgnoreCase)))
        {
            Console.Error.WriteLine($"Usage: {Usage}");
            return 2;
        }

        var facts = VrrFactsReader.Read(out var notes);
        var assessment = DisplayVrr.Assess(facts);
        if (rest.Length > 0)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { assessment, notes }, Json));
            return 0;
        }

        Console.WriteLine("Variable refresh (read only; nothing was changed).");
        Console.WriteLine(assessment.Summary);
        foreach (var v in assessment.Displays)
        {
            var f = v.Fact;
            Console.WriteLine();
            Console.WriteLine($"{f.Vendor} display {f.Index}: {f.Name}{(f.RefreshHz is { } hz ? $", {hz:0.##} Hz" : string.Empty)}: {v.State}");
            Console.WriteLine($"  {v.Explanation}");
            if (v.Action is { } action)
            {
                Console.WriteLine($"  What to do: {action}");
            }
        }

        foreach (var note in notes)
        {
            Console.WriteLine($"(note) {note}");
        }

        return 0;
    }

    /// <summary>
    /// <c>mesura gpu bar</c>: Resizable BAR / SmartAccess Memory for this PC, layer by layer (processor, card, board, Above 4G Decoding, Re-Size BAR in the BIOS, the driver), what is read and what is inferred,
    /// and, when it is off, why and the steps for this board's maker. Read only; the BIOS is never touched.
    /// </summary>
    private static int RunBar(string[] rest)
    {
        if (rest.Any(a => !a.Equals("--json", StringComparison.OrdinalIgnoreCase)))
        {
            Console.Error.WriteLine($"Usage: {Usage}");
            return 2;
        }

        var facts = FirmwareFacts.From(SystemInfoReader.Read("cli"), FirmwareReader.Read());
        DriverBarState? driver = null;
        if (AmdGpuReader.Read() is { Availability: AmdAvailability.Available } amd && amd.Gpus.Count > 0)
        {
            driver = new(amd.Gpus[0].SmartAccessMemory.Supported, amd.Gpus[0].SmartAccessMemory.Enabled);
        }

        var assessment = ResizableBarAdvisor.Assess(facts, driver);
        if (rest.Length > 0)
        {
            Console.WriteLine(JsonSerializer.Serialize(assessment, Json));
            return 0;
        }

        Console.WriteLine("Resizable BAR / SmartAccess Memory (read only; nothing was changed).");
        Console.WriteLine($"  Card: {assessment.Gpu}");
        foreach (var layer in assessment.Layers)
        {
            Console.WriteLine($"  {layer.Name,-24} {layer.State,-22} {layer.Detail}");
        }

        Console.WriteLine();
        Console.WriteLine($"{assessment.Verdict}: {assessment.Reason}");
        if (assessment.MesuraCanChangeIt)
        {
            Console.WriteLine("  Mesura can turn the driver's switch on: mesura gpu amd set sam on (preview; add --apply to write it).");
        }

        foreach (var step in assessment.Instruction)
        {
            Console.WriteLine($"  - {step.En}");
        }

        return 0;
    }

    /// <summary>
    /// 1.0 F6 (F6-02): the recorded changes as a JSON array, each record exactly as it is stored (its own schema), or <c>{ "id", "unreadable": true }</c> for one that isn't JSON. Read only.
    /// </summary>
    private static string RecordsJson(IReadOnlyList<string> ids, Func<string, string?> read)
    {
        var items = new List<object>();
        foreach (var id in ids)
        {
            try
            {
                using var doc = JsonDocument.Parse(read(id) ?? string.Empty);
                items.Add(doc.RootElement.Clone());
            }
            catch (JsonException)
            {
                items.Add(new { id, unreadable = true });
            }
        }

        return JsonSerializer.Serialize(items, Json);
    }

    private static string Three(bool? value, string yes, string no) => value is null ? "unknown" : value.Value ? yes : no;

    private static GpuFeature? Feature(string word) => word switch { "antilag" => GpuFeature.AntiLag, "sam" => GpuFeature.SmartAccessMemory, "freesync" => GpuFeature.FreeSync, "frtc" => GpuFeature.FrameRateTarget, _ => null };

    private static int? Number(string[] args, string name)
    {
        var at = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return at >= 0 && at + 1 < args.Length && int.TryParse(args[at + 1], out var n) ? n : null;
    }

    private static int Print(AmdChangeOutcome outcome, bool apply, bool undo)
    {
        if (outcome.Preview is { } p)
        {
            Console.WriteLine($"{p.Gpu}{(p.Display is { } d ? $" / {d}" : string.Empty)}: {p.Feature} is {Show(p.Current)}; asked: {(p.Requested ? "on" : "off")}.");
            foreach (var effect in p.SideEffects)
            {
                Console.WriteLine($"  Beside it: {effect}");
            }
        }

        Console.WriteLine(outcome.Message);
        if (outcome.Record is { } r)
        {
            Console.WriteLine($"Change {r.Id}: {r.Status}.{(undo ? string.Empty : $" Undo with: mesura gpu amd undo {r.Id} --apply")}");
        }

        if (!apply && outcome.Status == GpuChangeStatus.NotWritten && outcome.Preview?.CanApply == true)
        {
            Console.WriteLine("Preview only: nothing was changed. Add --apply to write it.");
        }

        return outcome.Status is GpuChangeStatus.Failed or GpuChangeStatus.NotConfirmed or GpuChangeStatus.RevertIncomplete ? 1 : 0;
    }

    private static string Show(GpuFeatureState state) =>
        state.Supported is false ? "not supported" : state.Enabled is null ? "unknown"
            : (state.Enabled.Value ? $"on{(state.Level is { } l ? $" (level {l})" : string.Empty)}" : $"off{(state.Level is { } l2 ? $" (level {l2})" : string.Empty)}")
                + (state.Value is { } v ? $", {v} FPS" : string.Empty);

    private static string Flag(bool? value) => value is null ? "unknown" : value.Value ? "yes" : "no";

    private static string Show(AmdFeature feature) =>
        feature.Supported is null ? $"unknown{(feature.Problem is { } p ? $" ({p})" : "")}" : !feature.Supported.Value ? "not supported" : feature.Enabled is null ? "supported, state unknown" : feature.Enabled.Value ? "on" : "off";
}
