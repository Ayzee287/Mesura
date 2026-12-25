using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using Mesura.Core.Apps;
using Mesura.Core.Setup;
using Mesura.Core.Windows;

namespace Mesura.App;

/// <summary>One recorded run on Activity, in plain words: what changed, when, how it went, and whether it can be undone.</summary>
public sealed class ActivityItem : Observable
{
    private readonly Services _services;
    private readonly IReadOnlyList<SetupRun> _history;
    private bool _expanded;

    /// <param name="history">The recorded runs: an interrupted setup has more than one, and only together they say what has no value from before.</param>
    public ActivityItem(Services services, SetupRun run, AsyncCommand undo, SetupRun? putBackBy = null, IReadOnlyList<SetupRun>? history = null)
    {
        _services = services;
        _history = history ?? [];
        Run = run;
        Undo = undo;
        PutBackBy = putBackBy;
        CheckNow = new AsyncCommand(CheckNowAsync, () => !_checking, e =>
        {
            _checking = false;
            _services.Log($"Activity: the current state of {Run.Id} couldn't be read: {e.Message}");
            _drift = [new StepLine(Tone.Muted, Loc.Get("Drift.Failed"), e.Message)];
            Raise(nameof(DriftLines));
            Raise(nameof(HasDrift));
        });
    }

    private bool _checking;
    private IReadOnlyList<StepLine> _drift = [];

    /// <summary>
    /// 1.0 F0 (F0-01): whether the run changed GPU settings or Windows graphics tokens whose current state can be compared with what Mesura set (an undo run has none).
    /// </summary>
    public bool CanCheckNow => ChangeDriftModel.HasDriftableChanges(Run);

    /// <summary>Reads where each of those changes stands now, on request (it may start the command line that reads the drivers). It only reads; nothing is changed, whatever it finds.</summary>
    public AsyncCommand CheckNow { get; }

    /// <summary>What <see cref="CheckNow"/> found, one line per change, in the user's language; empty until it ran.</summary>
    public IReadOnlyList<StepLine> DriftLines => _drift;

    public bool HasDrift => _drift.Count > 0;

    private async Task CheckNowAsync()
    {
        _checking = true;
        CheckNow.RaiseCanExecuteChanged();
        try
        {
            var reader = _services.Reader;
            var catalog = _services.WindowsCatalog.Catalog;
            var drifts = await Task.Run(() => ChangeDriftModel.ForRun(Run, reader.ForEvaluationPass(), catalog));
            _drift = [.. drifts.Select(DriftLine).Append(new StepLine(Tone.Muted, Loc.Get("Drift.Note")))];
            foreach (var drift in drifts)
            {
                _services.Log($"Activity, {Run.Id}: {drift.State}: {drift.English}");
            }
        }
        finally
        {
            _checking = false;
            CheckNow.RaiseCanExecuteChanged();
        }

        Raise(nameof(DriftLines));
        Raise(nameof(HasDrift));
    }

    private StepLine DriftLine(ChangeDrift drift)
    {
        var step = Run.WindowsSteps.FirstOrDefault(s => s.OperationId.Equals(drift.OperationId, StringComparison.OrdinalIgnoreCase));
        var name = step is null ? drift.Change.Target : RunActions.StepName(_services, step);
        var conditions = string.Join(", ", drift.Broken.Select(c => Loc.Get($"Drift.Condition.{c.Code}")));
        // 1.0 F0: the same mapping the command line's line comes from (ChangeDriftWords), so both name the same state; a cause only where the driver evidence gives one.
        var (key, args) = ChangeDriftWords.State(drift);
        var text = drift.State == DriftState.ConditionsChanged ? Loc.Format(key, conditions)
            : args.Count > 0 ? Loc.Format(key, [.. args])
            : Loc.Get(key);
        if (drift.Unread.Any() && drift.State is DriftState.AsSet or DriftState.ConditionsChanged)
        {
            text += Loc.Get("Drift.ConditionsUnread");
        }

        if (ChangeDriftWords.Driver(drift) is { } driver)
        {
            text += driver.Args.Count > 0 ? Loc.Format(driver.Key, [.. driver.Args]) : Loc.Get(driver.Key);
        }

        var tone = drift.State switch
        {
            DriftState.AsSet => Tone.Ok,
            DriftState.Unreadable or DriftState.Unknown or DriftState.PendingRestart => Tone.Muted,
            _ => Tone.Warn,
        };
        return new StepLine(tone, $"{name} · {text}", drift.English);
    }

