using System.Text;
using System.Threading.Tasks;
using Mesura.Core.Apps;
using Mesura.Core.Bonus;
using Mesura.Core.Config;
using Mesura.Core.Nvidia;
using Mesura.Core.Setup;
using Mesura.Core.Windows;
using Mesura.Platform.Windows.Windows;
using Mesura.Setup.Windows;
using Mesura.Setup.Windows.Apps;
using Mesura.Setup.Windows.Bonus;
using Mesura.Setup.Windows.Nvidia;
using Mesura.Setup.Windows.Windows;
using Mesura.Setup.Windows.Workflow;

namespace Mesura.App;

/// <summary>
/// The live operations the app composes: the winget runner, the Windows state reader and writer, the setup store and
/// the editable catalogs, plus Mesura's own preferences and the session log. Made once at startup and shared by the
/// pages, so there is one reader (one user context) and one catalog-load result for the whole window.
/// </summary>
public sealed class Services
{
    private readonly StringBuilder _log = new();
    private Task<SystemSummary>? _summary;
    private Task<Mesura.Core.Hardware.HardwareProfile?>? _hardware;

    private Services(
        AppInstallService installer, LoadedCatalog<AppCatalog> apps,
        SystemStateReader reader, WindowsConfigurator windows, LoadedCatalog<WindowsCatalog> windowsCatalog,
        SetupStore store, StartupEntry startup, CursorBonus cursors, bool sameUser)
    {
        Installer = installer;
        Apps = apps;
        Reader = reader;
        Windows = windows;
        WindowsCatalog = windowsCatalog;
        Store = store;
        Startup = startup;
        Cursors = cursors;
        SameUser = sameUser;
        Settings = AppSettings.Load(store);
    }

    public AppInstallService Installer { get; }

    public LoadedCatalog<AppCatalog> Apps { get; }

    public SystemStateReader Reader { get; }

    public WindowsConfigurator Windows { get; }

    /// <summary>Windows restore points (made before a run that changes the whole PC, listed on Activity).</summary>
    public IRestorePoints RestorePoints { get; } = new Mesura.Setup.Windows.Windows.RestorePoints();

    /// <summary>What the last restore point attempt said, in the user's language (empty when it worked or none was asked for): shown as a warning of its own, apart from the result of the run.</summary>
    public string RestoreNote { get; set; } = "";

    /// <summary>Windows' own words for why the last restore point was not made (English), for the technical details.</summary>
    public string RestoreTechnical { get; set; } = "";

    private IStartupSource? _startupApps;

    /// <summary>The programs registered to start with Windows (the Debloat page's third tab).</summary>
    public IStartupSource StartupApps => _startupApps ??= new Mesura.Platform.Windows.Windows.StartupScanner(Reader.User);

    public LoadedCatalog<WindowsCatalog> WindowsCatalog { get; }

    public SetupStore Store { get; }

    /// <summary>
    /// 1.0 F2 (F2-01): Mesura's NVIDIA change records, read now (an unreadable one is <c>null</c>). Used only to word whether a planned change replaces a value set outside Mesura (OD-1); an
    /// untrustworthy record counts for nothing, and nothing is ever written or undone from this list.
    /// </summary>
    public IReadOnlyList<Mesura.Core.GpuControl.NvidiaChangeRecord?> NvidiaRecords()
    {
        try
        {
            return [.. Store.ListNvidiaChanges().Select(id => Mesura.Core.GpuControl.NvidiaChangeRecord.FromJson(Store.ReadNvidiaChange(id) ?? string.Empty))];
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            Log($"NVIDIA change records could not be read: {e.Message}");
            return [];
        }
    }

    /// <summary>NVCleanstall and NVIDIA Profile Inspector, for the NVIDIA steps of a setup.</summary>
    public INvidiaTools Nvidia { get; } = new NvidiaTools();

    /// <summary>Where the NVIDIA profile backup the restore imports is kept: only administrators can change it (2026-12-12).</summary>
    public INvidiaBackupVault NvidiaBackups { get; } = new ProtectedNvidiaBackups();

    /// <summary>Whether Mesura starts in the tray at sign-in (shared by the tray menu and the window).</summary>
    public StartupEntry Startup { get; }

    /// <summary>The bonus cursor pack (Configurations): outside the profiles, one click to apply and one to put the user's own cursors back.</summary>
    public CursorBonus Cursors { get; }

    /// <summary>Mesura's own preferences.</summary>
    public AppSettings Settings { get; }

