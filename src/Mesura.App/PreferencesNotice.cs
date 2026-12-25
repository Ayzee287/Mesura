using System.IO;

namespace Mesura.App;

/// <summary>
/// The window-wide notice about Mesura's own preferences (2026-12-25): shown on every page while the file couldn't be read, or a change couldn't be saved. It says that the file is as it was, which
/// values are in use instead and which of the user's aren't known, that nothing is being saved, and what can be done. <see cref="PreferencesFile"/> decides; this only words it.
/// </summary>
public sealed class PreferencesNotice : Observable
{
    /// <summary>What the user calls each preference; the bookkeeping of the update checks is one thing to them.</summary>
    internal static readonly (string Label, string[] Names)[] Labels =
    [
        ("Pref.Name.Language", [nameof(AppSettings.Language)]),
        ("Pref.Name.Startup", [nameof(AppSettings.StartupMode), nameof(AppSettings.ElevateAtStart)]),
        ("Pref.Name.RestorePoint", [nameof(AppSettings.RestorePointBeforeChanges)]),
        ("Pref.Name.Updates", [nameof(AppSettings.UpdateChannel), nameof(AppSettings.CheckForUpdates), nameof(AppSettings.SkippedUpdate), nameof(AppSettings.UpdateRemindAfterUtc),
            nameof(AppSettings.UpdateHighestSequence), nameof(AppSettings.UpdateHighestSequenceStable), nameof(AppSettings.UpdateHighestSequencePreview), nameof(AppSettings.LastUpdateCheckUtc)]),
        ("Pref.Name.Plan", [nameof(AppSettings.Outcome), nameof(AppSettings.PlanSectionsOff), nameof(AppSettings.ProfileGroupsOff), nameof(AppSettings.RuntimeChoices)]),
        ("Pref.Name.Apps", [nameof(AppSettings.ConfigureAfterInstall), nameof(AppSettings.InstallFolders)]),
        ("Pref.Name.SavedFile", [nameof(AppSettings.SavedConfiguration)]),
        ("Pref.Name.Nvidia", [nameof(AppSettings.NvidiaConfig)]),
        ("Pref.Name.Profiles", [nameof(AppSettings.RecentProfiles)]),
    ];

    private readonly PreferencesFile _file;
    private readonly string _folder;
    private readonly Action<string> _log;
    private string _repairedAs = "";
    private string _note = "";
    private bool _cameBack;
    private string _announced = "";
    private int _serial;

    public PreferencesNotice(PreferencesFile file, string folder, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(log);
        (_file, _folder, _log, _cameBack) = (file, folder, log, file.CameBack);
        TryAgain = new RelayCommand(DoTryAgain);
        Repair = new RelayCommand(DoRepair);
        OpenFolder = new RelayCommand(() => Note = ShellLauncher.OpenFolder(_folder) ?? "");
        Close = new RelayCommand(() =>
        {
            (_repairedAs, _cameBack) = ("", false);
            Refresh();
        });
        _file.Changed += Refresh;
        Loc.Instance.LanguageChanged += Refresh;
        Refresh();
    }

    private void Refresh()
    {
        if (Announcement != _announced)
        {
            _announced = Announcement;
            _serial++;
            _note = ""; // it was about the state before
        }

        Raise(string.Empty);
    }

    private bool Fine => _file.State == PreferencesState.Loaded && !_file.NotSaved;

    public bool IsShown => !Fine || _repairedAs.Length > 0 || _cameBack;

    /// <summary>Whether this is only good news (a repair, or preferences that came back from the copy), which the user can close.</summary>
    public bool IsDone => Fine && IsShown;

    /// <summary>Rises when the text changes, so assistive technology says it (<see cref="Announce"/>).</summary>
    public int Serial => _serial;

    public bool CanTryAgain => _file.State == PreferencesState.Held || (_file.State == PreferencesState.Loaded && _file.NotSaved);

    public bool CanRepair => _file.State == PreferencesState.Damaged;

    public bool CanOpenFolder => _file.State is PreferencesState.Held or PreferencesState.Damaged || _file.NotSaved || IsDone;

    public string Title => Loc.Get(IsDone ? _repairedAs.Length > 0 ? "Pref.RepairedTitle" : "Pref.CameBackTitle" : _file.State switch
    {
        PreferencesState.Held => "Pref.HeldTitle",
        PreferencesState.Damaged => "Pref.DamagedTitle",
        PreferencesState.Restart => _file.Gone ? "Pref.RestartGoneTitle" : "Pref.RestartTitle",
        _ => "Pref.NotSavedTitle",
    });

