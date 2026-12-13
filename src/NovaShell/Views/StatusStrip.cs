using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NovaShell.Controls;
using NovaShell.Services;

namespace NovaShell.Views;

/// <summary>
/// I controlli di Windows nella barra: lingua della tastiera, rete, Bluetooth, volume e batteria. Clic per aprirli,
/// clic destro per le impostazioni; sul volume la rotellina lo regola.
/// </summary>
public sealed class StatusStrip : StackPanel
{
    private readonly Button _keyboard, _network, _bluetooth, _volume, _battery;
    private SystemStatus? _status;

    /// <summary>Clic su un'icona che ha un riquadro, con l'altezza dell'icona sullo schermo.</summary>
    public event Action<Popout, int>? Clicked;

    public StatusStrip()
    {
        _keyboard = Add("ms-settings:typing", KeyboardLayouts.Next); // in "Impostazioni avanzate" si sceglie quella predefinita
        var code = (TextBlock)_keyboard.Content;
        code.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        (code.FontSize, code.FontWeight) = (11, FontWeights.SemiBold);
        _network = Add("ms-settings:network-status", Popout.Network);
        _bluetooth = Add("ms-settings:bluetooth", Popout.Bluetooth);
        _volume = Add("ms-settings:sound", Popout.Volume);
        _battery = Add("ms-settings:powersleep", Popout.Battery);
        _volume.MouseWheel += (_, e) =>
        {
            _status?.ChangeVolume(Math.Sign(e.Delta) * 0.02);
            e.Handled = true;
        };
    }

    public void Attach(SystemStatus status)
    {
        _status = status;
        status.Changed += Update;
        Unloaded += (_, _) => status.Changed -= Update; // la barra si ricrea quando cambia la cornice
        Update();
    }

    private Button Add(string settingsPage, Popout kind)
    {
        Button button = null!;
        button = Add(settingsPage, () => Clicked?.Invoke(kind, (int)button.PointToScreen(new Point(0, button.ActualHeight / 2)).Y));
        return button;
    }

    private Button Add(string settingsPage, Action click)
    {
        void OpenSettings() => Process.Start(new ProcessStartInfo(settingsPage) { UseShellExecute = true });
        var button = Ui.Button(Ui.Icon("", 15), click, "BarButton");
        (button.Width, button.Height, button.Margin) = (28, 28, new Thickness(0, 1, 0, 1));
        button.MouseRightButtonUp += (_, _) => OpenSettings();
        Children.Add(button);
        return button;
    }

    private static void Show(Button button, string? glyph, string toolTip, bool on = true)
    {
        button.Visibility = glyph == null ? Visibility.Collapsed : Visibility.Visible;
        if (glyph == null) return;
        ((TextBlock)button.Content).Text = glyph;
        ((TextBlock)button.Content).Opacity = on ? 1 : 0.45;
        button.ToolTip = toolTip;
    }

    private void Update()
    {
        var status = _status!;
        Show(_keyboard, status.Keyboard?.code, Lang.T("Tastiera: ", "Keyboard: ") + status.Keyboard?.name
            + Lang.T("\nClic per cambiare, clic destro per le impostazioni", "\nClick to switch, right-click for settings"));

        var (kind, bars, name) = status.Network;
        Show(_network, kind switch
        {
            NetworkKind.Cable => "",
            NetworkKind.WiFi => bars switch { <= 1 => "", 2 => "", 3 => "", _ => "" },
            _ => "",
        }, kind == NetworkKind.None ? Lang.T("Internet non disponibile", "No internet") : name ?? Lang.T("Connesso", "Connected"),
            on: kind != NetworkKind.None);

        Show(_bluetooth, status.Bluetooth == null ? null : "",
            status.Bluetooth == true ? "Bluetooth" : Lang.T("Bluetooth spento", "Bluetooth off"), on: status.Bluetooth == true);

        if (status.Volume is var (level, muted))
            Show(_volume, muted ? "" : level switch { 0 => "", < 0.34 => "", < 0.67 => "", _ => "" },
                Lang.T("Volume", "Volume") + " " + level.ToString("P0", Lang.Culture) + (muted ? Lang.T(" (muto)", " (muted)") : ""), on: !muted);
        else Show(_volume, "", Lang.T("Nessuna uscita audio", "No audio output"), on: false);

        if (status.Battery is var (percent, charging))
        {
            int step = percent / 10;
            char glyph = (step, charging) switch
            {
                (10, false) => '',
                (10, true) => '',
                (9, true) => '',
                (_, false) => (char)('' + step),
                _ => (char)('' + step),
            };
            Show(_battery, glyph.ToString(), Lang.T("Batteria", "Battery") + " " + (percent / 100.0).ToString("P0", Lang.Culture));
        }
        else Show(_battery, null, "");
    }
}
