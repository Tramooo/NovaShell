using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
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
    private static readonly CultureInfo Culture = CultureInfo.CurrentCulture;

    public SideBar(ShellManager shellManager, AppBarScreen screen)
        : base(shellManager.AppBarManager, shellManager.ExplorerHelper, shellManager.FullScreenHelper,
               screen, AppBarEdge.Left, AppBarMode.Normal, BarWidth)
    {
        InitializeComponent();

        TaskList.ItemsSource = shellManager.Tasks.GroupedWindows;
        TrayList.ItemsSource = shellManager.NotificationArea.AllIcons;

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => UpdateClock();
        _clockTimer.Start();
        UpdateClock();
    }

    public void AttachWorkspaces(WindowManager manager)
    {
        Workspaces.Attach(manager);
        Workspaces.Visibility = Visibility.Visible;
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

    private void LauncherButton_Click(object sender, RoutedEventArgs e) => App.Instance.ToggleLauncher();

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

    private void QuickButton_Click(object sender, RoutedEventArgs e) => App.Instance.ToggleQuick();

    public void ShowUnseen(bool unseen) => UnseenDot.Visibility = unseen ? Visibility.Visible : Visibility.Collapsed;

    private void PowerButton_Click(object sender, RoutedEventArgs e) => App.Instance.ToggleSession();

    private void Clock_Click(object sender, MouseButtonEventArgs e) => App.Instance.ToggleDashboard();
}