    public SetupRun Run { get; }

    public AsyncCommand Undo { get; }

    public string Id => Run.Id;

    public bool Expanded
    {
        get => _expanded;
        set => Set(ref _expanded, value);
    }

    /// <summary>
    /// The app a run was about, when it was about one (an install of one app, one app's settings set up or restored), so
    /// Activity shows that app's icon instead of the run's glyph; <c>null</c> otherwise.
    /// </summary>
    public string? AppId =>
        Run.Operation is "config-import" or "config-restore" && Run.Config.Select(c => c.PortId).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1 ? Run.Config[0].PortId
        : Run.Operation is "apps-install" or "apps-update" or "apps-uninstall" && Run.Apps.Count == 1 ? Run.Apps[0].AppId
        : null;

    public string AppLabel => AppId is { } id ? RunActions.AppName(_services, id) : "";

    public bool HasApp => AppId is not null;

    public string Glyph => Application.Current?.TryFindResource(Run.Operation switch
    {
        "apps-install" => "IconDownload",
        "apps-update" => "IconUpdate",
        "apps-uninstall" => "IconDebloat",
        "config-import" or "config-restore" => "IconConfigurations",
        "windows-revert" or "undo" => "IconUndo",
        "profile" => "IconProfiles",
        "setup" => "IconResume",
        _ => "IconOptimize",
    }) as string ?? "";

    /// <summary>What assistive technology reads for this item: its display name, never the type name.</summary>
    public override string ToString() => Title;

    public string Title
    {
        get
        {
            // 1.0 F3 (F3-05 corrective): a Windows apply or undo, finished or interrupted, is titled by what its record actually kept (RunTitle, from the kinds of the recorded
            // changes): a graphics driver setting (AMD or NVIDIA) is never called a Windows setting, and a record of Windows settings only keeps its title from before.
            if (RunTitle.For(Run) is { } title)
            {
                return title.Count is { } count ? WithSubject(Loc.Plural(title.Key, count)) : Loc.Get(title.Key);
            }

            var apps = Run.Apps.Count(a => a.Status is InstallStatus.Succeeded or InstallStatus.SucceededRebootRequired);
            var configured = string.Join(", ", Run.Config.Select(c => c.AppName));
            return Run.Operation switch
            {
                "apps-install" => Loc.Plural("Activity.AppsInstalled", apps) + (ConfigWords.AnyConfirmed(Run) ? " · " + Loc.Get("Activity.AndSetUp") : ""),
                "apps-update" => Loc.Plural("Activity.AppsUpdated", apps),
                "apps-uninstall" => Loc.Plural("Activity.AppsUninstalled", Run.Apps.Count(a => a.Status is InstallStatus.Succeeded or InstallStatus.SucceededRebootRequired)),
                "config-import" or "config-restore" => Loc.Format(ConfigWords.Title(Run), configured),
                "undo" => Loc.Get("Activity.Undo"),
                "profile" => Loc.Format("Activity.Profile", Run.ProfileName ?? ""),
                "setup" => Loc.Format("Activity.Setup", SetupSummary()),
                var other => other,
            };
        }
    }

    /// <summary>
    /// A run that was about exactly one Windows setting names it, so a list of such runs doesn't read as the same line
    /// repeated ("Changed 1 Windows setting" three times); with several settings the count stays and the details list them.
    /// </summary>
    private string WithSubject(string phrase) =>
        Run.WindowsSteps.Count == 1 ? $"{phrase}: {RunActions.StepName(_services, Run.WindowsSteps[0])}" : phrase;

