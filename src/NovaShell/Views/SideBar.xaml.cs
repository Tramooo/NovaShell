using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using ManagedShell;
using ManagedShell.AppBar;
using ManagedShell.Common.Helpers;
using ManagedShell.WindowsTasks;
using NovaShell.Services;
using NovaShell.Tiling;
using NotifyIcon = ManagedShell.WindowsTray.NotifyIcon;

namespace NovaShell.Views;

public partial class SideBar : AppBarWindow
{
    public const double BarWidth = 52;

    [DllImport("user32.dll")]
    private static extern int GetDoubleClickTime();

    private readonly DispatcherTimer _clockTimer;
    private readonly ICollectionView _windows;
    private WindowManager? _manager;
    private bool _overview;

    /// <summary>I pannelli dello schermo di questa barra.</summary>
    public Drawers? Drawers { get; set; }

    private static CultureInfo Culture => Lang.Culture;

    public SideBar(ShellManager shellManager, AppBarScreen screen, SystemStatus status)
        : base(shellManager.AppBarManager, shellManager.ExplorerHelper, shellManager.FullScreenHelper,
               screen, AppBarEdge.Left, AppBarMode.Normal, BarWidth)
    {
        InitializeComponent();

        // Solo le finestre di questo schermo: seguono anche gli spostamenti da uno all'altro
        var windows = shellManager.Tasks.CreateGroupedWindowsCollection();
        var shown = windows.Filter;
        windows.Filter = w => shown?.Invoke(w) != false && ((ApplicationWindow)w).HMonitor == screen.HMonitor
                              && _manager?.BelongsInBar(((ApplicationWindow)w).Handle) != false;
        if (windows is ICollectionViewLiveShaping { CanChangeLiveFiltering: true } live)
        {
            live.LiveFilteringProperties.Add(nameof(ApplicationWindow.HMonitor));
            live.IsLiveFiltering = true;
        }
        TaskList.ItemsSource = _windows = windows;

        Status.Attach(status);
        Status.Clicked += (kind, anchor) => Drawers?.TogglePopout(kind, anchor);
        if (screen.Primary) // come fa Windows, le icone dei programmi stanno su uno schermo solo
        {
            WindowsIcons.ItemsSource = IconsWhere(shellManager, SystemStatus.IsWindowsIcon);
            var apps = IconsWhere(shellManager, SystemStatus.IsAppIcon);
            AppIcons.ItemsSource = apps;
            void ShowPill() => AppsPill.Visibility = apps.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
            ((INotifyCollectionChanged)apps).CollectionChanged += (_, _) => ShowPill();
            ShowPill();
        }

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => UpdateClock();
        _clockTimer.Start();
        UpdateClock();
    }

    private static ListCollectionView IconsWhere(ShellManager shell, Predicate<NotifyIcon> filter)
    {
        var view = new ListCollectionView(shell.NotificationArea.TrayIcons) { Filter = icon => filter((NotifyIcon)icon) };
        view.LiveFilteringProperties.Add(nameof(NotifyIcon.IsHidden));
        view.LiveFilteringProperties.Add(nameof(NotifyIcon.Title));
        view.IsLiveFiltering = true;
        return view;
    }

