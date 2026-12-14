using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using Mesura.Core.GpuControl;
using Mesura.Core.Setup;
using Mesura.Core.Windows;
using Mesura.Platform.Windows.Gpu;
using Mesura.Setup.Windows.Gpu;
using Microsoft.Win32;

namespace Mesura.App;

/// <summary>
/// The Graphics page (1.0 P1, settings since F7-01, per game since F7-02): what this PC's graphics adapters, displays and Windows graphics settings are, which adapter games run on and why, and what the
/// facts alone show; the Graphics settings this build offers, grouped by what they are for, each with its current and proposed value, why, its cost, restart, evidence and validation status; and, for
/// one game, the NVIDIA driver profile it uses. Adapters, roles and displays are read from Windows in this process (DXCore and the display paths, no vendor library); everything a driver says is read by
/// Mesura's own command line, so the window never loads NVIDIA's or AMD's library. A value that can't be read says so; nothing is guessed.
/// <para>
/// The page changes the PC in exactly one way: the ticked settings, after the dock's Apply and the confirmation, through the same engine run as Optimize and All settings
/// (<see cref="RunActions.ApplyWindowsAsync"/>), recorded in history and undone from the result or from Activity. Only operations of the loaded catalog that are not held back are offered
/// (<see cref="GraphicsFunctions.Offered"/>): a held-back operation has no tick and no Apply with its switch off (OD-5). The per-game section only reads: Mesura never creates a driver profile or adds a
/// program to one (OD-2), and since owner decision Q-1 never writes a game's profile at all: power mode and Low Latency are Base Profile settings only (OD-6).
/// </para>
/// </summary>
public sealed class GraphicsViewModel : Observable, IPageState
{
    private readonly Services _services;
    private readonly WindowsStateModel _state;
    private readonly Action<string?> _openActivity;
    private bool _busy;
    private DateTime? _readAt;
    private SteamGame? _selectedGame;
    private string? _gamePath;
    private bool _gameReading;
    private NvidiaGameReading? _game;
    private GraphicsOverview? _overview;
    private bool _hasNvidia;
    private Mesura.Platform.Windows.Gpu.NvidiaReport? _nvidia;
    private bool _hasAmd;
    private Mesura.Platform.Windows.Gpu.AmdAdlxReport? _amd;
    private IReadOnlyList<DriftFinding> _drift = [];
    private bool _loading;
    private bool _loaded;
    private string _status = "";

    public GraphicsViewModel(Services services, WindowsStateModel state, Action<string?> openActivity)
    {
        _services = services;
        _state = state;
        _openActivity = openActivity;
        Refresh = new AsyncCommand(LoadAsync, () => !_loading, Fail);
        Apply = new AsyncCommand(ApplyAsync, () => !_busy && !_services.Changing && Included.Count > 0, Fail);
        Clear = new RelayCommand(() =>
        {
            foreach (var item in Groups.SelectMany(g => g.Items))
            {
                item.Included = false;
            }
        }, () => Included.Count > 0);
        ChooseGame = new AsyncCommand(ChooseGameAsync, () => !_gameReading && _hasNvidia, FailGame);
        Loc.Instance.LanguageChanged += () =>
        {
            Build();
            BuildSettings();
            Raise(nameof(ReadAt));
            RaiseGame();
        };
        state.Updated += BuildSettings;
        services.ChangingChanged += RaiseCommands;
        BuildSettings();
    }

    public AsyncCommand Refresh { get; }

    /// <summary>Applies the ticked settings (the dock's primary action), after the confirmation.</summary>
    public AsyncCommand Apply { get; }

    public RelayCommand Clear { get; }

    // ---- the settings (1.0 F7-01) ---------------------------------------------------------------------------------------------------------------------------------

    /// <summary>The settings this build offers here, by function; a group with nothing offered isn't shown.</summary>
    public IReadOnlyList<GraphicsSettingGroup> Groups { get; private set; } = [];

    public bool HasGroups => Groups.Count > 0;

    /// <summary>Said when no setting is offered here (each held back, or none in the catalog).</summary>
    public bool NoSettings => _state.Loaded && Groups.Count == 0;

    /// <summary>How many Graphics settings this build holds back, said once (they are listed with their status in the validation card).</summary>
    public string HeldBackText { get; private set; } = "";

    public bool HasHeldBack => HeldBackText.Length > 0;

    private IReadOnlyList<GraphicsSettingItem> Included => [.. Groups.SelectMany(g => g.Items).Where(i => i.Included)];

