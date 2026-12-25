using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Mesura.App;

/// <summary>A page that has something to apply or start: its template is shown in the command dock while the page is open.</summary>
public interface IDockPage
{
    /// <summary>The template of the page's dock content, bound to the page's own view model; <c>null</c> when it has none.</summary>
    DataTemplate? DockTemplate { get; }
}

/// <summary>
/// The one window (0.4 "Graphite" redesign): the open page over the ambient light, and one command dock under it: the pages on the left,
/// what the open page can do on the right (its selection and its primary action), and who is running Mesura. Each page is kept alive
/// while another is shown.
/// </summary>
public partial class MainWindow : Window
{
    private readonly bool _hostedInTray;
    private readonly Services _services;
    private readonly WindowsStateModel _windows;
    private readonly ActivityViewModel _activity;
    private readonly AppsViewModel _apps;
    private readonly UpdateViewModel _update;

    /// <param name="services">The shared services (one per process, so the tray and the window agree).</param>
    /// <param name="hostedInTray">When true, closing the window hides it (the tray keeps Mesura running) instead of exiting.</param>
    private const double DockFadeHeight = 34;

    /// <summary>
    /// The page fades out over its last 34 px, where it runs into the dock. It is an opacity mask, so the page becomes transparent onto the field behind it (the one AmbientField that
    /// fills the window); the fade used to be a dark rectangle laid over the page, which did not match the lit field under the dock and showed as a band above it.
    /// </summary>
    private void UpdateDockFade()
    {
        var height = PageHost.ActualHeight;
        if (height <= 0)
        {
            return;
        }

        var edge = Math.Min(DockFadeHeight, height / 2) / height;
        var mask = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        mask.GradientStops.Add(new GradientStop(Colors.Black, 0));
        mask.GradientStops.Add(new GradientStop(Colors.Black, 1 - edge));
        mask.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
        mask.Freeze();
        PageHost.OpacityMask = mask;
    }

    public MainWindow(Services services, bool hostedInTray = false)
    {
        InitializeComponent();
        // A small or heavily scaled screen (1600x900 at 200% is 800x450 DIP) is smaller than the designed 1280x860: open inside the work area.
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        _hostedInTray = hostedInTray;
        _services = services;
        Icon = Branding.WindowIcon;
        Logo.Source = Branding.Mark;
        if (!HighContrastTheme.IsOn) // a high-contrast theme has a plain field and no fade
        {
            PageHost.SizeChanged += (_, _) => UpdateDockFade();
            UpdateDockFade();
        }
        LightField.Mode = LightField.Resolve();
        LightField.Attach(this);
        ApplyAccessState();
        Loc.Instance.LanguageChanged += ApplyAccessState;
        ApplyExperimentalNotice();
        Loc.Instance.LanguageChanged += ApplyExperimentalNotice;
        Loaded += (_, _) => OnWindowSizeChanged(this, null!);
        ActionZone.LayoutUpdated += (_, _) => FitDock();

        services.Log("Mesura ready. Everything previews before it changes anything; nothing is sent anywhere.");
        foreach (var stale in new[]
        {
            Mesura.Setup.Windows.CatalogFiles.StaleNote(Mesura.Core.Windows.WindowsCatalog.FileName, Mesura.Setup.Windows.CatalogFiles.NewSinceCopied(services.WindowsCatalog)),
            Mesura.Setup.Windows.CatalogFiles.StaleNote(Mesura.Core.Apps.AppCatalog.FileName, Mesura.Setup.Windows.CatalogFiles.NewSinceCopied(services.Apps)),
            Mesura.Setup.Windows.CatalogFiles.SetAsideNote(Mesura.Core.Windows.WindowsCatalog.FileName, services.WindowsCatalog),
            Mesura.Setup.Windows.CatalogFiles.SetAsideNote(Mesura.Core.Apps.AppCatalog.FileName, services.Apps),
        }.Where(s => s.Length > 0))
        {
            services.Log(stale);
        }

        _windows = new WindowsStateModel(services);
        _activity = new ActivityViewModel(services);
        AppsPage.DataContext = _apps = new AppsViewModel(services, OpenActivity);
        OptimizePage.DataContext = new OptimizeViewModel(services, _windows, _apps, () => ShowPage(AllSettingsPage), OpenActivity, () => ShowPage(AppsPage));
        AllSettingsPage.DataContext = new AllSettingsViewModel(services, _windows, () => ShowPage(OptimizePage), OpenActivity);
        DebloatPage.DataContext = new DebloatViewModel(services, _windows, OpenActivity);
        FirmwarePage.DataContext = new FirmwareViewModel(services);
        GraphicsPage.DataContext = new GraphicsViewModel(services, _windows, OpenActivity);
        var configurations = new ConfigurationsViewModel(services, OpenActivity);
        configurations.SavedChanged += _apps.RefreshSaved;
        BackupsPage.DataContext = new BackupsViewModel(services, new ProfilesViewModel(services, OpenActivity, _windows), configurations);
        ActivityPage.DataContext = _activity;
        ActivationPage.DataContext = new ActivationViewModel(services);
        SystemInfoPage.DataContext = new SystemInfoViewModel(services);
        PreferencesCard.DataContext = new PreferencesNotice(services.Preferences, services.Store.Root, services.Log);
        _update = new UpdateViewModel(services);
        UpdateNotice.DataContext = _update;
        SettingsPage.DataContext = new SettingsViewModel(services, _update);
        WelcomePage.DataContext = new WelcomeViewModel(
            () => ShowPage(OptimizePage), () => ShowPage(AppsPage), () => ShowPage(AllSettingsPage), () => ShowPage(DebloatPage), () => ShowPage(FirmwarePage),
            () => ShowPage(SystemInfoPage), () => ShowPage(ActivityPage));
        ShowPage(WelcomePage, record: false);
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(Loc.Instance.Culture.IetfLanguageTag);
        Loc.Instance.LanguageChanged += () => Language = System.Windows.Markup.XmlLanguage.GetLanguage(Loc.Instance.Culture.IetfLanguageTag);
        _ = _windows.RefreshAsync();
        Loaded += (_, _) => _update.Begin();
        Loaded += async (_, _) => await RecoverAsync();
    }