    /// <summary>What a setup did, in a few words: settings applied, apps and runtimes installed, the NVIDIA steps.</summary>
    private string SetupSummary()
    {
        var parts = new List<string>();
        var applied = Run.WindowsSteps.Count(s => s.Status == WindowsOpStatus.Applied);
        if (applied > 0)
        {
            parts.Add(Loc.Plural("Activity.SetupSettings", applied));
        }

        var installed = Run.Apps.Count(a => a.Status is InstallStatus.Succeeded or InstallStatus.SucceededRebootRequired);
        if (installed > 0)
        {
            parts.Add(Loc.Plural("Activity.SetupInstalls", installed));
        }

        if (Run.SetupSteps.Any(s => s.Kind == StepKind.NvidiaDriver && s.State == StepState.Done))
        {
            parts.Add(Loc.Get("Setup.Step.NvidiaDriver"));
        }

        return parts.Count > 0 ? string.Join(", ", parts) : Loc.Get("Activity.SetupNothing");
    }

    public string When => RunActions.When(Run.StartedUtc);

    public RunStatus Status => RunFollowUp.Status(Run);

    /// <summary>How it went, in a word or two; a run that went well but takes effect only after a restart or a sign-out says so.</summary>
    public string StatusText => Run.WasInterrupted ? Loc.Get("Activity.Status.Interrupted")
        : Status == RunStatus.Succeeded && RunActions.FinishKey(Run) is { } finish
        ? Loc.Get(finish)
        : Loc.Get($"Activity.Status.{Status}");

    public string StatusTone => Run.WasInterrupted ? Tone.Warn : Status switch
    {
        RunStatus.Succeeded => RunActions.FinishKey(Run) is null ? Tone.Ok : Tone.Info,
        RunStatus.Incomplete => Tone.Warn,
        RunStatus.Stopped => Tone.Muted,
        _ => Tone.Danger,
    };

    /// <summary>When it ran, and whether it can be undone.</summary>
    public string Subtitle => UndoText.Length > 0 ? $"{When} · {UndoText}" : When;

    /// <summary>
    /// The later undo that put this run back completely (product quality, Phase 2, MQ-16), or <c>null</c>. Then nothing of the run is left for Undo, so it isn't
    /// offered and the run says when it was put back.
    /// </summary>
    public SetupRun? PutBackBy { get; }

    public bool CanUndo => PutBackBy is null && RunActions.CanUndo(Run);

    /// <summary>What Undo would and wouldn't put back, in a few words; a run a later undo put back says so.</summary>
    public string UndoText => PutBackBy is { } undo ? Loc.Format(UndoSummary.FinishesAtRestart(undo) ? "Activity.PutBackRestart" : "Activity.PutBack", RunActions.When(undo.StartedUtc))
        : CanUndo
        ? Run.Apps.Count > 0 ? Loc.Get("Activity.UndoPartly") : Loc.Get("Activity.UndoFull")
        : Run.Apps.Count > 0 ? Loc.Get("Activity.UndoApps") : "";