    /// <summary>The dock's summary: how many settings are ticked.</summary>
    public string SelectionSummary => Included.Count is var n and > 0 ? Loc.Plural("Optimize.Selected", n) : Loc.Get("AllSettings.NothingSelected");

    public bool Busy
    {
        get => _busy;
        private set
        {
            Set(ref _busy, value);
            RaiseCommands();
        }
    }

    /// <summary>1.0 F7-04: when the page last read this PC, beside Refresh; empty until the first reading.</summary>
    public string ReadAt => _readAt is { } at ? Loc.Format("Graphics.ReadAt", at.ToString("t", CultureInfo.CurrentCulture)) : "";

    // ---- one game (1.0 F7-02, read only) ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>The installed Steam games, for the starting folder of the program choice (Steam's files don't say which program a game starts, so the user picks it).</summary>
    public ObservableCollection<SteamGame> SteamGames { get; } = [];

    public bool HasSteamGames => SteamGames.Count > 0;

    public SteamGame? SelectedGame
    {
        get => _selectedGame;
        set => Set(ref _selectedGame, value);
    }

    /// <summary>Choose a game's .exe and read the NVIDIA driver profile it uses (read only).</summary>
    public AsyncCommand ChooseGame { get; }

    /// <summary>Whether the per-game reading applies here: only NVIDIA's driver has per-game profiles Mesura reads.</summary>
    public bool GameAvailable => _hasNvidia;

    /// <summary>Why the per-game reading doesn't apply here (no NVIDIA graphics card; AMD's settings are for the whole card).</summary>
    public string GameNotAvailable => _hasNvidia ? "" : Loc.Get(_hasAmd ? "Graphics.Game.AmdWholeGpu" : "Graphics.Game.NoNvidia");

    /// <summary>AMD beside NVIDIA: AMD's settings still act on the whole card.</summary>
    public string GameAmdNote => _hasNvidia && _hasAmd ? Loc.Get("Graphics.Game.AmdWholeGpu") : "";

    public bool GameReading
    {
        get => _gameReading;
        private set
        {
            Set(ref _gameReading, value);
            ChooseGame.RaiseCanExecuteChanged();
        }
    }

    public string GamePath => _gamePath ?? "";

    public bool HasGame => _gamePath is not null && !_gameReading;

    /// <summary>The profile's name and who made it, or why there is no per-game profile (never "none" for a reading that failed).</summary>
    public string GameProfile => _game?.Profile switch
    {
        null when _gamePath is null => "",
        null => Loc.Get("Graphics.Game.Unread"),
        { Usable: true } p => Loc.Format(p.Predefined == true ? "Graphics.Game.ProfileNvidia" : "Graphics.Game.ProfileOutside", p.ProfileName!),
        { Kind: var kind } => Loc.Get($"Graphics.Game.{kind}"),
    };

    /// <summary>The programs in the profile: its settings act on all of them.</summary>
    public IReadOnlyList<GraphicsGameProgram> GamePrograms => _game?.Profile is { Usable: true } p
        ? [.. p.Applications.Select(a => new GraphicsGameProgram(a.FriendlyName is { Length: > 0 } f ? $"{f} ({a.Name})" : a.Name))]
        : [];

    public string GameProgramsHeader => _game?.Profile is { Usable: true } p ? Loc.Format("Graphics.Game.Programs", (p.ApplicationCount ?? p.Applications.Count).ToString(CultureInfo.CurrentCulture)) : "";

    /// <summary>The per-game settings as the profile holds them now.</summary>
    public IReadOnlyList<InfoRow> GameSettings => _game?.Profile is { Usable: true }
        ? [.. _game.Settings.Select(s => new InfoRow(Loc.Get($"Graphics.Nvidia.Setting.{s.Setting.Key}"),
            s.State switch
            {
                null => Missing,
                { Kind: DrsStateKind.Absent } => Loc.Get("Graphics.Nvidia.NotSet"),
                { Value: { } v } => s.Setting.Describe(v),
                _ => Missing,
            }, s.State is null))]
        : [];

    /// <summary>How far per-game NVIDIA was validated, and that it is no longer written (owner decision Q-1): reading and the undo of an earlier change stay.</summary>
    public string GameValidation => Loc.Validation(GraphicsValidation.NvidiaPerGame);

    public Banner Result { get; } = new();

    public IReadOnlyList<InfoCard> Cards { get; private set; } = [];

    /// <summary>What the facts show, in the window's language.</summary>
    public IReadOnlyList<string> Findings { get; private set; } = [];

    public bool HasFindings => Findings.Count > 0;

    public IReadOnlyList<IReadOnlyList<InfoCard>> Columns { get; private set; } = [];

    public int ColumnCount { get; private set; } = 3;