    private bool _recoveryDone;

    /// <summary>
    /// Once per start (0.8): runs that never finished become interrupted records, and when one left changes in place Activity opens on it and says
    /// so, with Undo beside it. Nothing else changes the PC while this reads it.
    /// </summary>
    /// <summary>
    /// 1.0 F0 (F7-03): while any experimental switch is on (MESURA_EXPERIMENTAL, read once at start like every other use of it), a notice names exactly which, in the user's language. It
    /// says nothing about whether the work they make reachable is validated: the switches don't change that, and the settings' own validation lines say how far each is.
    /// </summary>
    private void ApplyExperimentalNotice()
    {
        var on = Mesura.Core.Support.Experimental.Active();
        if (on.Count == 0)
        {
            ExperimentalNotice.Visibility = Visibility.Collapsed;
            return;
        }

        // One line that names the switches and says they aren't validated; the full statement is its accessible name and tooltip.
        var text = Loc.Format("Experimental.Notice", string.Join(", ", on));
        ExperimentalText.Text = Loc.Format("Experimental.Short", string.Join(", ", on));
        System.Windows.Automation.AutomationProperties.SetName(ExperimentalNotice, text);
        ExperimentalNotice.ToolTip = text;
        ExperimentalNotice.Visibility = Visibility.Visible;
    }

    private async System.Threading.Tasks.Task RecoverAsync()
    {
        if (_recoveryDone)
        {
            return;
        }

        _recoveryDone = true;
        Mesura.Setup.Windows.RecoveryReport report;
        using (_services.BeginChange())
        {
            try
            {
                report = await System.Threading.Tasks.Task.Run(_services.RecoverInterrupted);
            }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                _services.Log($"Unfinished runs couldn't be checked: {e.Message}");
                _activity.Result.Show(Tone.Warn, Loc.Get("Recovery.CheckFailed"), Loc.Get("Recovery.CheckFailedHint"), technical: e.Message);
                return;
            }
        }

        if (report.Recovered.Count == 0 && report.Problems.Count == 0)
        {
            return;
        }