    /// <summary>Each step in the user's language.</summary>
    public IReadOnlyList<StepLine> Lines
    {
        get
        {
            var lines = new List<StepLine>();
            if (PutBackBy is { } by && UndoSummary.Of(Run, by, _history).NoPreviousValue is { Count: > 0 } none)
            {
                lines.Add(new StepLine(Tone.Warn, RunActions.NoPreviousValue(_services, none)));
            }

            if (Run.WasInterrupted)
            {
                // 1.0 F3 (F3-05 corrective): "found in place" and "still holds the value the run wrote" are said only of ordinary changes; a change left for undo (an AMD Anti-Lag or
                // frame-rate-target write the crash interrupted, its switch reading as before) is said apart: unfinished, switch as before, Undo offered, the group not called restored.
                var kept = InterruptedChanges.Of(Run);
                if (kept.Kept > 0)
                {
                    lines.Add(new StepLine(Tone.Warn, Loc.Get(kept.Shape switch
                    {
                        InterruptedShape.LeftForUndoOnly => "Activity.InterruptedLeftOnlyLine",
                        InterruptedShape.Mixed => "Activity.InterruptedMixedLine",
                        _ => "Activity.InterruptedLine",
                    })));
                }

                if (Run.Config.Any(c => c.Written.Count > 0))
                {
                    lines.Add(new StepLine(Tone.Warn, Loc.Get("Activity.InterruptedConfigLine")));
                }

                var left = Run.WindowsSteps.Where(s => s.Changes.Any(c => c.LeftForUndo)).Select(s => RunActions.StepName(_services, s)).ToList();
                if (left.Count > 0)
                {
                    lines.Add(new StepLine(Tone.Warn, Loc.Format("Activity.LeftForUndoLine", RunActions.Names(left))));
                }
            }

            lines.AddRange(Run.Apps.Select(a => new StepLine(Tone.Of(StepWords.Install(a.Status)),
                $"{RunActions.AppName(_services, a.AppId)} · {Loc.Get($"{Run.Operation switch { "apps-update" => "Update", "apps-uninstall" => "Uninstall", _ => "Install" }}.{a.Status}")}",
                a.Status is InstallStatus.Failed or InstallStatus.WingetUnavailable or InstallStatus.NotConfirmed or InstallStatus.Blocked ? a.Detail : null, a.AppId, RunActions.AppName(_services, a.AppId))));
            lines.AddRange(Run.Config.Select(c => new StepLine(Tone.Of(StepWords.Config(c)), RunActions.ConfigLine(Run, c),
                c.Status is ConfigImportStatus.Failed or ConfigImportStatus.ChangedSince || c.NotConfirmed ? c.Detail : null, c.PortId, c.AppName)));
            lines.AddRange(Run.WindowsSteps.Select(w => Run.WasInterrupted && InterruptedChanges.Unfinished(w)
                ? new StepLine(Tone.Warn, $"{RunActions.StepName(_services, w)} · {Loc.Get("Step.LeftForUndo")}", w.Detail)   // never "applied" (F3-05 corrective)
                : new StepLine(Tone.Of(StepWords.Windows(w.Status)), $"{RunActions.StepName(_services, w)} · {Loc.Get($"Step.{w.Status}")}", w.Ok ? null : w.Detail)));
            lines.AddRange(Run.SetupSteps.SelectMany(s => RunActions.AdjustmentLines(s).Select(a => new StepLine(Tone.Info, a))
                .Prepend(new StepLine(Tone.Of(RunActions.SetupStateWord(s.State)), RunActions.SetupStepLine(s)))));
            lines.AddRange(RunActions.FollowUps(_services, Run).Select(f => new StepLine(f.Tone, f.Text)));
            return lines;
        }
    }


    /// <summary>The exact changes (registry values, services, files backed up), for the technical view.</summary>
    public string Technical
    {
        get
        {
            var lines = new List<string> { $"{Run.Id} · {Run.Operation}" };
            foreach (var step in Run.WindowsSteps)
            {
                lines.Add($"{step.Status}: {step.Name} — {step.Detail}");
                lines.AddRange(step.Changes.Select(c => $"    {c.Target}: {c.Before ?? WindowsEvaluator.NotSet} -> {c.After ?? WindowsEvaluator.NotSet}"));
            }

            foreach (var config in Run.Config)
            {
                lines.Add($"{config.Status}: {config.AppName} ({config.Applied.Count} setting(s); backups: {string.Join(", ", config.Written.Select(w => w.BackupName))}) {config.Detail}");
            }

            foreach (var app in Run.Apps)
            {
                lines.Add($"{app.Status}: {app.AppId} ({app.WingetId}) {app.Detail}");
            }

            foreach (var step in Run.SetupSteps)
            {
                lines.Add($"{step.State}: {RunFollowUp.SetupStepName(step.Kind)} — {step.Detail}");
            }

            return string.Join("\n", lines);
        }
    }

    public void Relocalize()
    {
        _drift = [];
        Raise(string.Empty);
    }
}

/// <summary>
/// Activity (redesign §2): the recorded runs, newest first, as plain sentences; each opens to its steps and what is left,
/// with the exact changes behind a further disclosure, and Undo where something can be put back. Records written by
/// earlier versions and the CLI are read the same way. The session log is at the bottom.
/// </summary>
public sealed class ActivityViewModel : Observable, IPageState
{
    private readonly Services _services;
    private bool _busy;
    private int _unreadable;