    public bool Loading
    {
        get => _loading;
        private set
        {
            Set(ref _loading, value);
            Raise(nameof(ShowEmpty));
            Refresh.RaiseCanExecuteChanged();
        }
    }

    /// <summary>One line under the title: which adapter games run on, once read.</summary>
    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public bool ShowEmpty => !_loading && Cards.Count == 0;

    /// <summary>The first visit reads the PC; coming back keeps what is shown (Refresh reads again).</summary>
    public void Enter()
    {
        if (!_loaded && !_loading)
        {
            Refresh.Execute(null);
        }
    }

    public void Leave() => Result.Settle();

    /// <summary>Re-deals the cards when the page gains or loses room for a column (the System page's rule).</summary>
    public void SetColumns(int count)
    {
        count = Math.Clamp(count, 1, 3);
        if (count == ColumnCount)
        {
            return;
        }

        ColumnCount = count;
        Raise(nameof(ColumnCount));
        Deal();
    }

    private void Deal()
    {
        var columns = Enumerable.Range(0, ColumnCount).Select(_ => new List<InfoCard>()).ToList();
        var heights = new double[ColumnCount];
        foreach (var card in Cards)
        {
            var height = 3 + card.Groups.Sum(g => (g.HasHeading ? 1.4 : 0) + g.Rows.Count + g.Bars.Count * 1.5) + (card.HasHeadline ? 1.5 : 0);
            var shortest = Array.IndexOf(heights, heights.Min());
            columns[shortest].Add(card);
            heights[shortest] += height;
        }

        Columns = columns.Where(c => c.Count > 0).Select(c => (IReadOnlyList<InfoCard>)c).ToList();
        Raise(nameof(Columns));
    }

    private async Task LoadAsync()
    {
        Loading = true;
        Result.Hide();
        try
        {
            var stateRead = _loaded ? _state.RefreshAsync() : Task.CompletedTask;   // Refresh reads the settings' current values again too (the first visit uses the reading made at start)
            var steamRead = Task.Run(ReadSteam);
            var reader = _services.Reader;
            var overview = await Task.Run(() =>
            {
                var roles = GpuRoleReader.Read();
                var displays = GpuRoleReader.ReadDisplays(out var displayProblem);
                var vrr = GraphicsReadings.ReadVrr(out var notes);
                var scheduling = reader.ReadEffect(EffectCheck.GpuScheduling);
                var directX = reader.ReadRegistry("HKCU", GraphicsOverviewBuilder.DirectXSettingsPath, GraphicsOverviewBuilder.DirectXSettingsValue);

                // The NVIDIA Base Profile values (1.0 P3), read by the command line only when Windows lists an NVIDIA adapter, so no other PC starts NVAPI for nothing.
                var hasNvidia = roles.Adapters.Any(a => a.Adapter.VendorId == DrsSettings.NvidiaVendorId);
                var nvidia = hasNvidia ? GraphicsReadings.ReadNvidia() : null;

                // 1.0 F1 (F1-03): the Base Profile's V-Sync as the driver holds it now, whatever set it; unread or not set gives no finding.
                var vsync = nvidia?.Profiles.FirstOrDefault(p => p.Kind == "base" && p.Problem is null)?.Settings
                    .FirstOrDefault(s => string.Equals(s.Id, $"0x{DrsSettings.VerticalSync.Id:X8}", StringComparison.OrdinalIgnoreCase)) is { Set: true, Value: { } v } ? v : (uint?)null;
                var built = GraphicsOverviewBuilder.Build(roles, displays, new GraphicsVrr(vrr, notes), scheduling, directX, reader.Build, TokenDefaults.Revision(reader), vsync);

                // 1.0 F1 (F1-02): the drift and condition findings of what Mesura changed and still owns (read only).
                var drift = _services.ReadDriftFindings();

                // The AMD driver's switches (1.0 P4), read by the command line only when Windows lists an AMD adapter.
                var hasAmd = roles.Adapters.Any(a => a.Adapter.VendorId == GpuRoles.AmdVendorId);
                var amd = hasAmd ? GraphicsReadings.ReadAmd() : null;
                return (built, displayProblem, hasNvidia, nvidia, hasAmd, amd, drift);
            });
            _overview = overview.built;
            _hasNvidia = overview.hasNvidia;
            _nvidia = overview.nvidia;
            _hasAmd = overview.hasAmd;
            _amd = overview.amd;
            _drift = overview.drift;
            _loaded = true;
            Build();
            await stateRead;
            var steam = await steamRead;
            SteamGames.Clear();
            foreach (var game in steam)
            {
                SteamGames.Add(game);
            }

            _readAt = DateTime.Now;
            Raise(nameof(ReadAt));
            RaiseGame();
            var o = overview.built;
            _services.Log($"Graphics page read (read only): {o.Roles.Adapters.Count} adapters, {o.Roles.Explanation} {o.Displays.Count} displays, variable refresh "
                + (o.Vrr.Assessment is null ? "unread" : "read") + $", {o.Findings.Count} findings."
                + string.Concat(o.Roles.Problems.Concat(o.Vrr.Notes).Append(overview.displayProblem ?? "").Where(p => p.Length > 0).Select(p => " " + p)));
        }
        finally
        {
            Loading = false;
        }
    }

