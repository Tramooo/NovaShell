using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ManagedShell.AppBar;
using NovaShell.Services;

namespace NovaShell.Views;

/// <summary>Volume e, se lo schermo lo permette, luminosità.</summary>
public partial class LevelsView : UserControl, IDrawerContent
{
    public const double Length = 280, DepthOne = 72, DepthTwo = 124;

    private readonly AudioService _audio = new();
    private readonly BrightnessService _brightness;
    private readonly DispatcherTimer _timer;
    private bool _muted;

    public event Action? CloseRequested { add { } remove { } }

    /// <summary>Lo schermo permette di regolare la luminosità: serve spazio per il secondo cursore.</summary>
    public event Action? BrightnessFound;

    public LevelsView(AppBarScreen screen)
    {
        _brightness = new BrightnessService(screen.HMonitor, screen.Primary);
        InitializeComponent();
        VolumeSlider.Changed += level =>
        {
            _audio.SetLevel(level);
            RefreshVolume();
        };
        BrightnessSlider.Changed += level =>
        {
            _brightness.Set(level);
            ShowBrightness(level);
        };

        // Segue i cambi fatti altrove, per esempio con i tasti della tastiera
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => RefreshVolume();
        _ = RefreshBrightness();
    }

    public void OnOpened()
    {
        _audio.Connect();
        RefreshVolume();
        _ = RefreshBrightness();
        _timer.Start();
    }

    public void OnClosed() => _timer.Stop();

    public void RefreshVolume()
    {
        var state = _audio.Read();
        VolumeSlider.IsEnabled = MuteButton.IsEnabled = state != null;
        ToolTip = state == null ? Lang.T("Nessuna uscita audio", "No audio output") : null;
        if (state is not var (level, muted))
        {
            VolumeSlider.Value = 0;
            VolumeText.Text = "–";
            VolumeIcon.Text = "";
            return;
        }

        _muted = muted;
        if (!VolumeSlider.IsMouseCaptured) VolumeSlider.Value = level;
        VolumeSlider.Opacity = muted ? 0.45 : 1;
        VolumeText.Text = level.ToString("P0", Lang.Culture);
        VolumeIcon.Text = muted ? "" : level switch
        {
            0 => "",
            < 0.34 => "",
            < 0.67 => "",
            _ => "",
        };
    }

    private void Mute_Click(object sender, RoutedEventArgs e)
    {
        _audio.SetMuted(!_muted);
        RefreshVolume();
    }

    private async Task RefreshBrightness()
    {
        if (await _brightness.ReadAsync() is not { } level) return;
        if (Brightness.Visibility != Visibility.Visible)
        {
            Brightness.Visibility = Visibility.Visible;
            BrightnessFound?.Invoke();
        }
        if (BrightnessSlider.IsMouseCaptured) return;
        BrightnessSlider.Value = level;
        ShowBrightness(level);
    }

    private void ShowBrightness(double level) => BrightnessText.Text = level.ToString("P0", Lang.Culture);
}