    public ActivityViewModel(Services services)
    {
        _services = services;
        OpenFolder = new RelayCommand(() =>
        {
            if (ShellLauncher.OpenFolder(_services.Store.HistoryFolder) is { } error)
            {
                Result.Show(Tone.Warn, error);
            }
        });
        Load();
        services.RunRecorded += _ => Load();
        services.ChangingChanged += () =>
        {
            foreach (var item in Items)
            {
                item.Undo.RaiseCanExecuteChanged();
            }
        };
        services.Logged += _ => Application.Current?.Dispatcher.BeginInvoke(() => Raise(nameof(SessionLog)));
        Loc.Instance.LanguageChanged += () =>
        {
            foreach (var item in Items)
            {
                item.Relocalize();
            }

            Raise(string.Empty);
        };
    }

    public ObservableCollection<ActivityItem> Items { get; } = [];

    public Banner Result { get; } = new();

    public RelayCommand OpenFolder { get; }

    public string SessionLog => _services.SessionLog;

    public string ProfileNote => _services.ProfileNote;

    public bool Empty => Items.Count == 0;

    /// <summary>While an undo runs every Undo is off; each one's state is asked again when it ends (the items may have been rebuilt meanwhile).</summary>
    private bool Busy
    {
        get => _busy;
        set
        {
            _busy = value;
            foreach (var item in Items)
            {
                item.Undo.RaiseCanExecuteChanged();
            }
        }
    }

    public string Status => Items.Count == 0 ? Loc.Get("Activity.Empty")
        : Loc.Plural("Activity.Count", Items.Count) + (_unreadable > 0 ? " · " + Loc.Plural("Activity.Unreadable", _unreadable) : "");

    public void Load()
    {
        var expanded = Items.Where(i => i.Expanded).Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        Items.Clear();
        _unreadable = 0;
        var runs = new List<SetupRun>();
        foreach (var id in _services.Store.ListRuns())
        {
            try
            {
                if (_services.Store.ReadRunRecord(id) is { } json)
                {
                    runs.Add(SetupRun.FromJson(json));
                }
            }
            catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException or ArgumentException)
            {
                _unreadable++;
                _services.Log($"History: {id} is unreadable ({e.Message}).");
            }
        }

        // MQ-16: a run a later undo already put back completely offers no Undo and says when it was put back.
        var putBack = UndoHistory.PutBack(runs);
        foreach (var run in runs)
        {
            ActivityItem? item = null;
            var undo = new AsyncCommand(() => UndoAsync(item!), () => !_busy && !_services.Changing && item!.CanUndo, Fail);
            item = new ActivityItem(_services, run, undo, putBack.GetValueOrDefault(run.Id), runs) { Expanded = expanded.Contains(run.Id) };
            Items.Add(item);
        }

        Raise(nameof(Status));
        Raise(nameof(Empty));
    }

    public void Leave() => Result.Settle();

    /// <summary>Opens one run (after a page's "Details").</summary>
    public void Show(string? runId)
    {
        foreach (var item in Items)
        {
            item.Expanded = item.Id == runId;
        }
    }

    private async Task UndoAsync(ActivityItem item)
    {
        var note = item.Run.Apps.Count > 0 ? Loc.Get("Activity.UndoAppsNote") : "";
        if (!ConfirmDialog.Ask(Loc.Get("Undo.ConfirmTitle"), Loc.Get("Undo.ConfirmMessage"), note: note, confirm: Loc.Get("Undo.Action")))
        {
            return;
        }

        Busy = true;
        try
        {
            var undo = await RunActions.UndoAndShowAsync(_services, item.Run, Result, Show);
            Load(); // also when nothing went back or its record failed: the undo may have made an entry of an unrecorded sitting, and what is said names it (2026-12-25)
            if (undo is not null && Items.Any(i => i.Id == undo.Id)) // not there when its record couldn't be written; the banner says so
            {
                Show(undo.Id);
            }
        }
        finally
        {
            Busy = false;
        }
    }

    private void Fail(Exception e)
    {
        Busy = false;
        _services.Log($"Activity: {e}");
        Result.Show(Tone.Danger, Loc.Get("Common.Unexpected"), technical: e.Message);
    }
}