    private void Fail(Exception error)
    {
        _services.Log("The Graphics page couldn't read this PC: " + error.Message);
        Result.Show(Tone.Warn, Loc.Get("Graphics.Failed"), Loc.Get("Graphics.FailedHint"), technical: error.Message);
        Loading = false;
    }

    // ---- the settings: offered, ticked, applied (1.0 F7-01) --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The groups from the shared reading: each offered operation (<see cref="GraphicsFunctions.Offered"/>: the loaded catalog has it, it is not held back, it changes something) under its function, in
    /// the catalog's order. What was ticked stays ticked while it can still be applied.
    /// </summary>
    private void BuildSettings()
    {
        var ticked = Groups.SelectMany(g => g.Items).Where(i => i.Included).Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var catalog = _state.Catalog ?? WindowsCatalog.Default;
        var items = GraphicsFunctions.Offered(catalog, WindowsCatalog.IsHeldBack)
            .Select(op => _state.Row(op.Id) is { } row ? new GraphicsSettingItem(row, GraphicsFunctions.Of(op.Id)!.Value) : null)
            .OfType<GraphicsSettingItem>()
            .ToList();
        foreach (var item in items)
        {
            item.Included = ticked.Contains(item.Id);
            item.IncludedChanged += () =>
            {
                Raise(nameof(SelectionSummary));
                RaiseCommands();
            };
        }

        Groups = [.. items.GroupBy(i => i.Function).OrderBy(g => g.Key).Select(g => new GraphicsSettingGroup(g.Key, [.. g]))];

        // Held back in this build: the Graphics operations of the full catalog whose switch is off. They are named with their status in the validation card, never offered here.
        var heldBack = WindowsCatalog.Full.Operations.Count(o => string.Equals(o.Category, GraphicsFunctions.Category, StringComparison.OrdinalIgnoreCase) && WindowsCatalog.IsHeldBack(o.Id));
        HeldBackText = heldBack > 0 ? Loc.Plural("Graphics.Settings.HeldBack", heldBack) : "";
        Raise(nameof(Groups));
        Raise(nameof(HasGroups));
        Raise(nameof(NoSettings));
        Raise(nameof(HeldBackText));
        Raise(nameof(HasHeldBack));
        Raise(nameof(SelectionSummary));
        RaiseCommands();
    }

