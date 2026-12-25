using Mesura.Core.Profiles;
using Mesura.Core.Setup;
using Mesura.Core.Windows;
using Mesura.Platform.Windows.Windows;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Windows;

namespace Mesura.Cli.Setup;

/// <summary>
/// The <c>windows</c> verbs: list the Windows configuration operations with their state on this PC, show one, preview
/// and apply a selection, and revert a recorded run. Apply and revert preview by default; <c>--apply</c> changes the PC
/// and records the run, with every setting's exact previous value.
/// </summary>
internal static class WindowsCli
{
    public const string Usage = """
          mesura windows list [--category <name>]
          mesura windows presets
          mesura windows plan [--profile <id>] [--group-off a,b] [--entry-off x,y] [--entry-on x,y] [--json]
          mesura windows show --id <operation>
          mesura windows apply (--id <a,b> | --preset <p> | --profile <level> [--group-off a,b] [--entry-off x,y] [--entry-on x,y])... [--apply]
          mesura windows revert --run <run id> [--apply]
          mesura windows restore-points
          mesura windows restore-point [--apply]
        """;

    public const string Help = """
        windows list     Lists the Windows configuration operations and each one's state on this PC:
                         applied, not applied, partly applied, not applicable (e.g. the component was
                         removed), manual or for information. Read-only.
        windows presets  Lists the operation presets. Read-only.
        windows plan     Plans a profile (maximum-performance by default) for this PC: per group, what would be applied, what is
                         already set, what the profile's power plan covers, and what is not for this PC, with the reason. Read-only.
        windows show     Shows one operation: what it changes and why, its limitations, its current and
                         target values, and for a manual one the steps. Read-only.
        windows apply    Previews the chosen operations, presets and --profile levels: a level, whether named with --profile or --preset, is planned for this PC
                         as 'windows plan' shows it (with --preset, the level's defaults; Maximum when both levels are named), and what it leaves out here is
                         listed with the reason; other presets give their lists; --id operations are applied as named. Each operation is still checked on this
                         PC: what would change, what is already done or not applicable, and what needs an elevated terminal. With --apply it
                         changes only the settings that differ, reads each back, and records the run
                         with every previous value. A failed operation puts back what it changed.
        windows revert   Previews restoring a recorded run's previous values; with --apply restores those
                         still holding what the run wrote (a setting changed since is left alone).
        windows restore-points  Lists the System Restore points Windows has (needs an elevated terminal). Read-only.
        windows restore-point   Previews making a System Restore point; with --apply makes one (elevated). 'windows apply
                         --apply' makes one itself, unless the run changes nothing for the whole PC, before it
                         starts; --no-restore-point skips that.
        """;

    private const int Ok = 0;
    private const int Failed = 1;
    private const int UsageCode = 2;

    public static int Run(string[] args)
    {
        if (args.Length == 0 || args is ["--help"] or ["-h"])
        {
            Console.Error.WriteLine(Usage);
            return Ok;
        }

        if (!TryLoadCatalog(out var catalog, out var source))
        {
            return Failed;
        }

        Console.Error.WriteLine($"Windows catalog: {source} ({catalog.Operations.Count} operations, {catalog.Presets.Count} presets).");
        var options = Options(args[1..], out var apply, out var error);
        if (options is null)
        {
            Console.Error.WriteLine(error);
            return UsageCode;
        }

        var reader = new SystemStateReader(new SystemTools());
        return args[0] switch
        {
            "list" => List(catalog, reader, Single(options, "--category")),
            "presets" => Presets(catalog),
            "plan" => ProfilePlanCli.Run(catalog, reader, options),
            "show" when Single(options, "--id") is { } id => Show(catalog, reader, id),
            "apply" => Apply(catalog, reader, options, apply),
            "revert" when Single(options, "--run") is { } run => Revert(reader, run, apply),
            "restore-points" => RestorePointList(reader),
            "restore-point" => RestorePointCreate(reader, apply),
            _ => Bad($"windows: unknown verb or missing argument. {Usage}"),
        };
    }

