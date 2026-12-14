using System.Collections.Specialized;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ManagedShell.AppBar;
using NovaShell.Controls;
using NovaShell.Services;
using NovaShell.Tiling;

namespace NovaShell.Views;

/// <summary>Linguetta dal bordo in alto con le metriche, mentre un gioco è a schermo intero. I clic passano al gioco.</summary>
public sealed class GameStrip : Window
{
    /// <summary>Programmi che vanno a schermo intero senza essere giochi.</summary>
    private static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "opera", "brave", "vivaldi", "zen", "arc", "msedgewebview2",
        "vlc", "mpc-hc", "mpc-hc64", "mpc-be", "mpc-be64", "potplayermini64", "mpv", "wmplayer", "video.ui", "microsoft.media.player", "plex",
        "explorer", "applicationframehost", "lockapp", "spotify", "discord", "powerpnt", "obs64", "photos",
        "vmconnect", "mstsc", "vmware", "virtualboxvm", "windowsterminal", "code", "claude", "steamwebhelper",
    };

    private const double Depth = 34;

    private readonly FullScreenHelper _fullScreen;
    private readonly Func<IntPtr, ScreenFrame?> _frameOf;
    private readonly GameStats _stats = new();
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 2) };
    private readonly DrawerPanel _panel;
    private readonly TextBlock _fps, _gpu, _heat, _cpu, _memory, _down, _up, _clock;
    private readonly FrameworkElement _gpuPart, _cpuPart, _memoryPart, _networkPart, _clockPart;
    private IntPtr _game;
    private bool _queued, _measuring;

    /// <param name="frameOf">La cornice su un monitor.</param>
    public GameStrip(FullScreenHelper fullScreen, Func<IntPtr, ScreenFrame?> frameOf)
    {
        (_fullScreen, _frameOf) = (fullScreen, frameOf);
        Title = "NovaShell Metriche";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        IsHitTestVisible = false;
        UseLayoutRounding = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        (Left, Top, Width, Height) = (-32000, -32000, 10, 10); // finché non ha un posto
        FontFamily = (FontFamily)FindResource("UiFont");

        _fps = Value("000", "AccentBrush", 16);
        _fps.TextAlignment = TextAlignment.Right; // accanto alla sua etichetta, anche con due cifre
        Part(_fps, Label("FPS", after: true));
        (_gpu, _heat) = (Value("100%"), Value("00°"));
        _heat.Margin = new Thickness(6, 0, 0, 0);
        _gpuPart = Part(Label("GPU"), _gpu, _heat);
        _cpu = Value("100%");
        _cpuPart = Part(Label("CPU"), _cpu);
        _memory = Value("100%");
        _memoryPart = Part(Label("RAM"), _memory);
        (_down, _up) = (Value("00,0 MB"), Value("00,0 MB"));
        _networkPart = Part(Label("↓"), _down, Label("↑"), _up);
        _clock = Value("00:00");
        _clockPart = Part(_clock);

        _panel = new DrawerPanel(AppBarEdge.Top, _row);
        Content = _panel;

        _fullScreen.FullScreenApps.CollectionChanged += OnAppsChanged;
        Config.Changed += Follow;
        Follow();
    }

    /// <summary>Complete, solo gli FPS, nascoste. Senza un gioco davanti non si vedrebbe cosa cambia.</summary>
    public void Next()
    {
        if (_game == IntPtr.Zero) return;
        Config.Set(c => c.GameStats = c.GameStats switch
        {
            GameStatsMode.Full => GameStatsMode.Fps,
            GameStatsMode.Fps => GameStatsMode.Off,
            _ => GameStatsMode.Full,
        });
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowTools.MakeDecorative(this, clickThrough: true);
    }

    private static TextBlock Label(string text, bool after = false)
    {
        var label = Ui.Text(text, 11, "SubtleTextBrush");
        label.Margin = after ? new Thickness(5, 2, 0, 0) : new Thickness(0, 1, 5, 0);
        return label;
    }

    /// <param name="widest">Il testo più largo: la linguetta non deve cambiare misura a ogni secondo.</param>
    private TextBlock Value(string widest, string brush = "TextBrush", double size = 13)
    {
        var value = Ui.Text(widest, size, brush, bold: true);
        value.FontFamily = FontFamily;
        Typography.SetNumeralAlignment(value, FontNumeralAlignment.Tabular);
        value.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        value.MinWidth = Math.Ceiling(value.DesiredSize.Width);
        value.Text = "–";
        return value;
    }

    private FrameworkElement Part(params UIElement[] content)
    {
        var part = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(9, 0, 9, 0) };
        foreach (var element in content) part.Children.Add(element);
        _row.Children.Add(part);
        return part;
    }

    private void OnAppsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Lo stesso programma può essere tolto e rimesso subito: si guarda com'è finita
        if (_queued) return;
        _queued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _queued = false;
            Follow();
        }, DispatcherPriority.Background);
    }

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

    /// <summary>Si adegua al gioco davanti e alle impostazioni.</summary>
    private void Follow()
    {
        IntPtr before = _game;
        _game = _fullScreen.FullScreenApps.Where(a => !a.screen.IsVirtualScreen).Select(a => a.hWnd).FirstOrDefault(IsGame);

        var c = Config.Current;
        if (_game == IntPtr.Zero || c.GameStats == GameStatsMode.Off)
        {
            if (!_measuring) return;
            _measuring = false;
            _stats.Stop();
            Animate(0);
            return;
        }

        bool full = c.GameStats == GameStatsMode.Full;
        Show(_gpuPart, full && c.GameGpu);
        Show(_cpuPart, full && c.GameCpu);
        Show(_memoryPart, full && c.GameMemory);
        Show(_networkPart, full && c.GameNetwork);
        Show(_clockPart, full && c.GameClock);
        Place();
        if (_measuring && before == _game) return;

        _measuring = true;
        foreach (var value in new[] { _fps, _gpu, _heat, _cpu, _memory, _down, _up }) value.Text = "–";
        _clock.Text = DateTime.Now.ToString("HH:mm", Lang.Culture);
        IntPtr game = _game;
        _stats.Start((int)NativeWindows.ProcessOf(game), sample => Dispatcher.BeginInvoke(() =>
        {
            if (_measuring && _game == game) Update(sample);
        }));
        Show();
        Place(); // Show rimette la posizione che WPF ricordava
        Animate(1);
    }

    private static void Show(FrameworkElement part, bool on) => part.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

    private void Update(GameSample sample)
    {
        static string Percent(double? value) => value is { } v ? Math.Round(v * 100) + "%" : "–";
        static string Speed(double bytes) => bytes >= 1e6 ? (bytes / 1e6).ToString("0.0", Lang.Culture) + " MB" : Math.Round(bytes / 1e3) + " kB";

        _fps.Text = sample.Fps is { } fps ? Math.Round(fps).ToString() : "–";
        _gpu.Text = Percent(sample.Gpu);
        _heat.Text = sample.GpuTemperature is { } degrees ? Math.Round(degrees) + "°" : "";
        Show(_heat, sample.GpuTemperature != null);
        _cpu.Text = Percent(sample.Cpu);
        _memory.Text = Percent(sample.Memory);
        (_down.Text, _up.Text) = (Speed(sample.Down), Speed(sample.Up));
        _clock.Text = DateTime.Now.ToString("HH:mm", Lang.Culture);
        Place(); // anche per tornare davanti, se il gioco si è rimesso sopra
    }

    private void Place()
    {
        if (_frameOf(NativeWindows.MonitorOf(_game)) is not { } frame) return;
        var screen = frame.Screen;
        _row.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double scale = frame.Scale;
        int width = (int)Math.Ceiling((_row.DesiredSize.Width + 10 + 2 * DrawerPanel.Radius) * scale);
        int height = (int)Math.Ceiling((Depth + DrawerPanel.Slack) * scale);
        int x = Config.Current.GameStatsPlace switch
        {
            GameStatsPlace.Left => screen.Bounds.Left,
            GameStatsPlace.Right => screen.Bounds.Right - width,
            _ => screen.Bounds.Left + (screen.Bounds.Width - width) / 2,
        };
        WindowTools.Place(this, WindowTools.Topmost, x, screen.Bounds.Top, width, height);
    }

    private void Animate(double to)
    {
        var animation = new DoubleAnimation(to, TimeSpan.FromMilliseconds(220 * Config.Current.AnimationScale))
        {
            EasingFunction = new CubicEase { EasingMode = to == 0 ? EasingMode.EaseIn : EasingMode.EaseOut },
        };
        if (to == 0) animation.Completed += (_, _) => { if (!_measuring) Hide(); };
        _panel.BeginAnimation(DrawerPanel.ProgressProperty, animation);
    }

    protected override void OnClosed(EventArgs e)
    {
        _fullScreen.FullScreenApps.CollectionChanged -= OnAppsChanged;
        Config.Changed -= Follow;
        _measuring = false;
        _stats.Close();
        base.OnClosed(e);
    }
}