    private async Task ApplyAsync()
    {
        var items = Included;
        var rows = items.Select(i => i.Row).ToList();
        if (items.Any(i => WindowsCatalog.IsHeldBack(i.Id)))
        {
            return; // never reached: a held-back operation is not offered (BuildSettings); kept so a write can't follow a switch turned off since
        }

        var ops = rows.Select(r => r.Operation).ToList();
        if (RunActions.Conflicts(_services, ops) is { Count: > 0 } conflicts)
        {
            Result.Show(Tone.Danger, Loc.Get("Optimize.Conflict"), string.Join("\n", conflicts));
            return;
        }

        var notes = new List<string>();
        if (rows.Count(r => r.NeedsRestart) is var restart and > 0)
        {
            notes.Add(Loc.Plural("Optimize.ConfirmRestart", restart));
        }

        if (rows.Any(r => r.Risk == RiskLevel.High))
        {
            notes.Add(Loc.Format("AllSettings.ConfirmHigherRisk", RunActions.Names([.. rows.Where(r => r.Risk == RiskLevel.High).Select(r => r.Name)])));
        }

        if (rows.Count(r => r.NeedsAdmin) is var admin and > 0)
        {
            notes.Add(Loc.Plural(Loc.AdminKey("Optimize.ConfirmAdmin"), admin));
        }

        if (RunActions.OutsideValueNote(rows) is { } outside)
        {
            notes.Add(outside); // OD-1
        }

        if (items.Where(i => i.PowerNote.Length > 0).Select(i => i.Name).ToList() is { Count: > 0 } power)
        {
            notes.Add(Loc.Format("Graphics.ConfirmPower", RunActions.Names(power))); // OD-6
        }

        if (!ConfirmDialog.Ask(Loc.Plural("Optimize.ConfirmTitle", rows.Count), Loc.Get("Optimize.ConfirmMessage"), [.. rows.Select(r => r.Name)], string.Join(" ", notes), Loc.Get("Optimize.Apply")))
        {
            return;
        }

        Busy = true;
        try
        {
            var (run, recorded, error) = await RunActions.ApplyWindowsAsync(_services, ops);
            var applied = run.WindowsSteps.Count(s => s.Status == WindowsOpStatus.Applied);
            var problems = run.WindowsSteps.Count(s => !s.Ok);
            var detail = string.Join("\n", RunActions.FollowUps(_services, run).Select(f => f.Text).Append(error ?? "").Where(t => t.Length > 0));
            Result.Show(problems == 0 && _services.RestoreNote.Length == 0 ? Tone.Ok : Tone.Warn,
                problems == 0 ? Loc.Plural("Optimize.ResultDone", applied) : Loc.Format("Optimize.ResultPartial", applied, problems), detail,
                recorded && error is null && RunActions.CanUndo(run) ? () => _ = UndoAsync(run) : null,
                recorded ? () => _openActivity(run.Id) : null, RunActions.Technical(_services, run), _services.RestoreNote);
            foreach (var item in items)
            {
                item.Included = false;
            }

            if (!recorded)
            {
                await _state.RefreshAsync();
            }
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task UndoAsync(SetupRun run)
    {
        if (_services.Changing || !ConfirmDialog.Ask(Loc.Get("Undo.ConfirmTitle"), Loc.Get("Undo.ConfirmMessage"), confirm: Loc.Get("Undo.Action")))
        {
            return;
        }

        Busy = true;
        try
        {
            await RunActions.UndoAndShowAsync(_services, run, Result, _openActivity);
        }
        finally
        {
            Busy = false;
        }
    }

    private void RaiseCommands()
    {
        Apply.RaiseCanExecuteChanged();
        Clear.RaiseCanExecuteChanged();
    }

    // ---- one game (1.0 F7-02, read only) -----------------------------------------------------------------------------------------------------------------------------

    private IReadOnlyList<SteamGame> ReadSteam()
    {
        try
        {
            return Mesura.Setup.Windows.Gpu.SteamGames.Read();
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            _services.Log("Graphics: Steam's library files couldn't be read: " + e.Message);
            return [];
        }
    }

    /// <summary>The program choice, starting in the chosen Steam game's folder; then the driver's answer for it, read by the command line. Nothing is written.</summary>
    private async Task ChooseGameAsync()
    {
        var dialog = new OpenFileDialog { Title = Loc.Get("Graphics.Game.DialogTitle"), Filter = Loc.Get("Graphics.Game.Filter"), CheckFileExists = true };
        if (_selectedGame is { } game && System.IO.Directory.Exists(game.Folder))
        {
            dialog.InitialDirectory = game.Folder;
        }

        if (dialog.ShowDialog() != true || !NvidiaGameProfiles.IsFullExePath(dialog.FileName))
        {
            return;
        }

        _gamePath = dialog.FileName;
        _game = null;
        GameReading = true;
        RaiseGame();
        try
        {
            var path = _gamePath;
            _game = await Task.Run(() => GraphicsReadings.ReadNvidiaGame(path));
            _services.Log($"Graphics: the NVIDIA driver profile for a game was read (read only): {_game?.Profile?.Kind.ToString() ?? "unread"}{(_game?.Failure is { } f ? $" ({f})" : "")}.");
        }
        finally
        {
            GameReading = false;
            RaiseGame();
        }
    }

    private void FailGame(Exception error)
    {
        _services.Log("Graphics: the per-game reading failed: " + error.Message);
        GameReading = false;
        _game = null;
        RaiseGame();
    }

    private void RaiseGame()
    {
        foreach (var name in new[] { nameof(GameAvailable), nameof(GameNotAvailable), nameof(GameAmdNote), nameof(GamePath), nameof(HasGame), nameof(GameProfile), nameof(GamePrograms),
            nameof(GameProgramsHeader), nameof(GameSettings), nameof(GameValidation), nameof(HasSteamGames) })
        {
            Raise(name);
        }

        ChooseGame.RaiseCanExecuteChanged();
    }

    // ---- building the cards ------------------------------------------------------------------------------------------------------------------------------

    private static string Missing => Loc.Get("System.Unavailable");

    private static InfoRow Row(string labelKey, string? value) => new(Loc.Get(labelKey), string.IsNullOrWhiteSpace(value) ? Missing : value, string.IsNullOrWhiteSpace(value));

    private static string Name(GpuAdapterFact adapter) => SystemInfoViewModel.Plain(adapter.Name) ?? adapter.PciIdentity ?? Loc.Get("Graphics.UnnamedAdapter");

    private void Build()
    {
        if (_overview is not { } o)
        {
            return;
        }

        var roles = o.Roles;
        var gamingName = roles.Gaming is { } gaming ? Name(gaming.Adapter) : null;
        Status = gamingName is not null ? Loc.Format("Graphics.StatusGaming", gamingName) : Loc.Get("Graphics.StatusUnknown");

        var cards = new List<InfoCard>
        {
            new("gaming", Glyph("IconOptimize"), Loc.Get("Graphics.GamingCard"), [],
                gamingName ?? Loc.Get(roles.Basis == GpuRoleBasis.NoHardwareAdapter ? "Graphics.NoHardware" : "Graphics.GamingUnknown"),
                Basis(roles)),
        };

        // The gaming adapter first, then the other hardware adapters, then software ones (Windows lists them in another order).
        var adapterGroups = roles.Adapters.OrderBy(e => e.Role == GpuRole.Gaming ? 0 : e.Adapter.Hardware == false ? 2 : 1).Select(entry => new InfoGroup(Name(entry.Adapter), Loc.Get($"Graphics.Role.{entry.Role}"),
        [
            Row("Graphics.Kind", Kind(entry.Adapter)),
            Row("System.Vendor", Join(" · ", entry.Adapter.Maker, entry.Adapter.PciIdentity)),
            Row("System.Driver", entry.Adapter.DriverVersion),
            Row("System.VideoMemory", entry.Adapter.DedicatedMemoryBytes is { } bytes ? Megabytes(bytes) : null),
            Row("Graphics.Rank", entry.HighPerformanceRank is { } rank ? (rank + 1).ToString(CultureInfo.CurrentCulture)
                : roles.Adapters.Count > 1 ? null : Loc.Get("Graphics.RankOnlyOne")),
            Row("Graphics.Drives", entry.DisplaysDriven is { } n ? Loc.Plural("Graphics.DisplayCount", n) : null),
        ], [])).ToList();
        if (adapterGroups.Count == 0)
        {
            adapterGroups.Add(new InfoGroup("", "", [Row("Graphics.Adapters", null)], []));
        }

        cards.Add(new InfoCard("adapters", Glyph("IconImage"), Loc.Get("Graphics.Adapters"), adapterGroups));

        var displayGroups = o.Displays.Select(d => new InfoGroup(d.Name ?? Loc.Get("System.Display"),
            d.Internal switch { true => Loc.Get("Graphics.Internal"), false => Loc.Get("Graphics.External"), _ => "" },
        [
            Row("Graphics.ConnectedTo", o.AdapterOf(d) is { } a ? Name(a.Adapter) : null),
            Row("System.RefreshRate", d.Refresh is { } r ? Hz((double)r.Numerator / r.Denominator) : null),
            Row("Graphics.HighestOffered", d.HighestOfferedHz is { } h ? Hz(h) : null),
        ], [])).ToList();
        if (displayGroups.Count == 0)
        {
            displayGroups.Add(new InfoGroup("", "", [Row("System.Display", null)], []));
        }

        cards.Add(new InfoCard("displays", Glyph("IconMonitor"), Loc.Get("System.Displays"), displayGroups));

        var vrrGroups = o.Vrr.Assessment is { } vrr
            ? vrr.Displays.Select(v => new InfoGroup($"{v.Fact.Name}", v.Fact.Vendor, [Row("Graphics.VrrState", Loc.Get($"Graphics.Vrr.{v.State}"))], [])).ToList()
            : [new InfoGroup("", "", [new InfoRow(Loc.Get("Graphics.VrrState"), Loc.Get("Graphics.VrrUnread"), true)], [])];
        if (vrrGroups.Count == 0)
        {
            vrrGroups.Add(new InfoGroup("", "", [new InfoRow(Loc.Get("Graphics.VrrState"), Loc.Get("Graphics.VrrNone"), true)], []));
        }

        cards.Add(new InfoCard("vrr", Glyph("IconMonitor"), Loc.Get("Graphics.VrrCard"), vrrGroups));

        var w = o.Windows;
        cards.Add(new InfoCard("windows", Glyph("IconWindows"), Loc.Get("Graphics.WindowsCard"),
        [
            new InfoGroup("", "", [
                Row("Graphics.Scheduling", w.Scheduling is { } s ? Loc.Get($"Graphics.Scheduling.{s}") : null),
                Token("Graphics.WindowedOptimizations", w.WindowedOptimizations),
                Token("Graphics.WindowsVrr", w.VariableRefreshRate),
                Token("Graphics.AutoHdr", w.AutoHdr),

                // 1.0 F1 (F1-04): the value exactly as Windows stores it, beside the meaning given above.
                new InfoRow(Loc.Get("Graphics.RawValue"), w.Raw is { Length: > 0 } stored ? stored : Loc.Get("Graphics.RawValueNone"), w.Raw is not { Length: > 0 }),
            ], []),
        ], "", Loc.Get("Graphics.WindowsNote")));

        if (_hasNvidia)
        {
            cards.Add(NvidiaCard());
        }

        if (_hasAmd)
        {
            cards.Add(AmdCard(roles));
        }

        cards.Add(ValidationCard());

        Findings =[.. o.Findings.Select(Finding), .. _drift.Select(DriftText.Line)];
        Cards = cards;
        Deal();
        Raise(nameof(Cards));
        Raise(nameof(Findings));
        Raise(nameof(HasFindings));
        Raise(nameof(ShowEmpty));
    }

    /// <summary>
    /// The NVIDIA Base Profile card (1.0 P3): the five core settings as the driver holds them now, read only. A change is made from the command line in this version; the card says what such a change
    /// means (OD-1: a value set outside Mesura is replaced and Undo puts it back; OD-6: power, heat, battery) and that none of it is verified on a real NVIDIA card yet.
    /// </summary>
    /// <summary>
    /// 1.0 P6: each Graphics setting of Mesura Reference and Maximum with how far it is validated (OD-5, research 09-K.1), each held back until its hardware check passes in this version (since F5-02,
    /// owner decision D1, Anti-Lag too). Read only: the page offers no write, and a held-back setting is neither listed in All settings nor applied by a level.
    /// </summary>
    private static InfoCard ValidationCard()
    {
        var rows = new List<InfoRow>();
        foreach (var entry in GraphicsValidation.Entries)
        {
            var op = WindowsCatalog.Full.ById(entry.OperationId);
            var name = op is null ? entry.OperationId : Loc.Name(op);
            rows.Add(new InfoRow(name, Loc.Validation(entry), !entry.ValidatedInThisVersion));
        }

        // 1.0 F3 (F3-03): the command-line writes released before 1.0 (AMD SmartAccess Memory and FreeSync), which 1.0 changed and no hardware check has covered yet.
        foreach (var entry in GraphicsValidation.CommandLineEntries)
        {
            rows.Add(new InfoRow(Loc.Get($"Graphics.Validation.Name.{entry.OperationId}"), Loc.Validation(entry), !entry.ValidatedInThisVersion));
        }

        return new InfoCard("validation", Glyph("IconOptimize"), Loc.Get("Graphics.Validation.Card"), [new InfoGroup("", "", rows, [])], "", Loc.Get("Graphics.Validation.Note"));
    }

    private InfoCard NvidiaCard()
    {
        var baseProfile = _nvidia?.Profiles.FirstOrDefault(p => p.Kind == "base");
        var rows = DrsSettings.Core.Select(setting =>
        {
            var reading = baseProfile?.Settings.FirstOrDefault(s => string.Equals(s.Id, $"0x{setting.Id:X8}", StringComparison.OrdinalIgnoreCase));
            var value = reading switch
            {
                null => null,
                { Set: false } => Loc.Get("Graphics.Nvidia.NotSet"),
                { Set: true, Value: { } v } => setting.Describe(v),
                _ => null,
            };
            return new InfoRow(Loc.Get($"Graphics.Nvidia.Setting.{setting.Key}"), value ?? Missing, value is null);
        }).ToList();

        var status = _nvidia is null ? Loc.Get("Graphics.Nvidia.Unread")
            : _nvidia.Availability != Mesura.Platform.Windows.Gpu.NvidiaAvailability.Available ? Loc.Get("Graphics.Nvidia.NoDriver")
            : baseProfile is null || baseProfile.Problem is not null ? Loc.Get("Graphics.Nvidia.Unread")
            : _nvidia.Profiles.Any(p => p.Kind == "currentGlobal" && p.SameAsBase == false) ? Loc.Get("Graphics.Nvidia.GlobalNotBase")
            : "";
        var groups = new List<InfoGroup> { new("", "", rows, []) };
        return new InfoCard("nvidia", Glyph("IconImage"), Loc.Get("Graphics.Nvidia.Card"), groups, "",
            string.Join(" ", new[] { status, Loc.Get("Graphics.Nvidia.Note") }.Where(s => s.Length > 0)));
    }

    /// <summary>
    /// The AMD card (1.0 P4): for each GPU AMD's driver lists, Anti-Lag, the frame rate target and SmartAccess Memory as the driver holds them now, read only, with the GPU games run on marked
    /// by its PCI identity. Changes are made from the command line in this version; nothing here is verified on a real Radeon yet.
    /// </summary>
    private InfoCard AmdCard(GpuRoleAssessment roles)
    {
        string? Switch(Mesura.Platform.Windows.Gpu.AmdFeature f, int? value = null) => f.Supported switch
        {
            false => Loc.Get("Graphics.Amd.NotSupported"),
            null => null,
            _ => f.Enabled switch
            {
                true => value is { } v ? Loc.Format("Graphics.Amd.OnAt", v) : Loc.Get("Graphics.Token.On"),
                false => Loc.Get("Graphics.Token.Off"),
                _ => null,
            },
        };

        var groups = new List<InfoGroup>();
        if (_amd is { Availability: Mesura.Platform.Windows.Gpu.AmdAvailability.Available } amd)
        {
            foreach (var gpu in amd.Gpus)
            {
                var gaming = roles.Gaming is { } g && AmdGpuIdentity.Matches(gpu, g.Adapter) && amd.Gpus.Count(o => AmdGpuIdentity.Matches(o, g.Adapter)) == 1;
                InfoRow Row2(string key, string? value) => new(Loc.Get(key), value ?? Missing, value is null);
                groups.Add(new InfoGroup(SystemInfoViewModel.Plain(gpu.Name) ?? Loc.Get("Graphics.UnnamedAdapter"), gaming ? Loc.Get("Graphics.Role.Gaming") : "",
                [
                    Row2("Graphics.Amd.AntiLag", Switch(gpu.AntiLag)),
                    Row2("Graphics.Amd.Frtc", Switch(gpu.FrameRateTarget, gpu.FrameRateTargetFps)),
                    Row2("Graphics.Amd.Sam", Switch(gpu.SmartAccessMemory)),
                ], []));
            }
        }

        var status = _amd is null ? Loc.Get("Graphics.Amd.Unread") : _amd.Availability != Mesura.Platform.Windows.Gpu.AmdAvailability.Available ? Loc.Get("Graphics.Amd.NoDriver") : "";
        return new InfoCard("amd", Glyph("IconImage"), Loc.Get("Graphics.Amd.Card"), groups, "", string.Join(" ", new[] { status, Loc.Get("Graphics.Amd.Note") }.Where(s => s.Length > 0)));
    }

    private static string Basis(GpuRoleAssessment roles) => Loc.Get($"Graphics.Basis.{roles.Basis}");

    private static string Finding(GraphicsFinding finding) => finding.Code switch
    {
        GraphicsOverviewBuilder.FindingGamingGpuUnknown => Loc.Get("Graphics.Finding.gaming-gpu-unknown"),
        // The rate comes in invariant digits (59.94); it is shown in the window's own (59,94 in Russian).
        GraphicsOverviewBuilder.FindingRefreshBelowMax when finding.Values.Count == 3 && double.TryParse(finding.Values[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var hz) =>
            Loc.Format("Graphics.Finding.refresh-below-max", finding.Values[0], hz.ToString("0.##", CultureInfo.CurrentCulture), finding.Values[2]),
        _ => Loc.Format($"Graphics.Finding.{finding.Code}", [.. finding.Values]),
    };

    private static InfoRow Token(string labelKey, WindowsGraphicsToken token) =>
        new(Loc.Get(labelKey), Loc.Get($"Graphics.Token.{token}"), token is WindowsGraphicsToken.Unreadable or WindowsGraphicsToken.Unrecognized);

    private static string Kind(GpuAdapterFact a) => a.Hardware switch
    {
        false => Loc.Get("Graphics.Software"),
        null => "",
        _ => a.Integrated switch { true => Loc.Get("System.Integrated"), false => Loc.Get("System.Discrete"), _ => "" },
    };

    private static string? Join(string separator, params string?[] parts)
    {
        var present = parts.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        return present.Count == 0 ? null : string.Join(separator, present);
    }

    private static string Megabytes(ulong bytes) => (bytes / (1024 * 1024)).ToString(CultureInfo.CurrentCulture) + " " + Loc.Get("System.UnitMB");

    private static string Hz(double hz) => hz.ToString("0.##", CultureInfo.CurrentCulture) + " " + Loc.Get("System.Hz");

    private static string Glyph(string key) => Application.Current?.TryFindResource(key) as string ?? "";
}