    /// <summary>
    /// Whether Mesura runs as the user signed in to this session (elevated or not). When it doesn't (a standard user
    /// elevated with another administrator's password), the app settings, Start menu entry and history here belong to
    /// that other account, so Configurations and the Start menu entry are blocked rather than changed for the wrong user.
    /// </summary>
    public bool SameUser { get; }


    /// <summary>Raised when the NVIDIA driver configuration was replaced (a profile run brought its own), so Setup shows it.</summary>
    public event Action? NvidiaConfigChanged;

    public void NvidiaConfigUpdated() => NvidiaConfigChanged?.Invoke();

    /// <summary>Saves the preferences; a failure goes to the session log.</summary>
    public void SaveSettings()
    {
        if (Settings.Save(Store) is { } error)
        {
            Log($"Preferences weren't saved: {error}");
        }
    }

    /// <summary>What Optimize shows about this PC, read once in the background (adapters take a moment).</summary>
    public Task<SystemSummary> Summary() => _summary ??= Task.Run(() => Preview(SystemSummaryReader.Read(Reader)));

    /// <summary>
    /// What Mesura knows about this PC's hardware (0.6), read once in the background and never throwing: <c>null</c> when it couldn't be read, which leaves
    /// the entries that depend on hardware alone.
    /// </summary>
    public Task<Mesura.Core.Hardware.HardwareProfile?> Hardware() => _hardware ??= Task.Run(() =>
    {
        try
        {
            return (Mesura.Core.Hardware.HardwareProfile?)HardwareProfileReader.Read(Reader, "app");
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException or System.Management.ManagementException)
        {
            Log($"The hardware profile couldn't be read: {e.Message}");
            return null;
        }
    });

#if DEBUG
    /// <summary>
    /// A design preview, in Debug builds only: with <c>MESURA_PREVIEW_NVIDIA=1</c> a PC without an NVIDIA GPU shows a
    /// stand-in one, named as a preview, so the NVIDIA card can be looked at on the development laptop. Its NVIDIA steps
    /// are never run. Release builds have no such switch.
    /// </summary>
    public static bool PreviewHardware { get; } = Environment.GetEnvironmentVariable("MESURA_PREVIEW_NVIDIA") == "1";
#else
    public static bool PreviewHardware => false;
#endif

    private static SystemSummary Preview(SystemSummary summary)
    {
        if (!PreviewHardware || summary.HasNvidia)
        {
            return summary;
        }

        const string name = "NVIDIA GeForce RTX 4070 (design preview)";
        return summary with
        {
            NvidiaGpus = [.. summary.NvidiaGpus, name],
            NvidiaAdapters = [new Mesura.Core.Nvidia.NvidiaGpu(name, 0x2786, "32.0.15.6094")],
        };
    }

    /// <summary>
    /// The configuration newly installed apps are set up from, by the source chosen on Apps: Mesura's defaults, the
    /// user's saved configuration, or none (also none when Mesura runs as another account than the signed-in user).
    /// </summary>
    public (ConfigBundleFile? Bundle, string? Error) AfterInstallBundle() => BundleFor(Settings.ConfigureAfterInstall);

    /// <summary>
    /// The configuration for a set-up source (<c>defaults</c>, <c>saved</c>, <c>none</c>): a setup that continues uses the
    /// source it was confirmed with, not whatever Apps is set to now.
    /// </summary>
    public (ConfigBundleFile? Bundle, string? Error) BundleFor(string source)
    {
        if (source == "none" || !SameUser)
        {
            return (null, null);
        }

        if (source != "saved")
        {
            return (ConfigDefaults.Bundle(SetupRun.Stamp(DateTimeOffset.UtcNow)), null);
        }

        if (Settings.SavedConfiguration is not { } path || !System.IO.File.Exists(path))
        {
            return (null, null);
        }

        try
        {
            return (ConfigBundleFile.Load(System.IO.File.ReadAllText(path)), null);
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or FormatException)
        {
            return (null, e.Message);
        }
    }

    /// <summary>What a setup runs with: the shared installer, configurator, store and NVIDIA tools.</summary>
    public SetupContext SetupContext(ConfigBundleFile? bundle) => new(
        Installer, Apps.Catalog ?? AppCatalog.Default, WindowsCatalog.Catalog ?? Mesura.Core.Windows.WindowsCatalog.Default, Windows, Store, Nvidia,
        () => DateTimeOffset.UtcNow, bundle, Reader.Refresh, ReadBattery: () => Reader.HasBattery, RestorePoints: RestorePoints, ConfirmDriverInstall: ConfirmDriverInstall,
        NvidiaBackups: NvidiaBackups);