        _activity.Load();
        var technical = report.Problems.Count > 0 ? string.Join("\n", report.Problems) : null;
        if (report.WithChanges is [var first, ..])
        {
            OpenActivity(first.Record!.Id);
            var found = report.WithChanges.Sum(r => r.Findings.InPlace + r.Findings.Other);
            var text = string.Join("\n", Mesura.Core.Setup.RecoveryWords.For([.. report.WithChanges.Select(r => r.Record!)], found)
                .Select(w => w.Count is { } count ? Loc.Plural(w.Key, count) : Loc.Get(w.Key)));
            _activity.Result.Show(Tone.Warn, Loc.Get("Recovery.Title"), text, technical: technical);
        }
        else if (report.Problems.Count > 0)
        {
            _activity.Result.Show(Tone.Warn, Loc.Get("Recovery.CheckFailed"), Loc.Get("Recovery.CheckFailedHint"), technical: technical);
        }
    }

    /// <summary>
    /// Called when the tray shows the window again after it was hidden: the PC may have changed meanwhile (the CLI, a
    /// change in Windows Settings), so the Windows state and Activity are read again. Apps aren't: that takes winget a
    /// second per app, and the page has its own refresh.
    /// </summary>
    public void RefreshOnShow()
    {
        _ = _windows.RefreshAsync();
        _activity.Load();
    }

    private void OnNavigate(object sender, RoutedEventArgs e)
    {
        UserControl? page = sender switch
        {
            _ when sender == NavOptimize => OptimizePage,
            _ when sender == NavTweaks => AllSettingsPage,
            _ when sender == NavDebloat => DebloatPage,
            _ when sender == NavFirmware => FirmwarePage,
            _ when sender == NavGraphics => GraphicsPage,
            _ when sender == NavApps => AppsPage,
            _ when sender == NavBackups => BackupsPage,
            _ when sender == NavActivation => ActivationPage,
            _ when sender == NavSystem => SystemInfoPage,
            _ when sender == NavActivity => ActivityPage,
            _ when sender == NavSettings => SettingsPage,
            _ => null,
        };
        if (page is not null)
        {
            ShowPage(page);
        }
    }

    /// <summary>Shows one page, checks its entry in the dock and hands the dock the page's actions.</summary>
    private void ShowPage(UserControl page) => ShowPage(page, record: true);

    // The pages visited, newest last, so Back returns to the one before without losing that page's state (every page is kept alive).
    private readonly List<UserControl> _history = [];
    private UserControl? _current;

    private void ShowPage(UserControl page, bool record)
    {
        if (record && _current is not null && _current != page)
        {
            _history.Add(_current);
            if (_history.Count > 24)
            {
                _history.RemoveAt(0);
            }
        }

        _current = page;
        BackButton.Visibility = _history.Count > 0 || page.DataContext is IPageBack ? Visibility.Visible : Visibility.Collapsed;
        var changed = page.Visibility != Visibility.Visible;
        foreach (var child in new UserControl[] { WelcomePage, OptimizePage, AllSettingsPage, DebloatPage, FirmwarePage, GraphicsPage, AppsPage, BackupsPage, ActivationPage, SystemInfoPage, ActivityPage, SettingsPage })
        {
            if (child != page && child.Visibility == Visibility.Visible)
            {
                (child.DataContext as IPageState)?.Leave(); // a result that went well has been seen: it doesn't wait on the page
            }
            else if (child == page && child.Visibility != Visibility.Visible)
            {
                (child.DataContext as IPageState)?.Enter();
            }

            child.Visibility = child == page ? Visibility.Visible : Visibility.Collapsed;
        }

        // The Welcome page is no entry of the dock: with it open none is checked.
        RadioButton? nav = page == WelcomePage ? null
            : page == OptimizePage ? NavOptimize
            : page == AllSettingsPage ? NavTweaks
            : page == DebloatPage ? NavDebloat
            : page == FirmwarePage ? NavFirmware
            : page == GraphicsPage ? NavGraphics
            : page == AppsPage ? NavApps
            : page == BackupsPage ? NavBackups
            : page == ActivationPage ? NavActivation
            : page == SystemInfoPage ? NavSystem
            : page == ActivityPage ? NavActivity
            : page == SettingsPage ? NavSettings
            : null;
        // The dock's entries are kept in step by hand: the ones in the "more" menu are not in the visual tree until it opens, so the
        // group's own mutual exclusion cannot reach them.
        foreach (var item in new[] { NavOptimize, NavTweaks, NavDebloat, NavFirmware, NavGraphics, NavApps, NavActivation, NavSystem, NavActivity, NavBackups, NavSettings })
        {
            var want = item == nav;
            if (item.IsChecked != want)
            {
                item.Checked -= OnNavigate;
                item.IsChecked = want;
                item.Checked += OnNavigate;
            }
        }

        NavMore.IsChecked = false;
        NavMore.Tag = page == BackupsPage || page == SettingsPage ? "active" : null;

        var template = (page as IDockPage)?.DockTemplate;
        ActionZone.ContentTemplate = template;
        ActionZone.Content = template is null ? null : page.DataContext;
        ActionDivider.Visibility = template is null ? Visibility.Collapsed : Visibility.Visible;
        ArrangeDock();

        if (changed)
        {
            Reveal(page);
        }
    }

    /// <summary>A page settles in: it fades up and rises a few pixels, 220 ms. Not at all when Windows' animation effects are off.</summary>
    private static void Reveal(UserControl page)
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            return;
        }

        var move = page.RenderTransform as TranslateTransform;
        if (move is null)
        {
            page.RenderTransform = move = new TranslateTransform();
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }

    /// <summary>
    /// A narrow window keeps the open page's name out of the dock (every item keeps its tooltip and automation name) and shortens the
    /// access label to its glyph, so the pages and their actions keep the room they need at the minimum size.
    /// </summary>
    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var compact = ActualWidth < CompactBelow;
        if (Chrome.GetCompact(Dock) != compact)
        {
            Chrome.SetCompact(Dock, compact);
            AccessText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        }

        FitDock();
    }

    /// <summary>
    /// Looks again at whether the page's buttons fit beside the page icons (<see cref="DockLayout.TwoRows"/>): after every layout of the dock, because "Update all" appearing or a longer
    /// label changes no size this window hears about. It reads sizes the layout has just computed and changes something only when the answer changes.
    /// </summary>
    private void FitDock()
    {
        var actions = ActionButtons() is { DesiredSize.Width: > 0 } buttons ? buttons.DesiredSize.Width + OneRowActionMargin : 0;
        StackDock(DockLayout.TwoRows(ActualWidth, ((FrameworkElement)NavStrip.Parent).ActualWidth, NavStrip.DesiredSize.Width, AccessButton.DesiredSize.Width, actions));
    }

    /// <summary>The buttons of the open page: every DockActions template is a Grid whose second column holds them.</summary>
    private FrameworkElement? ActionButtons()
    {
        if (ActionZone.Content is null || VisualTreeHelper.GetChildrenCount(ActionZone) == 0 || VisualTreeHelper.GetChild(ActionZone, 0) is not { } presenter
            || VisualTreeHelper.GetChildrenCount(presenter) == 0 || VisualTreeHelper.GetChild(presenter, 0) is not Grid row)
        {
            return null;
        }

        return row.Children.OfType<FrameworkElement>().FirstOrDefault(c => Grid.GetColumn(c) == 1);
    }

    /// <summary>
    /// Below <see cref="DockLayout.StackBelow"/>, or where they don't fit, the page icons no longer share a row with the page's action, so the dock takes two: the pages on top,
    /// the action (its summary and the primary button) and the access state under them. Nothing is hidden or moved behind a scroll bar.
    /// </summary>
    private void StackDock(bool stacked)
    {
        if (_dockStacked == stacked)
        {
            return;
        }

        _dockStacked = stacked;
        ArrangeDock();
    }

    /// <summary>
    /// Stacked, a page with an action keeps it on the second row with the access state; a page with none puts the access state
    /// beside the page icons instead of leaving an empty row.
    /// </summary>
    private void ArrangeDock()
    {
        var stacked = _dockStacked;
        var actionRow = stacked && ActionZone.Content is not null;
        Grid.SetRow(ActionHost, actionRow ? 1 : 0);
        Grid.SetColumn(ActionHost, actionRow ? 0 : 1);
        Grid.SetColumnSpan(ActionHost, actionRow ? 2 : 1);
        ActionHost.Margin = actionRow ? new Thickness(6, 8, 0, 2) : new Thickness(10, 0, 0, 0);
        ActionDivider.Opacity = stacked ? 0 : 1;
        ActionZone.Margin = stacked ? new Thickness(4, 0, 4, 0) : new Thickness(14, 0, 4, 0);
        Grid.SetRow(AccessButton, actionRow ? 1 : 0);
        AccessButton.Margin = actionRow ? new Thickness(2, 8, 0, 2) : new Thickness(2, 0, 0, 0);
        Grid.SetColumnSpan(NavStrip, stacked ? (actionRow ? 3 : 2) : 1);
        NavStrip.HorizontalAlignment = stacked ? HorizontalAlignment.Center : HorizontalAlignment.Left;
    }
    private bool _dockStacked;

    private const double CompactBelow = 1180;

    // The margins ArrangeDock gives the action beside the page icons (10 + 14 + 4).
    private const double OneRowActionMargin = 28;

    private void OpenActivity(string? runId)
    {
        _activity.Show(runId);
        ShowPage(ActivityPage);
    }

    /// <summary>Asks Windows for a dark title bar so the frame matches the window (Windows 10 20H1+; ignored elsewhere).</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        var dark = 1;
        _ = DwmSetWindowAttribute(handle, DwmUseImmersiveDarkMode, ref dark, sizeof(int));
        var caption = 0x000B0908; // COLORREF (0x00BBGGRR) of the background #08090B, for Windows 11's caption colour
        _ = DwmSetWindowAttribute(handle, DwmCaptionColor, ref caption, sizeof(int));
    }

    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmCaptionColor = 35;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>
    /// In tray mode, closing hides the window (the tray stays, and a run in progress carries on); Exit from the tray menu
    /// quits for real. Otherwise closing quits, except while a run is changing the PC: it finishes first, so it is recorded.
    /// </summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (_hostedInTray)
        {
            e.Cancel = true;
            Hide();
        }
        else if (_services.Changing)
        {
            e.Cancel = true;
            Dialogs.Busy();
        }

        base.OnClosing(e);
    }

    /// <summary>
    /// The dock's access button says what is true for this run: "Administrator" (the shield rests), or "No admin rights" with the way to
    /// full access: a restart where Mesura can elevate, the all-users installation in a per-user install where it never does.
    /// </summary>
    private void ApplyAccessState()
    {
        var elevated = _services.Reader.IsElevated;
        var text = elevated ? Loc.Get("Nav.Admin") : Loc.Get("Nav.Standard");
        AccessText.Text = text;
        AccessGlyph.Foreground = elevated ? (Brush)FindResource("Success") : (Brush)FindResource("Warning");
        AccessButton.ToolTip = elevated ? Loc.Get("Nav.AdminHint") : Loc.Get(Loc.AdminKey("Nav.NotElevated")) + "\n" + Loc.Get(Loc.AdminKey("Nav.RestartElevated"));
        System.Windows.Automation.AutomationProperties.SetName(AccessButton, elevated ? text : text + ". " + Loc.Get(Loc.AdminKey("Nav.RestartElevated")));
    }

    private void OnAccessClick(object sender, RoutedEventArgs e)
    {
        if (_services.Reader.IsElevated)
        {
            return;
        }

        OnRestartElevated(sender, e);
    }

    private void OnRestartElevated(object sender, RoutedEventArgs e)
    {
        if (ShellLauncher.ElevationBlockedReason is { } why)
        {
            // A per-user install never elevates: say why, and how to get full access, instead of a prompt that cannot come.
            ConfirmDialog.Tell(Loc.Get("Nav.Standard"), Loc.Format("Admin.PerUserHow", AppContext.BaseDirectory, why));
            return;
        }

        if (_services.Changing)
        {
            Dialogs.Busy();
            return;
        }

        if (ShellLauncher.RelaunchElevated(Environment.GetCommandLineArgs().Skip(1)) is { } error)
        {
            ConfirmDialog.Tell(Loc.Get("Nav.NotElevated"), error);
            return;
        }

        Application.Current.Shutdown(); // the elevated instance takes over
    }

    /// <summary>Back: close what is open on this page first, then return to the page before.</summary>
    private void OnBackClick(object sender, RoutedEventArgs e) => GoBack();

    private void GoBack()
    {
        if (_current?.DataContext is IPageBack open && open.CloseOpenDetail())
        {
            return;
        }

        while (_history.Count > 0)
        {
            var previous = _history[^1];
            _history.RemoveAt(_history.Count - 1);
            if (previous != _current)
            {
                ShowPage(previous, record: false);
                return;
            }
        }
    }

    /// <summary>The mouse's Back button goes back too.</summary>
    private void OnWindowMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1)
        {
            GoBack();
            e.Handled = true;
        }
    }

    /// <summary>The logo: back to the Welcome page from anywhere.</summary>
    private void OnHomeClick(object sender, RoutedEventArgs e) => ShowPage(WelcomePage);

    /// <summary>Ctrl+F opens All settings with its search box focused.</summary>
    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            GoBack();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ShowPage(AllSettingsPage);
            AllSettingsPage.FocusSearch();
            e.Handled = true;
        }
    }
}