    /// <summary>Whether this process runs as administrator (an elevated run never reads an edited catalog: <see cref="CatalogFiles.Windows"/>).</summary>
    private static bool IsAdministrator()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }

    /// <summary>Loads the edited catalog if there is one (<see cref="CatalogFiles"/>), else the built-in copy.</summary>
    public static bool TryLoadCatalog(out WindowsCatalog catalog, out string source)
    {
        var loaded = CatalogFiles.Windows(IsAdministrator());
        catalog = loaded.Catalog ?? WindowsCatalog.Default;
        source = loaded.Source;
        if (loaded.Error is not null)
        {
            Console.Error.WriteLine(loaded.Error);
            return false;
        }

        if (CatalogFiles.StaleNote(WindowsCatalog.FileName, CatalogFiles.NewSinceCopied(loaded)) is { Length: > 0 } stale)
        {
            Console.Error.WriteLine(stale);
        }

        if (CatalogFiles.SetAsideNote(WindowsCatalog.FileName, loaded) is { Length: > 0 } aside)
        {
            Console.Error.WriteLine(aside);
        }

        return true;
    }

    /// <summary>
    /// Resolves preset ids and operation ids to operations, presets first, each once (0.9, <see cref="LevelPlanning.Resolve"/>): a preset that is a level
    /// (Mesura Reference, Maximum performance) is planned for this PC with the level's defaults, exactly as <c>windows plan --profile</c> plans it without
    /// choices, and Maximum supersedes Reference when both are named; other presets give their lists; operations named with <c>--id</c> are applied as named.
    /// The hardware is read only when a level is named. <c>null</c> with the reason in <paramref name="error"/> for an unknown id.
    /// </summary>
    public static WindowsResolution? Resolve(WindowsCatalog catalog, SystemStateReader reader, IReadOnlyList<string> ids, IReadOnlyList<string> presets, out string? error)
    {
        error = null;
        if (presets.FirstOrDefault(p => catalog.PresetById(p) is null) is { } badPreset)
        {
            error = $"Unknown preset '{badPreset}' (see 'windows presets').";
            return null;
        }

        if (ids.FirstOrDefault(id => catalog.ById(id) is null) is { } badId)
        {
            // A retired operation (0.9: Windows' High performance and Ultimate plans, the IPv6 unbinding) is never applied; what an earlier version applied with
            // it still undoes from history.
            error = WindowsCatalog.Retired.ById(badId) is not null
                ? $"'{badId}' was retired from Mesura and is no longer applied; a run an earlier version recorded with it can still be undone ('history list', 'windows revert')."
                : WindowsCatalog.IsWithheld(badId) ? Withheld(badId)
                : $"Unknown operation '{badId}' (see 'windows list').";
            return null;
        }

        var levels = presets.Any(p => LevelPlanning.IsLevel(catalog.PresetById(p)!, OptimizationProfiles.Default));
        var hardware = levels ? ProfilePlanCli.ReadHardware(reader) : null;
        return LevelPlanning.Resolve(presets, ids, PlanningContext.Reading(catalog, hardware, reader), ExplicitOperations.AsNamed);
    }

    private static int List(WindowsCatalog catalog, SystemStateReader reader, string? category)
    {
        Console.Error.WriteLine($"Windows build {reader.Build}.");
        SetupOutput.WriteScope(reader);
        var operations = catalog.Operations.Where(o => category is null || o.Category.Contains(category, StringComparison.OrdinalIgnoreCase));
        var pass = reader.ForEvaluationPass(); // 1.0 F0 (F0-02): one pass for the list
        foreach (var group in operations.Select(o => WindowsEvaluator.Evaluate(o, pass)).GroupBy(e => e.Operation.Category))
        {
            Console.WriteLine(group.Key);
            foreach (var e in group)
            {
                Console.WriteLine($"  [{StateLabel(e),-11}] {e.Operation.Id,-38} {e.Operation.Name} [{SetupOutput.Scope(e.Operation)}]{Flags(e.Operation)}");
            }
        }

        return Ok;
    }

    private static int Presets(WindowsCatalog catalog)
    {
        foreach (var preset in catalog.Presets)
        {
            Console.WriteLine($"{preset.Id,-24} {preset.Name}: {preset.Description}");
            Console.WriteLine($"{"",-24} {string.Join(", ", preset.OperationIds)}");
        }

        return Ok;
    }

    private static int Show(WindowsCatalog catalog, SystemStateReader reader, string id)
    {
        if (catalog.ById(id) is not { } op)
        {
            return Bad(WindowsCatalog.IsWithheld(id) ? Withheld(id) : $"Unknown operation '{id}' (see 'windows list').");
        }

        var e = WindowsEvaluator.Evaluate(op, reader);
        Console.WriteLine($"{op.Name} ({op.Id}); {op.Category}");
        Console.WriteLine($"  {op.Description}");
        Console.WriteLine($"  Risk: {RiskLabel(op.Risk)}; takes effect: {ActivationLabel(op.Activation)}{(op.NeedsElevation ? "; needs an elevated terminal" : "")}");
        if (op.Applicable)
        {
            Console.WriteLine($"  Confirmed by: {op.Confirmation switch { Confirmation.InEffect => "an independent effect check on top of the stored value", Confirmation.SystemReported => "the part of Windows that owns it (read back after the change)", _ => "the stored registry value read back (Windows can't be asked whether it honours it)" }}");
        }

        if (op.MinBuild is not null || op.MaxBuild is not null)
        {
            Console.WriteLine($"  Windows builds: {op.MinBuild?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "any"} to {op.MaxBuild?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "current"}");
        }

        if (op.Limitations.Length > 0)
        {
            Console.WriteLine($"  Limitations: {op.Limitations}");
        }

        if (Mesura.Core.GpuControl.GraphicsValidation.Sentence(op.Id) is { } validation)
        {
            // 1.0 F0 (F0-04): the status comes from the validation table, never from the catalog text.
            Console.WriteLine($"  {validation}");
        }

        Console.WriteLine($"  Source: {op.Source}");
        Console.WriteLine($"  State here: {StateLabel(e)}. {e.Reason}");
        static string Shown(string value) => value.Length == 0 ? "(empty)" : value;
        foreach (var item in e.Items)
        {
            // Guided entries only read; a real target may be an empty string (a key's default value).
            Console.WriteLine(op.Observation is not null
                ? $"    {item.Target} = {Shown(item.Current)}"
                : $"    {item.Target}: {Shown(item.Current)} -> {Shown(item.Desired)}{(item.Matches ? " (already)" : "")}{(item.Present ? "" : " (not present)")}");
        }

        if (op.Manual is { } manual)
        {
            Console.WriteLine("  Steps:");
            for (var i = 0; i < manual.Steps.Count; i++)
            {
                Console.WriteLine($"    {i + 1}. {manual.Steps[i]}");
            }

            foreach (var link in manual.Links)
            {
                Console.WriteLine($"    See: {link}");
            }
        }

        if (op.Observation is { } observation)
        {
            if (observation.Consequence.Length > 0)
            {
                Console.WriteLine($"  If you turn it off: {observation.Consequence}");
            }

            if (observation.Restore.Length > 0)
            {
                Console.WriteLine($"  To restore: {observation.Restore}");
            }

            Console.WriteLine($"  Change it here: {observation.OpenUri}   (run: start {observation.OpenUri})");
        }

        return Ok;
    }

    private static int Apply(WindowsCatalog catalog, SystemStateReader reader, Dictionary<string, List<string>> options, bool apply)
    {
        // A level named by --profile too is planned once, with the command line's choices, not again with its defaults.
        var profileId = options.GetValueOrDefault("--profile") is { Count: > 0 } named ? named[0] : null;
        var presets = (options.GetValueOrDefault("--preset") ?? []).Where(p => !p.Equals(profileId, StringComparison.OrdinalIgnoreCase)).ToList();
        var resolution = Resolve(catalog, reader, options.GetValueOrDefault("--id") ?? [], presets, out var error);
        IReadOnlyList<WindowsOperation>? operations = resolution?.Operations;
        if (resolution is not null)
        {
            // A --preset that names a level was planned for this PC with the level's defaults (0.9): say what it leaves out here, and why.
            ProfilePlanCli.WriteNotHere(resolution.NotHere, "Not applied on this PC (planned for its hardware):");
            foreach (var id in resolution.SetAside)
            {
                Console.WriteLine($"  '{id}' is set aside: Maximum performance, named too, holds everything it applies except its power plan.");
            }
        }

        if (operations is not null && options.ContainsKey("--profile"))
        {
            // A level planned for this PC, as the app plans it (hardware, what is already set, what the level's power plan covers, group and entry choices): exactly the operations
            // 'windows plan' lists. A --preset that names a level is planned the same way, with the level's defaults.
            if (ProfilePlanCli.Build("windows apply", catalog, reader, options, out _, out error) is not { } plan)
            {
                return Bad(error!);
            }

            operations = [.. plan.OperationIds.Select(catalog.ById).OfType<WindowsOperation>().Concat(operations).DistinctBy(o => o.Id, StringComparer.OrdinalIgnoreCase)];
        }

        if (operations is { Count: 0 } && (resolution is { Levels.Count: > 0 } || profileId is not null))
        {
            // A level that is already in place, or plans nothing for this PC: nothing to change, as a preview of an applied list says.
            Console.WriteLine("Nothing to change: on this PC the level plans no operation that isn't already applied (see 'windows plan').");
            return Ok;
        }

        if (operations is null || operations.Count == 0)
        {
            return Bad(error ?? "windows apply needs --id <operation>, --preset <preset> or --profile <level> (see 'windows list', 'windows presets', 'windows plan').");
        }

        if (WindowsConfigurator.Conflicts(operations, reader) is { Count: > 0 } conflicts)
        {
            return Bad("These operations can't run together:" + Environment.NewLine + "  " + string.Join(Environment.NewLine + "  ", conflicts));
        }

        var configurator = new WindowsConfigurator(reader, new WindowsWriter(reader.User, reader.Tools as SystemTools));
        var preview = configurator.Preview(operations);
        SetupOutput.WriteScope(reader);
        Console.WriteLine(apply ? "Applying:" : "Preview (nothing changed):");
        SetupOutput.WriteWindowsPreview(preview, reader.IsElevated);
        if (!apply)
        {
            Console.WriteLine(preview.Any(p => p.State is OperationState.NotApplied or OperationState.Partial)
                ? "Re-run with --apply to make these changes; each is recorded and can be reverted with 'windows revert'."
                : "Nothing to change.");
            return Ok;
        }

        using var lease = WriteLockCli.Enter("windows apply"); // 1.0 F0 (F0-03): recovery, restore point, journal, writes and record as one transaction
        if (lease is null)
        {
            return WriteLockCli.Busy;
        }

        RecoveryCli.Run(reader);
        if (!options.ContainsKey("--no-restore-point") && reader.IsElevated && operations.Any(o => o.Applicable && o.MachineWide && o.NeedsElevation)
            && preview.Any(p => p.State is OperationState.NotApplied or OperationState.Partial))
        {
            // A System Restore point beneath Mesura's own undo, as the window makes: before whole-PC changes, never blocking them.
            var why = new RestorePoints().TryCreate($"Mesura: before {operations.Count} changes").Sentence;
            Console.Error.WriteLine(why is null ? "Made a System Restore point first." : $"No restore point was made: {why}");
        }

        var started = DateTimeOffset.UtcNow;
        var store = new SetupStore();
        var runId = store.NewRunId(started, "windows-apply");
        // Ctrl+C stops after the current operation, so what was applied is still recorded and revertible; a crash or a closed console leaves the
        // run's journal, which the next start turns into a record (0.8).
        var journal = new RunJournalFile(store, runId, "windows-apply", started);
        var outcomes = SetupOutput.WithCancel((_, token) => configurator.Apply(operations, token, journal));
        var run = SetupRun.Create(runId, "windows-apply", null, SetupRun.Stamp(started), SetupRun.Stamp(DateTimeOffset.UtcNow), [], [], outcomes) with { Stopped = SetupRun.LeftOut(operations, outcomes) ? true : null };
        if (outcomes.Any(o => o.Changes.Count > 0 || !o.Ok))
        {
            store.WriteRunRecord(runId, run.ToJson());
            Console.Error.WriteLine($"Recorded as history run {runId}; undo with 'mesura windows revert --run {runId} --apply'.");
        }

        Console.WriteLine("Result:");
        SetupOutput.WriteWindows(outcomes);
        SetupOutput.WriteFollowUps(run);
        return run.Ok ? Ok : Failed;
    }

    private static int RestorePointList(SystemStateReader reader)
    {
        var points = new RestorePoints().List();
        if (points.Count == 0)
        {
            Console.WriteLine(reader.IsElevated
                ? "No System Restore points (System Protection may be off for this drive)."
                : "No restore points could be read: listing them needs an elevated terminal.");
            return reader.IsElevated ? Ok : Failed;
        }

        foreach (var point in points)
        {
            Console.WriteLine($"  {point.Sequence,5}  {point.Created.LocalDateTime:yyyy-MM-dd HH:mm}  {point.Description}");
        }

        return Ok;
    }

    private static int RestorePointCreate(SystemStateReader reader, bool apply)
    {
        if (!apply)
        {
            Console.WriteLine("Preview (nothing changed): would make a System Restore point named 'Mesura: manual'. Re-run with --apply (elevated terminal).");
            return Ok;
        }

        if (!reader.IsElevated)
        {
            return Bad("windows restore-point --apply needs an elevated terminal (Run as administrator).");
        }

        var why = new RestorePoints().TryCreate("Mesura: manual").Sentence;
        Console.WriteLine(why ?? "Made a System Restore point.");
        return why is null ? Ok : Failed;
    }

    private static int Revert(SystemStateReader reader, string runId, bool apply)
    {
        var store = new SetupStore();
        RecoveryCli.Run(reader, store); // so a run recovered from a crash can be named here
        SetupRun recorded;
        try
        {
            recorded = store.ReadRunRecord(runId) is { } json
                ? SetupRun.FromJson(json)
                : throw new FormatException($"No run '{runId}' (see 'history list').");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
        {
            return Bad(e.Message);
        }

        var steps = recorded.WindowsSteps.Where(s => s.Changes.Count > 0).ToList();
        if (steps.Count == 0)
        {
            Console.WriteLine($"Run {runId} changed no Windows settings; nothing to revert.");
            return Ok;
        }

        if (!apply)
        {
            Console.WriteLine($"Preview (nothing changed): run {runId} changed these settings; reverting restores each previous value");
            Console.WriteLine("where the setting still holds what the run wrote:");
            foreach (var step in steps)
            {
                Console.WriteLine($"  {step.Name} ({step.OperationId})");
                foreach (var change in step.Changes)
                {
                    Console.WriteLine(change.Kind == ChangeKind.RegistryToken
                        ? $"      {change.Target}: {change.TokenAfter ?? WindowsEvaluator.NotSet} -> {change.TokenBefore ?? WindowsEvaluator.NotSet} (only this entry; the rest of the string is put back only if nothing else changed)"
                        : $"      {change.Target}: {change.After ?? WindowsEvaluator.NotSet} -> {change.Before ?? WindowsEvaluator.NotSet}");
                }
            }

            Console.WriteLine("Re-run with --apply to revert.");
            return Ok;
        }

        using var lease = WriteLockCli.Enter("windows revert"); // 1.0 F0 (F0-03)
        if (lease is null)
        {
            return WriteLockCli.Busy;
        }

        var clock = RunClock.After(store, recorded.Id, () => DateTimeOffset.UtcNow);
        var started = clock();
        var newId = store.NewRunId(started, "windows-revert");
        _ = TryLoadCatalog(out var trusted, out _);
        var outcomes = new WindowsConfigurator(reader, new WindowsWriter(reader.User, reader.Tools as SystemTools), trusted)
            .Revert(steps, new RunJournalFile(store, newId, "windows-revert", started), UndoHistory.Around(recorded, store.ReadRuns()));
        if (outcomes.All(o => o.Status == WindowsOpStatus.RevertSkipped))
        {
            // The same rule as the app: nothing was put back, so no empty revert is recorded. Product quality, Phase 2: why each was left comes from a reading;
            // a device that isn't here now or a setting that couldn't be read is said as such, and the run can be reverted again later.
            if (outcomes.Any(o => o.Left?.Any(l => l.Why is LeftReason.Gone or LeftReason.Unreadable) == true))
            {
                Console.WriteLine("Nothing was put back:");
                foreach (var o in outcomes)
                {
                    Console.WriteLine($"  {o.OperationId}: {o.Detail}");
                }

                return Ok;
            }

            Console.WriteLine("Nothing to revert: every setting this run changed is already back, or was changed since.");
            foreach (var line in StillInPlace(store, RunUndo.Summary(store, recorded, null), recorded))
            {
                Console.WriteLine(line);
            }

            return Ok;
        }

        var run = SetupRun.Create(newId, "windows-revert", null, SetupRun.Stamp(started), SetupRun.Stamp(clock()), [], [], outcomes, undoOf: recorded.Id);
        store.WriteRunRecord(newId, run.ToJson());
        Console.WriteLine("Result:");
        SetupOutput.WriteWindows(outcomes);
        SetupOutput.WriteFollowUps(run);
        foreach (var line in StillInPlace(store, RunUndo.Summary(store, recorded, run), recorded))
        {
            Console.WriteLine(line);
        }

        Console.Error.WriteLine($"Recorded as history run {newId}.");
        return run.Ok ? Ok : Failed;
    }

    /// <summary>What a revert can't have put back (2026-12-25): settings without an earlier value in the run, app settings (this command reverts Windows settings only), and other entries of the same run.</summary>
    private static IEnumerable<string> StillInPlace(SetupStore store, UndoSummary summary, SetupRun recorded)
    {
        if (RunUndo.Unrecorded(store, recorded))
        {
            yield return "More changes of this run are only in its journal, which couldn't be made into a history record yet. They are not put back; Mesura tries again the next time it starts.";
        }

        if (summary.NoPreviousValue.Count > 0)
        {
            yield return $"No earlier value in this run, so left as they are: {string.Join(", ", summary.NoPreviousValue.Select(s => s.OperationId))}. They already held the run's value when it came to them.";
        }

        if (recorded.Config.Where(c => c.Written.Count > 0).Select(c => c.AppName).Distinct(StringComparer.Ordinal).ToList() is { Count: > 0 } apps)
        {
            yield return $"App settings of this run are not put back by this command: {string.Join(", ", apps)}. Undo them in the app, under Activity.";
        }

        if (summary.OtherEntries > 0)
        {
            yield return $"The same run left {summary.OtherEntries} more history entr{(summary.OtherEntries == 1 ? "y" : "ies")} that can still be reverted (see 'history list').";
        }
    }

    private static Dictionary<string, List<string>>? Options(string[] args, out bool apply, out string? error)
    {
        apply = false;
        error = null;
        var options = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--apply")
            {
                apply = true;
            }
            else if (args[i] is "--no-restore-point" or "--json")
            {
                options[args[i]] = [];
            }
            else if (args[i] is "--id" or "--preset" or "--category" or "--run" or "--profile" or "--group-off" or "--entry-off" or "--entry-on" && i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                var key = args[i];
                if (!options.TryGetValue(key, out var list))
                {
                    options[key] = list = [];
                }

                list.AddRange(args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }
            else
            {
                error = $"windows: unexpected argument '{args[i]}'.";
                return null;
            }
        }

        return options;
    }

    private static string? Single(Dictionary<string, List<string>> options, string key) =>
        options.TryGetValue(key, out var list) && list.Count > 0 ? list[0] : null;

    /// <summary>An operation this build holds back until its write is validated on hardware (1.0 P5, OD-5): built in, not offered; a change it made earlier still undoes from history.</summary>
    private static string Withheld(string id) =>
        $"'{id}' is held back in this build until its write is validated on real hardware (a real Windows installation, NVIDIA card or Radeon, as the setting needs); nothing was changed. A run that changed it can still be undone ('history list', 'windows revert').";

    private static int Bad(string message)
    {
        Console.Error.WriteLine(message);
        return UsageCode;
    }

    private static string Flags(WindowsOperation op) =>
        (op.NeedsElevation ? "  [admin]" : "") + (op.Risk == RiskClass.Undocumented ? "  [undocumented]" : "") + (op.Activation == Activation.Reboot ? "  [restart]" : "");

    /// <summary>The word of the cards: "applied" only where Windows (or an independent check) confirms it, "set" where only the stored value was read back.</summary>
    public static string StateLabel(OperationEvaluation evaluation) =>
        evaluation.State == OperationState.Applied && evaluation.Operation.Applicable && evaluation.Operation.Confirmation == Confirmation.Stored ? "set" : StateLabel(evaluation.State);

    public static string StateLabel(OperationState state) => state switch
    {
        OperationState.Applied => "applied",
        OperationState.NotApplied => "-",
        OperationState.Partial => "partial",
        OperationState.PendingRestart => "restart",
        OperationState.Inapplicable => "n/a",
        OperationState.Unknown => "unknown",
        OperationState.Manual => "manual",
        OperationState.Observation => "info",
        OperationState.Blocked => "blocked",
        _ => state.ToString(),
    };

    private static string RiskLabel(RiskClass risk) => risk switch
    {
        RiskClass.Observe => "information only (R0)",
        RiskClass.UserPreference => "user preference, reversible in Settings (R1)",
        RiskClass.SystemConfiguration => "system configuration, reversible (R2)",
        RiskClass.Undocumented => "undocumented setting: treat as an experiment (R3)",
        RiskClass.Manual => "manual procedure",
        _ => risk.ToString(),
    };

    public static string ActivationLabel(Activation activation) => activation switch
    {
        Activation.Immediate => "immediately",
        Activation.ExplorerRestart => "after Explorer restarts or you sign out",
        Activation.SignOut => "after signing out",
        Activation.Reboot => "after a restart",
        _ => activation.ToString(),
    };
}
