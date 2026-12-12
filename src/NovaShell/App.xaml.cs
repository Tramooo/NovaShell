using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ManagedShell;
using ManagedShell.AppBar;
using ManagedShell.Common.Helpers;
using Microsoft.Win32;
using NovaShell.Services;
using NovaShell.Tiling;
using NovaShell.Views;

namespace NovaShell;

public partial class App : Application
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    private static Mutex? _singleInstance;

    private ShellManager? _shellManager;
    private ScreenFrame? _frame;
    private WindowManager? _windows;
    private NotificationService? _notifications;
    private SettingsWindow? _settings;
    private DispatcherTimer? _colorTimer, _frameTimer;
    private (string colors, string frame, bool icons) _applied;
    /// <summary>NovaShell è al posto della taskbar, non accanto: gestisce finestre, tasto Win e colori di Windows.</summary>
    private bool _replacesTaskbar;
    private WallpaperService? _wallpaper;
    private readonly List<WallpaperWindow> _wallpaperWindows = new();
    private Drawers? _drawers;
    private HotkeyService? _hotkeys;
    private WinKeyService? _winKey;
    private bool _started;

    /// <summary>True quando NovaShell è la shell di Windows al posto di explorer.</summary>
    public static bool IsShellMode { get; private set; }

    public static App Instance => (App)Current;

    public static readonly string DataFolder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NovaShell");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Usato da restore-explorer.ps1: rimette a posto quello che una chiusura improvvisa può aver lasciato
        if (e.Args.Contains("--restore", StringComparer.OrdinalIgnoreCase))
        {
            WindowManager.ShowLeftovers();
            WindowsColors.Restore();
            TaskbarGuard.Restore();
            DesktopIcons.Show(true);
            Shutdown();
            return;
        }

        if (!BecomeSingleInstance())
        {
            Shutdown();
            return;
        }

        Directory.CreateDirectory(DataFolder);
        DispatcherUnhandledException += (_, ex) =>
        {
            Log("Errore non gestito", ex.Exception);
            ex.Handled = true; // una shell non deve morire per un errore della UI

            if (!_started)
            {
                // Avvio fallito: senza barra l'utente resterebbe davanti a uno schermo vuoto.
                ShowExplorerTaskbar();
                if (IsShellMode) RestoreExplorer();
                Environment.Exit(1);
            }
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
        {
            Log("Errore fatale", ex.ExceptionObject as Exception);
            WindowManager.ShowLeftovers();
            WindowsColors.Restore();
            ShowExplorerTaskbar();
            if (IsShellMode) RestoreExplorer();
        };
        // Uscendo dall'account la taskbar va lasciata com'era
        SessionEnding += (_, _) => ShowExplorerTaskbar();

        // --shell forza la modalità shell (utile per i test); altrimenti la deduciamo dal registro.
        IsShellMode = e.Args.Contains("--shell", StringComparer.OrdinalIgnoreCase)
                      || (EnvironmentHelper.IsAppConfiguredAsShell && GetShellWindow() == IntPtr.Zero);
        // Senza questo ManagedShell crede che ci sia explorer e non riserva lo spazio di barra e cornice.
        EnvironmentHelper.IsAppRunningAsShell = IsShellMode;
        // --beside, per lo sviluppo: accanto alla taskbar, senza toccare finestre, tasto Win e colori
        bool hideExplorerTaskbar = !IsShellMode && !e.Args.Contains("--beside", StringComparer.OrdinalIgnoreCase);

        // Avvisa Windows che la shell è pronta (alcune app aspettano questo segnale).
        if (IsShellMode) ShellHelper.SetShellReadyEvent();

        _wallpaper = new WallpaperService(); // prima delle finestre: imposta anche i colori
        if (!Config.Current.Welcomed && new WelcomeWindow().ShowDialog() != true)
        {
            if (IsShellMode) RestoreExplorer();
            Shutdown();
            return;
        }

        var config = ShellManager.DefaultShellConfig;
        _shellManager = new ShellManager(config);

        if (hideExplorerTaskbar)
        {
            TaskbarGuard.Remember();
            _shellManager.ExplorerHelper.HideExplorerTaskbar = true;
        }

        _replacesTaskbar = IsShellMode || hideExplorerTaskbar;
        Theme.SyncWindows = _replacesTaskbar && Config.Current.SyncWindows;
        if (Theme.SyncWindows) _wallpaper.ReapplyColors();
        if (IsShellMode)
        {
            ShowWallpaper();
            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        }

        _notifications = new NotificationService();
        _notifications.Changed += () => _frame?.ShowUnseen(_notifications.HasUnseen);
        if (_replacesTaskbar) _windows = new WindowManager();
        BuildFrame();
        if (Config.Current.HideDesktopIcons) DesktopIcons.Show(false);
        _started = true;

        _hotkeys = new HotkeyService();
        // Alt+Spazio: launcher
        _hotkeys.Register(ModifierKeys.Alt, Key.Space, ToggleLauncher);
        // Ctrl+Alt+Shift+E: via di fuga, chiude NovaShell e riapre explorer
        _hotkeys.Register(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift, Key.E, RestoreExplorerAndExit);
        // Ctrl+Alt+Shift+Q: chiude NovaShell
        _hotkeys.Register(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift, Key.Q, ExitShell);

        if (_replacesTaskbar)
        {
            // Senza la taskbar il menu Start è fuori posto: il tasto Win apre il launcher
            _winKey = new WinKeyService(_hotkeys, ToggleLauncher, BuildShortcuts());
        }

        if (IsShellMode)
        {
            // Explorer avvia i programmi di "Esecuzione automatica": senza di lui lo facciamo noi.
            Task.Run(StartupRunner.RunAll);
        }

        _applied = Snapshot();
        Config.Changed += ApplySettings;
    }

    private void BuildFrame()
    {
        var frame = new ScreenFrame(_shellManager!, AppBarScreen.FromPrimaryScreen());
        _frame = frame;
        if (_windows != null)
        {
            frame.AttachWorkspaces(_windows);
            frame.LayoutChanged += () => _windows?.SetArea(frame.InnerBounds, frame.Scale);
        }
        frame.Show();
        frame.ShowUnseen(_notifications!.HasUnseen);
        _drawers = new Drawers(frame, _notifications);
    }

    // ---------- Impostazioni ----------

    /// <summary>Le impostazioni che richiedono lavoro quando cambiano.</summary>
    private static (string colors, string frame, bool icons) Snapshot()
    {
        var c = Config.Current;
        return ($"{c.AutoColor} {c.Hue} {c.SyncWindows}", $"{c.FrameThickness} {c.CornerRadius} {c.Language}", c.HideDesktopIcons);
    }

    private void ApplySettings()
    {
        var now = Snapshot();
        if (now.colors != _applied.colors) Delay(ref _colorTimer, 100, () =>
        {
            Theme.SyncWindows = _replacesTaskbar && Config.Current.SyncWindows;
            if (!Theme.SyncWindows) WindowsColors.Restore();
            _wallpaper?.ReapplyColors();
        });
        if (now.frame != _applied.frame) Delay(ref _frameTimer, 250, () =>
        {
            // Barra e bordi riservano spazio a Windows: con misure nuove conviene ricrearli
            _drawers?.Close();
            _frame?.Close();
            if (_shellManager != null) BuildFrame();
            if (_settings != null) NativeWindows.Focus(WindowTools.HandleOf(_settings)); // la cornice nuova le toglie il focus
            if (IsShellMode && _wallpaper != null) ShowWallpaper(); // ha un menu, da rifare se cambia la lingua
        });
        if (now.icons != _applied.icons) DesktopIcons.Show(!now.icons);
        _applied = now;

        _winKey?.SetShortcuts(BuildShortcuts());
        _notifications?.ApplySettings();
        _windows?.ApplySettings();
    }

    /// <summary>Trascinando un cursore arrivano molti cambi: agisce quando si ferma.</summary>
    private static void Delay(ref DispatcherTimer? timer, int milliseconds, Action action)
    {
        if (timer == null)
        {
            var created = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            created.Tick += (_, _) =>
            {
                created.Stop();
                action();
            };
            timer = created;
        }
        timer.Stop();
        timer.Start();
    }

    /// <summary>Ricrea la finestra, per esempio in un'altra lingua.</summary>
    public void ReopenSettings(int page)
    {
        _settings?.Close();
        ShowSettings(page);
    }

    public void ShowSettings() => ShowSettings(0);

    private void ShowSettings(int page)
    {
        if (_settings == null)
        {
            _settings = new SettingsWindow(done => _winKey?.Capture(done) == true, () => _winKey?.CancelCapture(), page);
            _settings.Closed += (_, _) => _settings = null;
            _settings.Show();
        }
        NativeWindows.Focus(WindowTools.HandleOf(_settings));
    }

    private static void OpenTerminal()
    {
        try
        {
            Process.Start(new ProcessStartInfo("wt.exe") { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Process.Start(new ProcessStartInfo("powershell.exe") { UseShellExecute = true }); // Terminale di Windows non installato
        }
    }

    /// <summary>False se NovaShell è già aperta. Aspetta un po', perché durante un riavvio la vecchia può essere in chiusura.</summary>
    private static bool BecomeSingleInstance()
    {
        _singleInstance = new Mutex(false, @"Local\NovaShell.SingleInstance");
        try
        {
            return _singleInstance.WaitOne(TimeSpan.FromSeconds(8));
        }
        catch (AbandonedMutexException)
        {
            return true; // la vecchia istanza è terminata senza rilasciarlo: ora è nostro
        }
    }

    /// <summary>Combinazioni con il tasto Win, sul modello di Hyprland.</summary>
    private Dictionary<(ModifierKeys, Key), Action> BuildShortcuts()
    {
        const ModifierKeys none = ModifierKeys.None, shift = ModifierKeys.Shift, ctrl = ModifierKeys.Control;
        var windows = _windows!;
        var keys = new Dictionary<(ModifierKeys, Key), Action>();
        foreach (var action in ShellAction.All)
        {
            if (action.Shortcut is not { } shortcut) continue;
            keys[(shortcut.Modifiers, shortcut.Key)] = action.Id switch
            {
                "dashboard" => ToggleDashboard,
                "quick" => ToggleQuick,
                "session" => ToggleSession,
                "settings" => ShowSettings,
                "terminal" => OpenTerminal,
                "close" => windows.CloseActive,
                "maximize" => windows.ToggleMaximize,
                "float" => windows.ToggleFloating,
                "tiling" => windows.ToggleTiling,
                _ => throw new InvalidOperationException(action.Id),
            };
        }
        foreach (var (key, direction) in new[]
                 { (Key.Left, Direction.Left), (Key.Up, Direction.Up), (Key.Right, Direction.Right), (Key.Down, Direction.Down) })
        {
            keys[(none, key)] = () => windows.MoveFocus(direction);
            keys[(shift, key)] = () => windows.MoveWindow(direction);
            keys[(ctrl, key)] = () => windows.Resize(direction);
        }
        for (int i = 0; i < WindowManager.WorkspaceCount; i++)
        {
            int workspace = i;
            keys[(none, Key.D1 + i)] = () => windows.SwitchTo(workspace);
            keys[(shift, Key.D1 + i)] = () => windows.SendTo(workspace);
        }
        return keys;
    }

    public void ToggleLauncher() => _drawers?.ToggleLauncher();
    public void ToggleDashboard() => _drawers?.ToggleDashboard();
    public void ToggleQuick() => _drawers?.ToggleQuick();
    public void ToggleSession() => _drawers?.ToggleSession();

    public void ChooseWallpaper() => _wallpaper?.Choose();

    private void ShowWallpaper()
    {
        CloseWallpaper();
        foreach (var screen in AppBarScreen.FromAllScreens())
        {
            var window = new WallpaperWindow(screen, _wallpaper!);
            _wallpaperWindows.Add(window);
            window.Show();
        }
    }

    private void CloseWallpaper()
    {
        foreach (var window in _wallpaperWindows) window.Close();
        _wallpaperWindows.Clear();
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        if (_wallpaper != null) ShowWallpaper();
    });

    private void ShowExplorerTaskbar()
    {
        try
        {
            if (_shellManager?.ExplorerHelper.HideExplorerTaskbar != true) return;
            _shellManager.ExplorerHelper.HideExplorerTaskbar = false;
            TaskbarGuard.Restore();
        }
        catch (Exception ex)
        {
            Log("Taskbar di Windows non ripristinata", ex);
        }
    }

    public void ExitShell()
    {
        Config.Changed -= ApplySettings;
        Config.Flush();
        _settings?.Close();
        _colorTimer?.Stop();
        _frameTimer?.Stop();
        _notifications?.Dispose();
        if (Config.Current.HideDesktopIcons) DesktopIcons.Show(true);

        _winKey?.Dispose();
        _winKey = null;
        _hotkeys?.Dispose();
        _hotkeys = null;

        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        _windows?.Dispose();
        _windows = null;
        _drawers?.Close();
        _drawers = null;
        _frame?.Close();
        _frame = null;
        CloseWallpaper();
        _wallpaper?.Dispose();
        _wallpaper = null;

        WindowsColors.Restore();
        ShowExplorerTaskbar();
        _shellManager?.Dispose();
        _shellManager = null;

        Shutdown();
    }

    /// <summary>Cancella ogni traccia tranne la cartella del programma, che è in uso.</summary>
    public void Uninstall()
    {
        bool shell = IsShellMode;
        Autostart.RemoveAll();
        ExitShell();
        try
        {
            Directory.Delete(DataFolder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // un file ancora aperto: restano solo log e impostazioni
        }
        if (shell) RestoreExplorer();
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{Environment.ProcessPath}\"") { UseShellExecute = true });
    }

    public void RestoreExplorerAndExit()
    {
        ExitShell();
        RestoreExplorer();
    }

    private static void RestoreExplorer()
    {
        if (Process.GetProcessesByName("explorer").Length > 0) return;
        try
        {
            Process.Start(new ProcessStartInfo(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
            { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log("Impossibile avviare explorer", ex);
        }
    }

    public static void Log(string message, Exception? ex = null)
    {
        try
        {
            File.AppendAllText(Path.Combine(DataFolder, "novashell.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{(ex != null ? Environment.NewLine + ex : "")}{Environment.NewLine}");
        }
        catch
        {
            // il log non deve mai far crashare la shell
        }
    }
}