    /// <summary>
    /// The separate confirmation before Install is pressed in NVCleanstall (the owner's condition): the user sees the restore point, the profile backup, the tweaks NVCleanstall has ticked and the state
    /// of "Rebuild digital signature", and Install is only pressed on an explicit yes. When anything is missing the dialog says what and the answer is no.
    /// </summary>
    private bool ConfirmDriverInstall(NvInstallChecklist checklist)
    {
        var app = System.Windows.Application.Current;
        if (app is null)
        {
            return false;
        }

        return app.Dispatcher.Invoke(() =>
        {
            if (!checklist.CanInstall)
            {
                ConfirmDialog.Tell(Loc.Get("Nvidia.Gate.Title"), Loc.Get("Nvidia.Gate.Blocked"), string.Join("\n", checklist.Blockers));
                return false;
            }

            var tweaks = checklist.TweaksTicked.Select(t => NvidiaTweaks.ById(t)?.Label ?? t).ToList();
            var items = new List<string>
            {
                Loc.Format("Nvidia.Gate.RestorePoint", checklist.RestorePoint),
                Loc.Format("Nvidia.Gate.Backup", checklist.ProfileBackup),
                Loc.Format("Nvidia.Gate.Driver", checklist.DriverAtStart.Length > 0 ? checklist.DriverAtStart : "?", checklist.DriverTarget ?? "?", checklist.Package),
                Loc.Format("Nvidia.Gate.Signature", checklist.SignatureRequired ? Loc.Get("Nvidia.Gate.SignatureOn") : Loc.Get("Nvidia.Gate.SignatureNotWanted")),
                Loc.Format("Nvidia.Gate.Tweaks", tweaks.Count),
            };
            items.AddRange(tweaks.Select(t => "   " + t));
            return ConfirmDialog.Ask(Loc.Get("Nvidia.Gate.Title"), Loc.Get("Nvidia.Gate.Message"), items, Loc.Get("Nvidia.Gate.Note"), Loc.Get("Nvidia.Gate.Confirm"));
        });
    }

    /// <summary>This executable, for the sign-in entry.</summary>
    public static string Executable => Environment.ProcessPath ?? System.IO.Path.Combine(AppContext.BaseDirectory, "Mesura.exe");

    /// <summary>
    /// Whether Mesura runs from a removable drive (a USB stick on a fresh install): a Start menu or sign-in entry would
    /// then point to the drive, so both are refused until Mesura runs from a folder on the PC.
    /// </summary>
    public static bool RunsFromRemovableDrive
    {
        get
        {
            try
            {
                return System.IO.Path.GetPathRoot(Executable) is { Length: > 0 } root
                    && new System.IO.DriveInfo(root).DriveType == System.IO.DriveType.Removable;
            }
            catch (ArgumentException)
            {
                return false; // a network path: not removable
            }
        }
    }

    /// <summary>
    /// Raised on the UI thread after a run was written to the history (with the run's operation, e.g.
    /// <c>windows-revert</c>), so the other pages can show its effect without a manual refresh.
    /// </summary>
    public event Action<string>? RunRecorded;

    /// <summary>
    /// Finds runs that started changing the PC and never finished (0.8: a crash, a power cut, a killed process) and turns what they left in place into
    /// history records marked interrupted, after reading the PC as it is now. Nothing is changed on the PC; the user decides in Activity whether to undo.
    /// Run in the background, while no other run is going.
    /// </summary>
    public RecoveryReport RecoverInterrupted()
    {
        Reader.Refresh(); // the PC as it is now, not as a reading from before the crash
        var report = RunRecovery.Recover(Store, Windows.Check, RunRecovery.ProcessIsAlive, () => DateTimeOffset.UtcNow, SystemWriteLock.Shared);
        if (report.Deferred is { } deferred)
        {
            Log(deferred); // 1.0 F0 (F0-03): another Mesura change holds the write lock; nothing was read, and the next pass looks again
            return report;
        }

        foreach (var run in report.Recovered)
        {
            var f = run.Findings;
            Log($"Unfinished run {run.RunId} ({run.Operation}): {f.InPlace} change(s) in place, {f.Other} can't be told, {f.NotMade} never made, {f.AlreadyRecorded} already recorded"
                + (run.Torn ? "; the journal's last line was cut off" : "")
                + (run.Record is { } record ? $"; recorded as {record.Id}." : "; nothing to undo."));
            foreach (var vendor in run.Vendor ?? [])
            {
                Log($"  {vendor.Vendor} change {vendor.RecordId}: {vendor.Outcome}. {vendor.Note}"); // 1.0 F0 (F0-05)
            }
        }

        foreach (var problem in report.Problems)
        {
            Log(problem);
        }

        return report;
    }

