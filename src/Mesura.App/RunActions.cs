using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Mesura.Core.Apps;
using Mesura.Core.Config;
using Mesura.Core.Setup;
using Mesura.Core.Windows;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Config;

namespace Mesura.App;

/// <summary>
/// A page's result line after a run: what happened, in its tone, with Undo and Details when they apply. Raw messages
/// (Windows, winget or file errors, in English) go in <see cref="Technical"/>, behind a disclosure, never in the text.
/// </summary>
public sealed class Banner : Observable
{
    private string _title = "";
    private string _detail = "";
    private string _technical = "";
    private string _warning = "";
    private string _tone = Mesura.App.Tone.Neutral;
    private Action? _undo;
    private Action? _details;

    public Banner()
    {
        Undo = new RelayCommand(() => _undo?.Invoke(), () => _undo is not null);
        Details = new RelayCommand(() => _details?.Invoke(), () => _details is not null);
        Close = new RelayCommand(Hide);
    }

    public string Title
    {
        get => _title;
        private set => Set(ref _title, value);
    }

    public string Detail
    {
        get => _detail;
        private set => Set(ref _detail, value);
    }

    public string Tone
    {
        get => _tone;
        private set => Set(ref _tone, value);
    }

    /// <summary>A warning about something around the run (no restore point could be made), kept apart from the result so it never reads as part of it.</summary>
    public string Warning
    {
        get => _warning;
        private set => Set(ref _warning, value);
    }

    /// <summary>The raw messages behind the result, for the "Technical details" disclosure; empty when there are none.</summary>
    public string Technical
    {
        get => _technical;
        private set => Set(ref _technical, value);
    }

    public bool Visible => _title.Length > 0;

    /// <summary>The result as one sentence for assistive technology (the accessible name of the live region).</summary>
    public string Announcement => _detail.Length > 0 ? $"{_title}. {_detail}" : _title;

    /// <summary>Changes with every result shown, even one with the same words, so the live region announces it again.</summary>
    public int Serial { get; private set; }

    public bool CanUndo => _undo is not null;

    public bool HasDetails => _details is not null;

    public RelayCommand Undo { get; }

    public RelayCommand Details { get; }

    public RelayCommand Close { get; }

    public void Show(string tone, string title, string detail = "", Action? undo = null, Action? details = null, string? technical = null, string? warning = null)
    {
        Warning = warning ?? "";
        Tone = tone;
        Detail = detail;
        Technical = technical ?? "";
        _undo = undo;
        _details = details;
        Title = title;
        Serial++;
        Raise(nameof(Announcement));
        Raise(nameof(Serial));
        Raise(nameof(Visible));
        Raise(nameof(CanUndo));
        Raise(nameof(HasDetails));
        Undo.RaiseCanExecuteChanged();
        Details.RaiseCanExecuteChanged();
    }

    public void Hide() => Show(Mesura.App.Tone.Neutral, "");

    /// <summary>
    /// Called when the user leaves the page: a result that went well (or was only information) has been seen and no
    /// longer describes what the page shows next time, so it goes; a warning or a failure stays until dismissed.
    /// </summary>
    public void Settle()
    {
        if (_tone is Mesura.App.Tone.Ok or Mesura.App.Tone.Neutral or Mesura.App.Tone.Info or Mesura.App.Tone.Accent)
        {
            Hide();
        }
    }
}

/// <summary>
/// A page that reacts to being shown (it may read its state again) and to being left (its settled results go; see
/// <see cref="Banner.Settle"/>).
/// </summary>
/// <summary>
/// A page with something open inside it (a details drawer): Back closes that first, and only when nothing is open leaves the page (<c>MainWindow</c>).
/// </summary>
public interface IPageBack
{
    /// <summary>Closes what is open on the page; <c>false</c> when nothing was open.</summary>
    bool CloseOpenDetail();
}

public interface IPageState
{
    void Enter()
    {
    }

    void Leave();
}

/// <summary>
/// The runs every page starts — apply Windows settings, undo a run, restore app settings — with their recording, so
/// Optimize, All settings and Activity do them the same way. Each changes the PC only after the page confirmed it.
/// </summary>
public static class RunActions
{
    /// <summary>The conflicting groups among these operations, in the user's language, or empty.</summary>
    /// <summary>
    /// 1.0 F2 (F2-01, OD-1 = B): the line the confirmation adds when a change replaces an NVIDIA value set outside Mesura, naming those entries; <c>null</c> when none does. In the same dialog,
    /// never a second one.
    /// </summary>
    public static string? OutsideValueNote(IEnumerable<SettingRow> rows)
    {
        var names = rows.Where(r => r.ReplacedOutside.Count > 0).Select(r => r.Name).ToList();
        return names.Count == 0 ? null : Loc.Format("Optimize.ConfirmReplacesOutside", Names(names));
    }

    public static IReadOnlyList<string> Conflicts(Services services, IReadOnlyList<WindowsOperation> ops) =>
        ConflictLines(WindowsConfigurator.ConflictGroups(ops, services.Reader));

    /// <summary>One sentence per conflicting group, naming its entries in the user's language.</summary>
    public static IReadOnlyList<string> ConflictLines(IReadOnlyList<IReadOnlyList<WindowsOperation>> groups) =>
        [.. groups.Select(g => Loc.Format("Common.Conflict", Names([.. g.Select(o => $"«{Loc.Name(o)}»")])))];

