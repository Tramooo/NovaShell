using System.Collections.Specialized;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using ManagedShell.AppBar;
using NovaShell.Tiling;

namespace NovaShell.Services;

/// <summary>Sa se un gioco è a schermo intero, anche mentre si usa un altro schermo.</summary>
public sealed class GameWatcher : IDisposable
{
    /// <summary>Programmi che vanno a schermo intero senza essere giochi.</summary>
    private static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "opera", "brave", "vivaldi", "zen", "arc", "msedgewebview2",
        "vlc", "mpc-hc", "mpc-hc64", "mpc-be", "mpc-be64", "potplayermini64", "mpv", "wmplayer", "video.ui", "microsoft.media.player", "plex",
        "explorer", "applicationframehost", "lockapp", "spotify", "discord", "powerpnt", "obs64", "photos",
        "vmconnect", "mstsc", "vmware", "virtualboxvm", "windowsterminal", "code", "claude", "steamwebhelper",
    };

    private readonly FullScreenHelper _fullScreen;
    private bool _queued;

    /// <summary>La finestra del gioco; zero se non ce n'è.</summary>
    public IntPtr Game { get; private set; }

    public bool IsPlaying => Game != IntPtr.Zero;

    public event Action? Changed;

    public GameWatcher(FullScreenHelper fullScreen)
    {
        _fullScreen = fullScreen;
        _fullScreen.FullScreenApps.CollectionChanged += OnAppsChanged;
        Game = Find();
    }

    private void OnAppsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Lo stesso programma può essere tolto e rimesso subito: si guarda com'è finita
        if (_queued) return;
        _queued = true;
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            _queued = false;
            IntPtr game = Find();
            if (game == Game) return;
            Game = game;
            Changed?.Invoke();
        }, DispatcherPriority.Background);
    }

    private IntPtr Find() => _fullScreen.FullScreenApps.Where(a => !a.screen.IsVirtualScreen).Select(a => a.hWnd).FirstOrDefault(IsGame);

    private static bool IsGame(IntPtr window)
    {
        uint id = NativeWindows.ProcessOf(window);
        if (id == 0 || id == Environment.ProcessId) return false;
        try
        {
            using var process = Process.GetProcessById((int)id);
            return !NotGames.Contains(process.ProcessName);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false; // si è appena chiuso
        }
    }

    public void Dispose() => _fullScreen.FullScreenApps.CollectionChanged -= OnAppsChanged;
}