    /// <summary>Tells the pages about a run that was just written to the history.</summary>
    public void Recorded(SetupRun run)
    {
        _pendingActivation = null;
        NoteSession(run);
        RunRecorded?.Invoke(run.Operation);
    }

    private readonly Dictionary<string, WindowsOpStatus> _sessionWindows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ConfigImportStatus> _sessionConfig = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Remembers how each Windows setting and app configuration fared in this session's runs (recorded or not), so a page
    /// can tell "applied just now" from "already set", and show a failure or a wait for administrator rights until the
    /// state changes. Nothing of it is saved.
    /// </summary>
    public void NoteSession(SetupRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        foreach (var step in run.WindowsSteps)
        {
            _sessionWindows[step.OperationId] = step.Status;
            if (step.Status is WindowsOpStatus.Applied or WindowsOpStatus.Reverted)
            {
                _sessionActivation[step.OperationId] = step.Activation;
            }
        }

        foreach (var config in run.Config)
        {
            _sessionConfig[config.PortId] = config.Status;
        }
    }

    private IReadOnlyDictionary<string, Activation>? _pendingActivation;
    private readonly Dictionary<string, Activation> _sessionActivation = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What an applied Windows setting still waits for (a restart, a sign-out, an Explorer restart) before it is in effect, or <c>null</c>: from the recorded
    /// runs since Windows last started, so it survives closing Mesura. Recomputed after each run.
    /// </summary>
    public Activation? PendingActivation(string operationId)
    {
        if (_sessionActivation.TryGetValue(operationId, out var now))
        {
            return now == Activation.Immediate ? null : now; // this session's latest run, recorded or not
        }

        _pendingActivation ??= LoadPendingActivation();
        return _pendingActivation.TryGetValue(operationId, out var activation) ? activation : null;
    }

    /// <summary>
    /// 1.0 F1 (F1-02): the drift and condition findings of the GPU settings and graphics tokens Mesura changed and still owns, from the whole history and one fresh evaluation pass. Only reads;
    /// call it off the UI thread (a GPU setting is read through Mesura's command line). Unreadable history records are skipped, as Activity shows them as unreadable.
    /// </summary>
    public IReadOnlyList<Mesura.Core.Windows.DriftFinding> ReadDriftFindings()
    {
        var runs = new List<SetupRun>();
        foreach (var id in Store.ListRuns())
        {
            try
            {
                if (Store.ReadRunRecord(id) is { } json)
                {
                    runs.Add(SetupRun.FromJson(json));
                }
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException or FormatException)
            {
                // skipped: Activity shows it as unreadable
            }
        }

        if (Mesura.Core.Windows.DriftFindings.Owned(runs).Count == 0)
        {
            return []; // no Mesura-owned GPU or token change: nothing to read, no finding
        }

        var findings = Mesura.Core.Windows.DriftFindings.From(runs, Reader.ForEvaluationPass(), WindowsCatalog.Catalog);
        foreach (var finding in findings)
        {
            Log($"Drift finding ({finding.Code}, run {finding.RunId}): {finding.English}");
        }

        return findings;
    }