    /// <summary>Applies the operations and records the run (when it changed or failed something).</summary>
    public static async Task<(SetupRun Run, bool Recorded, string? RecordError)> ApplyWindowsAsync(Services services, IReadOnlyList<WindowsOperation> ops)
    {
        using var change = services.BeginChange();
        var started = DateTimeOffset.UtcNow;
        services.RestoreNote = "";
        services.RestoreTechnical = "";
        var wantsPoint = services.Settings.RestorePointBeforeChanges && services.Reader.IsElevated && ops.Any(o => o.Applicable && o.MachineWide && o.NeedsElevation);
        var id = services.Store.NewRunId(started, "windows-apply");
        // Each change is in the run's journal before it is made, so a crash mid-run still leaves it undoable (0.8); the record replaces the journal.
        var journal = new RunJournalFile(services.Store, id, "windows-apply", started);
        var outcomes = await Task.Run(() =>
        {
            // 1.0 F0 (F0-03): the machine-wide write lock for the whole transaction (restore point, journal, writes), shared with the command line. When another Mesura change holds it,
            // nothing is done and the run isn't recorded.
            using var lease = SystemWriteLock.Shared.TryAcquire("windows apply");
            if (!lease.Acquired)
            {
                return WindowsConfigurator.Busy(ops, lease);
            }

            if (wantsPoint && services.RestorePoints.TryCreate(Loc.Format("Restore.Description", ops.Count)) is { Made: false } point)
            {
                services.RestoreNote = Loc.Format("Restore.NotMade", Loc.Get($"Restore.Failure.{point.Failure}"));
                services.RestoreTechnical = point.Technical;
            }

            services.Reader.Refresh(); // before-images from the system as it is now
            return services.Windows.Apply(ops, CancellationToken.None, journal);
        });
        var run = SetupRun.Create(id, "windows-apply", null, SetupRun.Stamp(started), SetupRun.Stamp(DateTimeOffset.UtcNow), [], [], outcomes);
        var busy = outcomes.Count > 0 && outcomes.All(o => WriteLease.IsBusy(o.Detail));
        var recorded = !busy && outcomes.Any(o => o.Changes.Count > 0 || !o.Ok);
        var error = recorded ? Dialogs.TryRecord(services, run) : null;
        if (!recorded)
        {
            services.NoteSession(run); // a recorded run is noted when it is recorded
        }
        services.Log($"Windows apply: {outcomes.Count(o => o.Status == WindowsOpStatus.Applied)} of {outcomes.Count} applied"
            + (recorded ? $"; recorded as {id}." : "."));
        foreach (var o in outcomes)
        {
            services.Log($"  {o.Status}: {o.Name} — {o.Detail}");
        }

        return (run, recorded, error);
    }

    /// <summary>Whether a run has anything Mesura can undo (Windows changes, app settings it replaced).</summary>
    public static bool CanUndo(SetupRun run) =>
        run.WindowsSteps.Any(w => w.Changes.Count > 0) || run.Config.Any(c => c.Written.Count > 0);

    /// <summary>
    /// Undoes a run: Windows settings back to their recorded values (a setting changed again since is left alone) and
    /// app settings back from the run's backups (a running app is skipped). App installs aren't undone. The undo is
    /// recorded as its own run, so it can be undone in turn.
    /// </summary>
    /// <returns>
    /// The undo run, or <c>null</c> when there was nothing left to put back; then the apps whose settings file changed
    /// since the run (left as they are) are named, and the Windows outcomes say why each setting was left.
    /// </returns>
    public static async Task<(SetupRun? Run, string? RecordError, IReadOnlyList<string> ChangedSince, IReadOnlyList<WindowsOpOutcome> Windows)> UndoAsync(Services services, SetupRun run)
    {
        using var change = services.BeginChange();
        var (undo, windows, restored) = await Task.Run(() =>
        {
            // 1.0 F0 (F0-03): the undo is one transaction under the machine-wide write lock; when another Mesura change holds it, nothing is put back and the undo can be run again.
            using var lease = SystemWriteLock.Shared.TryAcquire("undo");
            if (!lease.Acquired)
            {
                throw new WriteBusyException(WriteLease.BusyDetail(lease));
            }

            services.Reader.Refresh(); // compare against the system as it is now
            return RunUndo.Run(services.Store, services.Windows, run, () => DateTimeOffset.UtcNow);
        });

        if (undo is null)
        {
            services.Log($"Undo of {run.Id}: nothing to put back."
                + string.Concat(restored.Where(o => o.Status == ConfigImportStatus.ChangedSince).Select(o => $" {o.AppName}: {o.Detail}")));
            foreach (var step in windows)
            {
                services.Log($"  {step.OperationId}: {step.Detail}");
            }

            return (null, null, [.. restored.Where(o => o.Status == ConfigImportStatus.ChangedSince).Select(o => o.AppName)], windows);
        }

        var error = Dialogs.TryRecord(services, undo);
        services.Log(error is null ? $"Undo of {run.Id}: recorded as {undo.Id}." : $"Undo of {run.Id}: made, and its record {undo.Id} couldn't be written: {error}");
        return (undo, error, [], windows);
    }