    public string Text
    {
        get
        {
            if (IsDone)
            {
                return _repairedAs.Length > 0 ? Loc.Format("Pref.Repaired", Path.GetFileName(_repairedAs)) : Loc.Get("Pref.CameBack");
            }

            var text = _file.State switch
            {
                PreferencesState.Held => $"{Loc.Get(_file.Subject switch
                {
                    PreferencesSubject.Copy => "Pref.HeldCopy",
                    PreferencesSubject.HeldCopyOfDamaged => "Pref.HeldDamaged",
                    _ => "Pref.Held",
                })} {InUse} {Loc.Get("Pref.NothingSaved")}",
                PreferencesState.Damaged => $"{Loc.Get(_file.Subject switch
                {
                    PreferencesSubject.Copy => "Pref.DamagedCopy",
                    PreferencesSubject.HeldCopyOfDamaged when _file.NotSaved => "Pref.HeldDamaged", // that is what stopped the repair
                    _ => "Pref.Damaged",
                })} {InUse} {Loc.Get("Pref.NothingSaved")} {Loc.Get("Pref.RepairHint")}{ByHand}",
                PreferencesState.Restart => $"{Loc.Get(_file.Gone ? "Pref.RestartGone" : "Pref.Restart")} {Loc.Get("Pref.RestartHow")}",
                _ => $"{Loc.Get("Pref.NotSaved")} {Loc.Get("Pref.CheckWritable")}",
            };
            return _file is not { NotSaved: true, State: PreferencesState.Damaged } ? text
                : _file.Subject == PreferencesSubject.HeldCopyOfDamaged ? $"{Loc.Get("Pref.RepairFailed")} {text}"
                : $"{Loc.Get("Pref.RepairFailed")} {Loc.Get("Pref.CheckWritable")} {text}";
        }
    }

    /// <summary>What Mesura works with meanwhile: the last good copy, or its defaults for the preferences named.</summary>
    private string InUse
    {
        get
        {
            var unknown = UnknownNames(_file);
            return unknown.Count == 0 ? Loc.Get(_file.FromCopy ? "Pref.InUseCopy" : "Pref.InUseRead")
                : unknown.Count == Labels.Length ? Loc.Get(_file.CopyHeld ? "Pref.InUseDefaultsForNow" : "Pref.InUseDefaults")
                : Loc.Format("Pref.InUseSomeDefaults", string.Join(", ", unknown));
        }
    }

    /// <summary>What no repair can bring back is said to be the user's to restore.</summary>
    private string ByHand => _file.Unknown.Count > 0 ? " " + Loc.Get("Pref.ByHand") : "";

    /// <summary>The preferences that are at their defaults because they couldn't be read, in the user's words.</summary>
    internal static IReadOnlyList<string> UnknownNames(PreferencesFile file) => [.. Labels.Where(l => !file.Knows(l.Names)).Select(l => Loc.Get(l.Label))];

    /// <summary>The raw reason, in the tooltip of the notice.</summary>
    public string Technical => _file.Problem ?? "";

    /// <summary>The result of the last button (a folder that wouldn't open).</summary>
    public string Note
    {
        get => _note;
        private set => Set(ref _note, value);
    }

    public string Announcement => IsShown ? $"{Title}. {Text}" : "";

    public RelayCommand TryAgain { get; }

    public RelayCommand Repair { get; }

    public RelayCommand OpenFolder { get; }

    public RelayCommand Close { get; }

    private void DoTryAgain()
    {
        var error = _file.TryAgain();
        _log(error is null ? "Preferences: read and saved again." : $"Preferences: still not saved ({_file.State}): {error}");
        Note = error is null || _file.State == PreferencesState.Restart ? "" : Loc.Get("Pref.StillNot");
    }

    private void DoRepair()
    {
        var error = _file.Repair(out var keptAs);
        _repairedAs = error is null ? keptAs ?? "" : "";
        _log(error is null ? $"Preferences: repaired; the damaged file is kept as {keptAs}." : $"Preferences: not repaired: {error}");
        Note = "";
        Refresh();
    }

    /// <summary>The line for a confirmation of a run whose list the saved choices would have narrowed, or <c>null</c> when they are known.</summary>
    public static string? ConfirmNote(PreferencesFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return file.Knows(nameof(AppSettings.Outcome), nameof(AppSettings.PlanSectionsOff), nameof(AppSettings.ProfileGroupsOff), nameof(AppSettings.RuntimeChoices), nameof(AppSettings.NvidiaConfig),
            nameof(AppSettings.ConfigureAfterInstall), nameof(AppSettings.InstallFolders)) ? null : Loc.Get("Pref.ConfirmNote");
    }
}