    private IReadOnlyDictionary<string, Activation> LoadPendingActivation()
    {
        var runs = new List<SetupRun>();
        foreach (var id in Store.ListRuns().TakeLast(60))
        {
            try
            {
                if (Store.ReadRunRecord(id) is { } json)
                {
                    runs.Add(SetupRun.FromJson(json));
                }
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException or FormatException)
            {
                // A record that can't be read says nothing about what waits; the Activity page shows the same record as unreadable.
            }
        }

        return Mesura.Core.Setup.PendingActivation.For(runs, DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64));
    }

    /// <summary>How a Windows setting fared in this session's latest run that touched it, or <c>null</c>.</summary>
    public WindowsOpStatus? SessionWindows(string operationId) =>
        _sessionWindows.TryGetValue(operationId, out var status) ? status : null;

    /// <summary>How an app's configuration fared in this session's latest run that touched it, or <c>null</c>.</summary>
    public ConfigImportStatus? SessionConfig(string portId) =>
        _sessionConfig.TryGetValue(portId, out var status) ? status : null;

    /// <summary>
    /// Whether a run that changes the PC (apply, install, import, revert, profile) is in progress. Only one runs at a
    /// time, because they share the reader and the writer; and Mesura doesn't exit or restart mid-run, so what a run
    /// did is always recorded.
    /// </summary>
    public bool Changing => _changes > 0;

    private int _changes;

    /// <summary>Raised on the UI thread when <see cref="Changing"/> flips, so every page can enable or disable its actions.</summary>
    public event Action? ChangingChanged;

    /// <summary>
    /// Marks a changing run for as long as the returned object isn't disposed (call on the UI thread). Scopes are counted:
    /// one that ends doesn't clear another that is still open, so Mesura stays "changing" until the last run ends.
    /// </summary>
    public IDisposable BeginChange()
    {
        if (++_changes == 1)
        {
            ChangingChanged?.Invoke();
        }

        return new ChangeScope(this);
    }

    private sealed class ChangeScope(Services services) : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (!_done)
            {
                _done = true;
                if (--services._changes == 0)
                {
                    services.ChangingChanged?.Invoke();
                }
            }
        }
    }

    /// <summary>The session log: every page's progress and results, in English, for the Activity page's details.</summary>
    public string SessionLog
    {
        get
        {
            lock (_log)
            {
                return _log.ToString();
            }
        }
    }

    /// <summary>Raised (on any thread) after a line was added to the session log.</summary>
    public event Action<string>? Logged;

    /// <summary>Adds a line to the session log (any thread).</summary>
    public void Log(string line)
    {
        lock (_log)
        {
            _log.Append(DateTime.Now.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)).Append("  ").AppendLine(line);
        }

        Logged?.Invoke(line);
    }

    /// <summary>
    /// When an elevation used another administrator's account, history and app settings live in that account's
    /// profile, not the signed-in user's; this says so (empty when they're the same account).
    /// </summary>
    public string ProfileNote
    {
        get
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            return Reader.User.Resolved && !SameUser ? Loc.Format("Common.OtherAccount", identity.Name, Reader.User.Account) : "";
        }
    }

    /// <summary>
    /// What Optimize and Settings say about the Windows catalog in use, with its tone: an old edited copy set aside, an
    /// edited copy that lacks entries this version has, or simply an edited copy. Empty for the built-in catalog.
    /// </summary>
    public (string Text, string Tone) WindowsCatalogNote =>
        CatalogNote(WindowsCatalog, Mesura.Core.Windows.WindowsCatalog.FileName, CatalogFiles.NewSinceCopied(WindowsCatalog));

    /// <summary>The same for the app catalog, which Apps shows.</summary>
    public (string Text, string Tone) AppsCatalogNote => CatalogNote(Apps, AppCatalog.FileName, CatalogFiles.NewSinceCopied(Apps));

    private static (string Text, string Tone) CatalogNote<T>(LoadedCatalog<T> loaded, string file, IReadOnlyList<string> missing) where T : class =>
        loaded.SetAside is { } aside ? (Loc.Format(loaded.IgnoredWhileElevated ? "Catalog.IgnoredElevated" : "Catalog.SetAside", file, aside), Tone.Warn)
        : loaded.Catalog is null || loaded.Source == "built-in" ? ("", Tone.Neutral)
        : missing.Count > 0 ? (Loc.Plural("Catalog.Stale", missing.Count, file, string.Join(", ", missing.Take(4)) + (missing.Count > 4 ? ", …" : "")), Tone.Warn)
        : (Loc.Format("Catalog.Edited", file, loaded.Source), Tone.Info);

    /// <summary>Where a catalog came from, for the log: the shared edited copy, or the built-in one.</summary>
    public static string Describe(string source) => source == "built-in"
        ? "built-in catalog"
        : $@"your edited {System.IO.Path.GetFileName(source)} in %LOCALAPPDATA%\Mesura";

    public static Services Create()
    {
        var tools = new SystemTools();
        var reader = new SystemStateReader(tools);
        var writer = new WindowsWriter(reader.User, tools);
        var sameUser = ProcessUser.Is(reader.User);
        var windows = CatalogFiles.Windows(reader.IsElevated);
        var store = new SetupStore();
        return new Services(
            AppDetectors.Installer(reader.User, reader.IsElevated),
            CatalogFiles.Apps(reader.IsElevated),
            reader,
            new WindowsConfigurator(reader, writer, windows.Catalog),
            windows,
            store,
            new StartupEntry(reader, writer),
            new CursorBonus(reader, writer, new CursorFiles(store), new CursorSession(sameUser)),
            sameUser);
    }
}