    /// <summary>
    /// What an undo left as it was, by reason (product quality, Phase 2): already back, changed since, no longer on this PC, couldn't be read. Counted per setting.
    /// An undo outcome from before the reasons existed counts its operation once under the old wording.
    /// </summary>
    public static IReadOnlyList<string> LeftLines(IEnumerable<WindowsOpOutcome> outcomes)
    {
        var steps = outcomes.ToList();
        var lines = new List<string>();
        foreach (var why in new[] { LeftReason.Gone, LeftReason.Unreadable, LeftReason.Changed, LeftReason.AlreadyBack })
        {
            var count = steps.Sum(s => s.Left?.Count(l => l.Why == why) ?? 0);
            if (count > 0)
            {
                lines.Add(Loc.Plural($"Undo.Left.{why}", count));
            }
        }

        var older = steps.Count(s => s.Left is null && s.Status == WindowsOpStatus.RevertSkipped);
        if (older > 0)
        {
            lines.Add(Loc.Plural("Undo.LeftAsIs", older));
        }

        return lines;
    }

    /// <summary>Whether an undo outcome left something the user should know about: anything but "already as before" (or a failure, which says so itself).</summary>
    private static bool LeftSomething(WindowsOpOutcome step) =>
        step.Left is { } left ? left.Any(l => l.Why != LeftReason.AlreadyBack) : step.Status == WindowsOpStatus.RevertSkipped;

    /// <summary>
    /// Undoes a run (after the page asked) and shows how it went on the page's banner: done, partly done with what is
    /// left, or nothing to put back, naming the app settings left as they are because they changed since.
    /// </summary>
    /// <returns>The undo run, or <c>null</c> when nothing was put back.</returns>
    public static async Task<SetupRun?> UndoAndShowAsync(Services services, SetupRun run, Banner banner, Action<string?> openActivity)
    {
        SetupRun? undo;
        string? error;
        IReadOnlyList<string> changedSince;
        IReadOnlyList<WindowsOpOutcome> windows;
        var amdBefore = AmdRecords(services, run);
        try
        {
            (undo, error, changedSince, windows) = await UndoAsync(services, run);
        }
        catch (WriteBusyException e)
        {
            // 1.0 F0 (F0-03): another Mesura change holds the write lock; nothing was put back, and Undo can simply be pressed again.
            services.Log($"Undo of {run.Id} not started: {e.Message}");
            banner.Show(Tone.Warn, Loc.Get("Common.WriteBusy"), technical: e.Message);
            return null;
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Started from a banner's Undo, nothing else would show this: say it, rather than lose it.
            services.Log($"Undo of {run.Id} stopped: {e}");
            banner.Show(Tone.Danger, Loc.Get("Common.Unexpected"), technical: e.Message);
            return null;
        }

        if (undo is null)
        {
            // Product quality, Phase 2: "everything is already back, or was changed since" only when a reading showed that; a device that isn't here now, or a
            // setting that couldn't be read, is said as such (and Undo stays offered for it).
            var notRead = windows.Any(s => s.Left?.Any(l => l.Why is LeftReason.Gone or LeftReason.Unreadable) == true);
            banner.Show(notRead ? Tone.Warn : Tone.Neutral, Loc.Get(notRead ? "Undo.NothingPutBack" : "Undo.NothingLeft"),
                string.Join("\n", LeftLines(windows).Concat(changedSince.Select(app => Loc.Format("FollowUp.ConfigChangedSince", app))).Concat(StillInPlace(services, run, null))));
            return null;
        }

        // Settings left as they were for a reason other than "already as before" make a partial undo, said as such, with the reason and the count of settings.
        var leftAsIs = LeftLines(undo.WindowsSteps);
        var problems = undo.WindowsSteps.Count(s => !s.Ok) + undo.WindowsSteps.Count(s => s.Ok && LeftSomething(s))
            + undo.Config.Count(c => c.Status is ConfigImportStatus.Failed or ConfigImportStatus.SkippedAppRunning or ConfigImportStatus.ChangedSince);
        // 1.0 F3 (F3-05): an AMD undo the writer didn't confirm says which settings a new reading showed still different or couldn't confirm, from the writer's record, instead of the generic line.
        var gpuLines = AmdUndoLines(services, run, undo, amdBefore);
        var generic = gpuLines.Keys.Select(step => WindowsProblem(services, undo, step)).ToHashSet(StringComparer.Ordinal);
        var lines = FollowUps(services, undo).Select(f => f.Text).Where(t => !generic.Contains(t)).Concat(gpuLines.Values.SelectMany(l => l)).ToList();
        lines.InsertRange(0, StillInPlace(services, run, undo).Concat(leftAsIs));

        // 1.0 F2 (F2-02, policy 11 §6): the window undoes NVIDIA's variable-refresh set as a whole; when only one half could go back, what is left is said.
        foreach (var step in undo.WindowsSteps)
        {
            if (run.WindowsSteps.FirstOrDefault(s => s.OperationId == step.OperationId) is { } made && VrrSetUndo.HalfLeft(made.Changes, step.Changes) is { } halfLeft)
            {
                problems++;
                lines.Insert(0, Loc.Get(halfLeft == VrrSetUndo.Vsync ? "Undo.VrrSetVsyncLeft" : "Undo.VrrSetLimitLeft"));
            }
        }

        // 1.0 F3 (F3-04): a change that was waiting for a restart (AMD SmartAccess Memory) and was withdrawn is said as such, not as a setting someone else had changed.
        // The engine says so in the step's detail only when the change still waited at the undo (not once a restart put it in effect).
        if (undo.WindowsSteps.Any(s => s.Detail?.Contains(WindowsConfigurator.PendingRestartWithdrawn, StringComparison.Ordinal) == true))
        {
            lines.Add(Loc.Get("Undo.PendingRestartWithdrawn"));
        }

        // "The previous values are back" is said only when a reading confirmed all of them and nothing of the run is left elsewhere (UndoSummary, 2026-12-25).
        var (tone, title) = (problems > 0 ? UndoVerdict.Partial : RunUndo.Summary(services.Store, run, undo).Verdict) switch
        {
            UndoVerdict.Done => (Tone.Ok, "Undo.Done"),
            UndoVerdict.AfterRestart => (Tone.Info, "Undo.DoneAfterRestart"),
            UndoVerdict.OtherEntries => (Tone.Warn, "Undo.DoneThisEntry"),
            _ => (Tone.Warn, "Undo.Partial"),
        };
        banner.Show(tone, Loc.Get(title),
            string.Join("\n", lines.Append(error ?? "").Where(t => t.Length > 0)),
            details: () => openActivity(undo.Id), technical: TechnicalLines(undo));
        return undo;
    }