    public void AttachWorkspaces(WindowManager manager, ScreenSpace space)
    {
        _manager = manager;
        Workspaces.Attach(manager, space);
        Workspaces.Visibility = Visibility.Visible;

        void Update()
        {
            bool open = manager.IsAsideOpen(space), overview = manager.IsOverviewOpen(space);
            // Le finestre del workspace in cui si va erano già comparse, ma fuori dall'elenco
            if (overview || _overview) _windows.Refresh();
            _overview = overview;
            AsideButton.Visibility = manager.HasAside ? Visibility.Visible : Visibility.Collapsed;
            AsideButton.SetResourceReference(BackgroundProperty, open ? "AccentBrush" : "ContainerBrush");
            AsideIcon.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, open ? "OnAccentBrush" : "AccentBrush");
        }
        AsideButton.Click += (_, _) => manager.ToggleAside(space);
        manager.Changed += Update;
        Closed += (_, _) => manager.Changed -= Update;
        Update();
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        Hours.Text = now.ToString("HH", Culture);
        Minutes.Text = now.ToString("mm", Culture);
        DayName.Text = now.ToString("ddd", Culture);
        DayNumber.Text = now.Day.ToString(Culture);
        ClockPill.ToolTip = now.ToString("D", Culture);
    }

    /// <summary>
    /// Lo schermo resta quello con cui è nata: se cambia davvero, App rifà la cornice. ManagedShell invece rilegge il principale subito,
    /// e mentre un gioco prende il controllo del monitor riceve uno schermo finto, grande quanto tutti insieme.
    /// </summary>
    protected override void SetScreenProperties(ScreenSetupReason reason) => UpdatePosition();

    protected override void OnSourceInitialized(object sender, EventArgs e)
    {
        base.OnSourceInitialized(sender, e);
        // Cliccando la barra la finestra attiva deve restare tale, altrimenti non si può ridurre con un clic
        WindowTools.MakeDecorative(this, clickThrough: false);
    }

    protected override void OnClosed(EventArgs e)
    {
        _clockTimer.Stop();
        base.OnClosed(e);
    }

    // ---------- Launcher ----------

    private void LauncherButton_Click(object sender, RoutedEventArgs e) => Drawers?.ToggleLauncher();

    // ---------- Finestre aperte ----------

    private static ApplicationWindow? WindowOf(object sender) =>
        (sender as FrameworkElement)?.DataContext as ApplicationWindow;

    private void TaskButton_Click(object sender, RoutedEventArgs e)
    {
        if (WindowOf(sender) is not { } window) return;

        if (window.State == ApplicationWindow.WindowState.Active && window.CanMinimize)
            window.Minimize();
        else
            window.BringToFront();
    }

    private void TaskButton_MouseUp(object sender, MouseButtonEventArgs e)
    {
        // clic con la rotellina = chiudi, come in molti window manager
        if (e.ChangedButton == MouseButton.Middle) WindowOf(sender)?.Close();
    }

    private void TaskClose_Click(object sender, RoutedEventArgs e)
    {
        // il DataContext del MenuItem è ereditato dal pulsante della finestra
        WindowOf(sender)?.Close();
    }

    // ---------- Tray ----------

    private static NotifyIcon? IconOf(object sender) =>
        (sender as FrameworkElement)?.DataContext as NotifyIcon;

    private void UpdatePlacement(object sender)
    {
        if (sender is not FrameworkElement element || IconOf(sender) is not { } icon) return;
        try
        {
            // Alcune app usano la posizione dell'icona per aprire il loro menu accanto
            var topLeft = element.PointToScreen(new Point(0, 0));
            var bottomRight = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
            // PointToScreen restituisce già pixel fisici, come vuole l'API di Windows
            icon.Placement = new ManagedShell.Interop.NativeMethods.Rect
            {
                Left = (int)topLeft.X,
                Top = (int)topLeft.Y,
                Right = (int)bottomRight.X,
                Bottom = (int)bottomRight.Y,
            };
        }
        catch (InvalidOperationException)
        {
            // elemento non ancora collegato alla finestra
        }
    }

    private void TrayIcon_MouseDown(object sender, MouseButtonEventArgs e)
    {
        UpdatePlacement(sender);
        IconOf(sender)?.IconMouseDown(e.ChangedButton, MouseHelper.GetCursorPositionParam(), GetDoubleClickTime());
        e.Handled = true;
    }

    private void TrayIcon_MouseUp(object sender, MouseButtonEventArgs e)
    {
        IconOf(sender)?.IconMouseUp(e.ChangedButton, MouseHelper.GetCursorPositionParam(), GetDoubleClickTime());
        e.Handled = true;
    }

    private void TrayIcon_MouseEnter(object sender, MouseEventArgs e)
    {
        UpdatePlacement(sender);
        IconOf(sender)?.IconMouseEnter(MouseHelper.GetCursorPositionParam());
    }

    private void TrayIcon_MouseLeave(object sender, MouseEventArgs e) =>
        IconOf(sender)?.IconMouseLeave(MouseHelper.GetCursorPositionParam());

    private void TrayIcon_MouseMove(object sender, MouseEventArgs e) =>
        IconOf(sender)?.IconMouseMove(MouseHelper.GetCursorPositionParam());

    // ---------- Pannelli ----------

    private void QuickButton_Click(object sender, RoutedEventArgs e) => Drawers?.ToggleQuick();

    public void ShowUnseen(bool unseen) => UnseenDot.Visibility = unseen ? Visibility.Visible : Visibility.Collapsed;

    private void PowerButton_Click(object sender, RoutedEventArgs e) => Drawers?.ToggleSession();

    private void Clock_Click(object sender, MouseButtonEventArgs e) => Drawers?.ToggleDashboard();
}