    /// <summary>What an undo of this run can't have put back, in the user's words: changes that are in other entries of the same run, and settings the run has no earlier value for.</summary>
    internal static IEnumerable<string> StillInPlace(Services services, SetupRun run, SetupRun? undo)
    {
        var summary = RunUndo.Summary(services.Store, run, undo);
        if (RunUndo.Unrecorded(services.Store, run))
        {
            yield return Loc.Get("Undo.Unrecorded");
        }

        if (summary.OtherEntries > 0)
        {
            yield return Loc.Plural("Undo.OtherEntries", summary.OtherEntries);
        }

        if (summary.NoPreviousValue.Count > 0)
        {
            yield return NoPreviousValue(services, summary.NoPreviousValue);
        }
    }

    internal static string NoPreviousValue(Services services, IReadOnlyList<WindowsOpOutcome> steps) =>
        Loc.Plural("Undo.NoPreviousValue", steps.Count, Names([.. steps.Select(s => StepName(services, s))]));

    /// <summary>The AMD writer records a run's GPU changes name, as their files read now (before an undo), by id; NVIDIA changes and unreadable files are left out.</summary>
    private static Dictionary<string, string?> AmdRecords(Services services, SetupRun run)
    {
        var records = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var id in run.WindowsSteps.SelectMany(s => s.Changes).Where(c => c.Kind == ChangeKind.GpuFeature).Select(c => c.Path))
        {
            if (id is not null && GpuChangeId.IsValid(id) && !Mesura.Core.GpuControl.RecoverySettlement.IsNvidia(id))
            {
                try
                {
                    records[id] = services.Store.ReadGpuChange(id);
                }
                catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
                {
                    records[id] = null;
                }
            }
        }

        return records;
    }

    /// <summary>
    /// 1.0 F3 (F3-05): for each undo step that failed on an AMD change, the lines that say what the writer's new reading left unconfirmed (still different, or not read), named in the user's
    /// language from the writer's record. A record this undo didn't rewrite (the writer stopped before its read-back) says only that the undo wasn't confirmed. Never a success.
    /// </summary>
    private static Dictionary<WindowsOpOutcome, List<string>> AmdUndoLines(Services services, SetupRun run, SetupRun undo, Dictionary<string, string?> before)
    {
        var result = new Dictionary<WindowsOpOutcome, List<string>>();
        foreach (var step in undo.WindowsSteps.Where(s => s.Status == WindowsOpStatus.Failed && !WriteLease.IsBusy(s.Detail)))
        {
            var made = run.WindowsSteps.FirstOrDefault(s => s.OperationId == step.OperationId);
            var ids = made?.Changes.Where(c => c.Kind == ChangeKind.GpuFeature && c.Path is not null && before.ContainsKey(c.Path)).Select(c => c.Path!).ToList() ?? [];
            if (ids.Count == 0)
            {
                continue;
            }

            var name = StepName(services, step);
            var lines = new List<string>();
            foreach (var id in ids.Where(id => step.Changes.All(c => c.Path != id)))   // a change in the undo's own list went back
            {
                string? now;
                try
                {
                    now = services.Store.ReadGpuChange(id);
                }
                catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
                {
                    now = null;
                }

                var record = now is not null && now != before[id] ? Mesura.Core.GpuControl.GpuChangeRecord.FromJson(now) : null;
                var gaps = record is null ? [] : Mesura.Core.GpuControl.GpuUndoGaps.Of(record);
                var differs = gaps.Where(g => g.Kind == Mesura.Core.GpuControl.GpuUndoGapKind.Differs).Select(g => Member(g.Member)).ToList();
                var unread = gaps.Where(g => g.Kind == Mesura.Core.GpuControl.GpuUndoGapKind.Unread).Select(g => Member(g.Member)).ToList();
                if (differs.Count > 0)
                {
                    lines.Add(Loc.Format("Undo.GpuLeft", name, Names(differs)));
                }

                if (unread.Count > 0)
                {
                    lines.Add(Loc.Format("Undo.GpuUnread", name, Names(unread)));
                }

                if (differs.Count == 0 && unread.Count == 0)
                {
                    lines.Add(Loc.Format("Undo.GpuNotConfirmed", name));
                }
            }

            if (lines.Count > 0)
            {
                result[step] = lines;
            }
        }

        return result;
    }

    /// <summary>A member of an AMD setting group in the user's language (<see cref="Mesura.Core.GpuControl.GpuUndoGaps"/>' names); an unknown name is shown as it is.</summary>
    private static string Member(string member)
    {
        var key = $"Gpu.Member.{member}";
        var text = Loc.Get(key);
        return text == key ? member : text;
    }

    /// <summary>
    /// Imports a configuration bundle for some apps, or previews it (<paramref name="apply"/> false), and records an
    /// applied import.
    /// </summary>
    public static async Task<(SetupRun? Run, IReadOnlyList<ConfigImportOutcome> Outcomes, string? RecordError)> ImportAsync(
        Services services, ConfigBundleFile bundle, IReadOnlyList<ConfigPortDefinition> ports, bool apply)
    {
        using var change = apply ? services.BeginChange() : null;
        var started = DateTimeOffset.UtcNow;
        var id = services.Store.NewRunId(started, "config-import");
        var outcomes = await Task.Run(() => ConfigService.Import(bundle, ports, apply ? services.Store : null, apply ? id : null));
        if (!apply)
        {
            return (null, outcomes, null);
        }

        var recorded = outcomes.Any(o => o.Written.Count > 0 || o.Status != ConfigImportStatus.Unchanged);
        var run = SetupRun.Create(id, "config-import", null, SetupRun.Stamp(started), SetupRun.Stamp(DateTimeOffset.UtcNow), [], outcomes);
        var error = recorded ? Dialogs.TryRecord(services, run) : null;
        foreach (var o in outcomes)
        {
            services.Log($"Settings import: {o.AppName}: {o.Status}, {o.Applied.Count} setting(s), {o.Written.Count} file(s) written. {o.Detail}");
        }

        return (recorded ? run : null, outcomes, error);
    }

    /// <summary>The name of a Windows step in the user's language (the record keeps the English name).</summary>
    public static string StepName(Services services, WindowsOpOutcome step) =>
        // 1.0 F0: a held-back graphics operation (switch off now) is named in the user's language too, from the built-in catalog's declaration, not by the run's English record.
        (services.WindowsCatalog.Catalog?.ById(step.OperationId) ?? WindowsCatalog.WithheldById(step.OperationId)) is { } op ? Loc.Name(op) : step.Name;

    public static string AppName(Services services, string id) =>
        services.Apps.Catalog?.ById(id)?.Name ?? VcRuntimes.ById(id)?.Package.Name ?? id;

    /// <summary>A setup step's name in the user's language.</summary>
    public static string SetupStepName(StepKind kind) => Loc.Get($"Setup.Step.{kind}");

    /// <summary>
    /// One line for a setup step in a run: its name and how it ended, with the driver version or the NVIDIA profile (and
    /// whether it was fitted to this PC) when there is one.
    /// </summary>
    public static string SetupStepLine(SetupStepOutcome step)
    {
        ArgumentNullException.ThrowIfNull(step);
        var state = Loc.Get($"Setup.State.{step.State}");
        return step switch
        {
            { Kind: StepKind.NvidiaDriver, State: StepState.Done, Value: { Length: > 0 } version } => $"{SetupStepName(step.Kind)} · {state} · {version}",
            // 2026-12-12: a backup that wasn't kept, or wasn't put back, where only administrators can change it says why in the user's language.
            { Kind: StepKind.NvidiaBackup or StepKind.NvidiaRestore, State: StepState.Failed, Value: { } code } when NvidiaBackupCodes.Contains(code) =>
                $"{SetupStepName(step.Kind)} · {state} · {Loc.Get($"Activity.NvidiaBackup.{code}")}",
            { Kind: StepKind.NvidiaProfile, Value: { } id } when Mesura.Core.Nvidia.NvidiaProfiles.ById(id) is { } profile =>
                $"{SetupStepName(step.Kind)} · {state} · {profile.Name}" + (step.Adjustments is { Count: > 0 } ? " · " + Loc.Get("Activity.ProfileFitted") : ""),
            _ => $"{SetupStepName(step.Kind)} · {state}",
        };
    }

    private static readonly string[] NvidiaBackupCodes =
    [
        Mesura.Setup.Windows.Workflow.SetupWorkflowRunner.BackupNotProtected, Mesura.Setup.Windows.Workflow.SetupWorkflowRunner.RestoreNotVerified,
        Mesura.Setup.Windows.Workflow.SetupWorkflowRunner.RestoreLegacy, Mesura.Setup.Windows.Workflow.SetupWorkflowRunner.RestoreNotElevated,
    ];

    /// <summary>The settings of an NVIDIA profile import that were changed to fit this PC, one line each.</summary>
    public static IEnumerable<string> AdjustmentLines(SetupStepOutcome step) =>
        (step.Adjustments ?? []).Select(a => Loc.Format("Activity.ProfileAdjustment", a.Setting, a.OriginalShort, a.Imported ?? Loc.Get("Activity.ProfileLeftOut")));

    /// <summary>The word for a setup step's state, as the pills colour it.</summary>
    public static string SetupStateWord(StepState state) => state switch
    {
        StepState.Done => "done",
        StepState.Skipped => "n/a",
        StepState.Failed => "failed",
        StepState.Waiting => "waiting",
        StepState.Partial => "partial",
        StepState.Stopped => "stopped",
        _ => "neutral",
    };

    /// <summary>What is left after a run, in the user's language (the same items as <see cref="RunFollowUp"/>).</summary>
    public static IReadOnlyList<(string Tone, string Text)> FollowUps(Services services, SetupRun run)
    {
        var items = new List<(string, string)>();
        if (run.WindowsSteps.Any(s => WriteLease.IsBusy(s.Detail)))
        {
            // 1.0 F0 (F0-03): refused because another Mesura change (the command line, or another window) held the write lock; nothing was changed.
            items.Add((Tone.Warn, Loc.Get("Common.WriteBusy")));
        }

        var updating = run.Operation == "apps-update";
        var removing = run.Operation == "apps-uninstall";
        foreach (var app in run.Apps)
        {
            var name = AppName(services, app.AppId);
            switch (app.Status)
            {
                case InstallStatus.Failed when updating:
                    // The service's own sentence (English, ours) marks an installer that exited cleanly and left the old version behind.
                    items.Add((Tone.Danger, app.Detail.StartsWith("winget finished without an error", StringComparison.Ordinal)
                        ? Loc.Format("FollowUp.UpdateNotTaken", name)
                        : Loc.Format("FollowUp.UpdateFailed", name, WingetReason(app.Detail))));
                    break;
                case InstallStatus.Failed when removing:
                    items.Add((Tone.Danger, app.Detail.StartsWith("winget finished without an error", StringComparison.Ordinal) ? Loc.Format("FollowUp.UninstallNotTaken", name)
                        : app.Detail.Contains("administrator", StringComparison.Ordinal) ? Loc.Format(Loc.AdminKey("FollowUp.UninstallNeedsAdmin"), name)
                        : Loc.Format("FollowUp.UninstallFailed", name, WingetReason(app.Detail))));
                    break;
                case InstallStatus.Failed:
                    items.Add((Tone.Danger, Loc.Format("FollowUp.InstallFailed", name, WingetReason(app.Detail))));
                    break;
                case InstallStatus.WingetUnavailable:
                    items.Add((Tone.Warn, Loc.Format("FollowUp.NoWinget", name)));
                    break;
                case InstallStatus.Cancelled:
                    items.Add((Tone.Warn, Loc.Format(updating ? "FollowUp.UpdateCancelled" : removing ? "FollowUp.UninstallCancelled" : "FollowUp.Cancelled", name)));
                    break;
                case InstallStatus.SucceededRebootRequired:
                    items.Add((Tone.Info, Loc.Format(updating ? "FollowUp.RestartToFinishUpdate" : removing ? "FollowUp.RestartToFinishUninstall" : "FollowUp.RestartToFinish", name)));
                    break;
                case InstallStatus.Blocked:
                    // D-106: not started here on purpose (the installer refuses the administrator token every program gets here); the user installs it by hand.
                    items.Add((Tone.Warn, Loc.Format("Apps.ElevatedEverywhere", name)));
                    break;
                case InstallStatus.Manual:
                    // S-09: a run that leaves an app to install by hand waits on the user, so the list says which.
                    items.Add((Tone.Info, Loc.Format("Profiles.ByHand", name)));
                    break;
                case InstallStatus.NotConfirmed:
                    // Product quality, Phase 1 (MQ-05): winget's exit code alone is not an install.
                    items.Add((Tone.Warn, Loc.Format(updating ? "FollowUp.UpdateNotConfirmed" : removing ? "FollowUp.UninstallNotConfirmed" : "FollowUp.InstallNotConfirmed", name)));
                    break;
            }
        }

        foreach (var config in run.Config)
        {
            switch (config.Status)
            {
                case ConfigImportStatus.SkippedAppRunning:
                    items.Add((Tone.Warn, Loc.Format(ConfigWords.FollowUp(run, config)!, config.AppName)));
                    break;
                case ConfigImportStatus.Failed:
                    items.Add((Tone.Danger, Loc.Format(ConfigWords.FollowUp(run, config)!, config.AppName)));
                    break;
                case ConfigImportStatus.ChangedSince:
                    items.Add((Tone.Info, Loc.Format("FollowUp.ConfigChangedSince", config.AppName)));
                    break;
            }

            if (config.DestinationMissing.Count > 0)
            {
                items.Add((Tone.Warn, Loc.Format("FollowUp.StartAppOnce", config.AppName)));
            }

            if (config.WaitingOnScope.Count > 0)
            {
                items.Add((Tone.Warn, Loc.Format("FollowUp.SignInOnce", config.AppName)));
            }
        }

        var elevation = run.WindowsSteps.Where(w => w.Status == WindowsOpStatus.NeedsElevation).ToList();
        if (elevation.Count > 0)
        {
            items.Add((Tone.Warn, Loc.Plural(Loc.AdminKey("FollowUp.NeedsAdmin"), elevation.Count)));
        }

        foreach (var step in run.WindowsSteps.Where(w => w.Status is WindowsOpStatus.Failed or WindowsOpStatus.Blocked or WindowsOpStatus.Unknown))
        {
            items.Add((Tone.Danger, WindowsProblem(services, run, step)));
        }

        foreach (var step in run.SetupSteps)
        {
            switch (step.State)
            {
                case StepState.Failed:
                    items.Add((Tone.Danger, Loc.Format("FollowUp.SetupStepFailed", SetupStepName(step.Kind))));
                    break;
                case StepState.Waiting or StepState.Pending:
                    items.Add((Tone.Warn, Loc.Format("FollowUp.SetupUnfinished", SetupStepName(step.Kind))));
                    break;
                case StepState.Stopped:
                    items.Add((Tone.Neutral, Loc.Format("FollowUp.SetupStopped", SetupStepName(step.Kind))));
                    break;
                case StepState.Partial:
                    items.Add((Tone.Warn, Loc.Format("FollowUp.SetupStepPartial", SetupStepName(step.Kind))));
                    break;
            }
        }

        if (run.Stopped == true)
        {
            items.Add((Tone.Warn, Loc.Get("FollowUp.RunStopped")));
        }

        var applied = run.WindowsSteps.Where(w => w.Status is WindowsOpStatus.Applied or WindowsOpStatus.Reverted).ToList();
        foreach (var (activation, key) in new[] { (Activation.Reboot, "FollowUp.Restart"), (Activation.SignOut, "FollowUp.SignOut"), (Activation.ExplorerRestart, "FollowUp.Explorer") })
        {
            var these = applied.Where(w => w.Activation == activation).Select(w => StepName(services, w)).ToList();
            if (these.Count > 0)
            {
                items.Add((Tone.Info, Loc.Format(key, Names(these))));
            }
        }

        return items;
    }

    /// <summary>Whether a run is an undo (its Windows steps put settings back rather than change them).</summary>
    public static bool IsUndo(SetupRun run) => run.Operation is "undo" or "windows-revert";

    /// <summary>
    /// A failed, blocked or unconfirmed Windows step in the user's language (product quality, Phase 1, MQ-06/MQ-07): an undo says what wasn't put back; an apply
    /// says why it wasn't applied when the record knows (<see cref="WindowsOpOutcome.Failure"/>), and that changes it couldn't put back stay for Undo.
    /// </summary>
    public static string WindowsProblem(Services services, SetupRun run, WindowsOpOutcome step)
    {
        var name = StepName(services, step);
        if (IsUndo(run))
        {
            return step.Status switch
            {
                WindowsOpStatus.Failed => Loc.Format("FollowUp.UndoStepFailed", name),
                WindowsOpStatus.Unknown => Loc.Format("FollowUp.UndoStepUnknown", name),
                _ => Loc.Format($"FollowUp.Step{step.Status}", name),
            };
        }

        if (step.Status != WindowsOpStatus.Failed)
        {
            return Loc.Format($"FollowUp.Step{step.Status}", name);
        }

        if (step.Changes.Count > 0)
        {
            return Loc.Plural("FollowUp.StepFailedStuck", step.Changes.Count, name);
        }

        var key = $"FollowUp.StepFailed.{step.Failure}";
        return step.Failure is { Length: > 0 } && Loc.Get(key) != key ? Loc.Format(key, name) : Loc.Format("FollowUp.StepFailed", name);
    }

    /// <summary>
    /// The raw messages behind a run's problems (winget, file and Windows errors, in English), one line each, for the
    /// "Technical details" disclosure; empty when nothing failed.
    /// </summary>
    public static string TechnicalLines(SetupRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var lines = new List<string>();
        lines.AddRange(run.Apps.Where(a => a.Status is InstallStatus.Failed or InstallStatus.WingetUnavailable or InstallStatus.Cancelled or InstallStatus.NotConfirmed or InstallStatus.Blocked && a.Detail.Length > 0)
            .Select(a => $"{a.AppId}: {a.Detail}"));
        lines.AddRange(run.Config.Where(c => (c.Status is ConfigImportStatus.Failed or ConfigImportStatus.ChangedSince || c.NotConfirmed) && c.Detail.Length > 0)
            .Select(c => $"{c.PortId}: {c.Detail}"));
        lines.AddRange(run.WindowsSteps.Where(w => !w.Ok || w.Status == WindowsOpStatus.RevertSkipped).Select(w => $"{w.OperationId}: {w.Status} — {w.Detail}"));
        lines.AddRange(run.SetupSteps.Where(s => s.State is StepState.Failed or StepState.Partial && s.Detail.Length > 0).Select(s => $"{s.Kind}: {s.Detail}"));
        return string.Join("\n", lines);
    }

    /// <summary>The technical lines of a run plus, when no restore point was made, Windows' own message about it.</summary>
    public static string Technical(Services services, SetupRun run)
    {
        var lines = TechnicalLines(run);
        return services.RestoreTechnical.Length == 0 ? lines : (lines.Length == 0 ? "" : lines + "\n") + "restore point: " + services.RestoreTechnical;
    }

    /// <summary>
    /// A failed install's reason in the user's language, from the winget exit code in its detail (the code stays in the
    /// technical details); a code Mesura doesn't know reads as a winget error.
    /// </summary>
    public static string WingetReason(string detail)
    {
        // Product quality MQ-03: refused before starting because the installer would get an administrator token here; says why, not only the code.
        if ((detail ?? "").Contains(AppInstallService.ElevatedEverywhere, StringComparison.Ordinal))
        {
            return Loc.Get("Winget.ElevatedEverywhere");
        }

        var match = System.Text.RegularExpressions.Regex.Match(detail ?? "", @"0x(8A15[0-9A-F]{4})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (match.Success)
        {
            var key = $"Winget.{match.Groups[1].Value.ToUpperInvariant()}";
            var text = Loc.Get(key);
            if (text != key)
            {
                return text;
            }
        }

        // Product quality Phase 1 (MQ-09): a download that failed on the web says so (an HTTP status from the installer's address, or no connection); the hex code stays in
        // the technical details.
        var http = System.Text.RegularExpressions.Regex.Match(detail ?? "", @"0x8019([0-9A-F]{4})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (http.Success)
        {
            var status = int.Parse(http.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return status is 404 or 410 ? Loc.Get("Winget.Http404") : Loc.Format("Winget.Http", status.ToString(CultureInfo.InvariantCulture));
        }

        if (System.Text.RegularExpressions.Regex.IsMatch(detail ?? "", @"0x80072EE7|0x80072EFD", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            return Loc.Get("Winget.8A150107");
        }

        return Loc.Get("Winget.Other");
    }

    /// <summary>
    /// A recorded UTC time in the user's words: "Today, 15:51", "Yesterday, 09:02", or the date and time; with
    /// <paramref name="dateOnly"/> just the date. Text that isn't a time is returned as it is.
    /// </summary>
    public static string When(string utc, bool dateOnly = false)
    {
        if (!DateTimeOffset.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
        {
            return utc;
        }

        var local = parsed.ToLocalTime();
        var culture = Loc.Instance.Culture;
        if (dateOnly)
        {
            return local.ToString("d MMM yyyy", culture);
        }

        var time = local.ToString("t", culture);
        return local.Date == DateTime.Today ? Loc.Format("Activity.Today", time)
            : local.Date == DateTime.Today.AddDays(-1) ? Loc.Format("Activity.Yesterday", time)
            : local.ToString("d MMM yyyy, ", culture) + time;
    }

    /// <summary>Up to three names, then "and N more".</summary>
    public static string Names(IReadOnlyList<string> names) =>
        names.Count <= 3 ? string.Join(", ", names) : Loc.Format("Common.AndMore", string.Join(", ", names.Take(2)), names.Count - 2);

    /// <summary>The app settings an import changed, by their names in the user's language.</summary>
    public static IReadOnlyList<string> SettingNames(ConfigImportOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        var port = ConfigCatalog.ById(outcome.PortId);
        return [.. outcome.Applied.Select(id => port?.Settings.FirstOrDefault(s => s.Id == id) is { } setting ? Loc.Setting(setting) : id)];
    }

    /// <summary>One line for an app's settings in a run: what changed (by name), what waits, or what went wrong.</summary>
    public static string ConfigLine(SetupRun run, ConfigImportOutcome c)
    {
        ArgumentNullException.ThrowIfNull(c);
        return c switch
        {
            { Status: ConfigImportStatus.Failed or ConfigImportStatus.SkippedAppRunning } => $"{c.AppName} · {Loc.Get(ConfigWords.Line(run, c))}",
            { Status: ConfigImportStatus.ChangedSince, Written.Count: > 0 } => $"{c.AppName} · {Loc.Get("Activity.ConfigPartlyRestored")}",
            { Status: ConfigImportStatus.ChangedSince } => $"{c.AppName} · {Loc.Get("Activity.ConfigChangedSince")}",
            { Status: ConfigImportStatus.Unchanged, DestinationMissing.Count: > 0 } => $"{c.AppName} · {Loc.Get("Activity.ConfigNotYet")}",
            { Status: ConfigImportStatus.Unchanged } => $"{c.AppName} · {Loc.Get("Activity.ConfigAlready")}",
            { Applied.Count: > 0 } => $"{c.AppName} · {Loc.Plural("Activity.ConfigChanged", c.Applied.Count, Names(SettingNames(c)))}",
            _ => $"{c.AppName} · {Loc.Plural("Activity.ConfigWritten", c.Written.Count)}",
        };
    }

    /// <summary>
    /// What a run that went well still needs from the user to take effect, as an <c>Activity.Status.*</c> key
    /// (Restart, SignOut, Explorer), or <c>null</c> when nothing does. Once Windows has restarted since the run nothing
    /// is left (a restart also signs out and restarts Explorer); a sign-out alone isn't detected, so that reminder stays
    /// until the next restart. Windows' fast startup isn't a restart: the reminder stays until a real one.
    /// </summary>
    public static string? FinishKey(SetupRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var booted = DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);
        if (DateTimeOffset.TryParse(run.FinishedUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var finished) && finished < booted)
        {
            return null;
        }

        var applied = run.WindowsSteps.Where(w => w.Status is WindowsOpStatus.Applied or WindowsOpStatus.Reverted).ToList();
        return applied.Any(w => w.Activation == Activation.Reboot) || run.Apps.Any(a => a.Status == InstallStatus.SucceededRebootRequired) ? "Activity.Status.Restart"
            : applied.Any(w => w.Activation == Activation.SignOut) ? "Activity.Status.SignOut"
            : applied.Any(w => w.Activation == Activation.ExplorerRestart) ? "Activity.Status.Explorer"
            : null;
    }
}
