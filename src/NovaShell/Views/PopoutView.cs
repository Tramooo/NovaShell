using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using NovaShell.Controls;
using NovaShell.Services;
using Windows.Devices.Radios;

namespace NovaShell.Views;

public enum Popout { Network, Bluetooth, Volume, Battery }

/// <summary>Il riquadro che si apre accanto a un'icona della barra: rete, Bluetooth, volume o batteria.</summary>
public sealed class PopoutView : UserControl, IDrawerContent
{
    public const double Depth = 310;
    private const double MostHeight = 680;

    private readonly SystemStatus _status;
    private readonly RadioService _radios = new();
    private readonly StackPanel _page = new() { Margin = new Thickness(12, 8, 14, 8) };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private Action? _refresh; // quello che cambia mentre il riquadro è aperto
    private bool _open;
    private int _shown; // cresce a ogni riquadro: le letture lente di quello prima si scartano

    public event Action? CloseRequested;

    /// <summary>Il contenuto è cambiato e gli serve un'altra altezza.</summary>
    public event Action? Resized;

    public Popout Kind { get; private set; }

    public PopoutView(SystemStatus status)
    {
        _status = status;
        var scroll = new ScrollViewer { Content = _page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        scroll.Resources.Add(typeof(ScrollBar), new Style(typeof(ScrollBar), (Style)FindResource("SlimScrollBar")));
        Content = scroll;
        _timer.Tick += (_, _) => _refresh?.Invoke();
    }

    public double NeededHeight
    {
        get
        {
            _page.UpdateLayout(); // senza, dopo aver cambiato un elenco WPF ridarebbe la misura di prima
            _page.Measure(new Size(Depth, double.PositiveInfinity));
            return Math.Min(MostHeight, _page.DesiredSize.Height);
        }
    }

    public void Show(Popout kind)
    {
        Kind = kind;
        _shown++;
        _page.Children.Clear();
        _refresh = null;
        switch (kind)
        {
            case Popout.Network: BuildNetwork(); break;
            case Popout.Bluetooth: BuildBluetooth(); break;
            case Popout.Volume: BuildVolume(); break;
            case Popout.Battery: BuildBattery(); break;
        }
        _refresh?.Invoke();
    }

    public void OnOpened()
    {
        if (_open) return;
        _open = true;
        _timer.Start();
        _status.Changed += OnStatusChanged;
    }

    public void OnClosed()
    {
        _open = false;
        _timer.Stop();
        _status.Changed -= OnStatusChanged;
    }

    private void OnStatusChanged()
    {
        if (Kind is Popout.Volume or Popout.Battery) _refresh?.Invoke();
    }

    // ---------- Rete ----------

    private void BuildNetwork()
    {
        var radio = Header(Lang.T("Rete", "Network"), "ms-settings:network-status", RadioKind.WiFi);
        var (name, state) = Summary();
        var address = Line(Lang.T("Indirizzo", "Address"));
        var speed = Line(Lang.T("Velocità", "Link speed"));
        var down = Line(Lang.T("In arrivo", "Download"));
        var up = Line(Lang.T("In uscita", "Upload"));
        Open(Lang.T("Reti disponibili", "Available networks"), "ms-availablenetworks:");

        int shown = _shown;
        bool busy = false;
        NetworkDetails? before = null;
        _refresh = async () =>
        {
            if (busy) return;
            busy = true;
            var now = await Task.Run(NetworkDetails.Read);
            busy = false;
            if (shown != _shown) return;
            var (kind, _, network) = _status.Network;
            name.Text = kind == NetworkKind.None ? Lang.T("Non connesso", "Not connected") : network ?? Lang.T("Connesso", "Connected");
            state.Text = kind switch
            {
                NetworkKind.Cable => Lang.T("Via cavo", "Wired"),
                NetworkKind.WiFi => "Wi-Fi",
                _ => Lang.T("Internet non disponibile", "No internet"),
            };
            address.Text = now?.Address ?? "–";
            speed.Text = now is { LinkSpeed: > 0 } ? Amount(now.LinkSpeed, "bit/s", 1000) : "–";
            bool same = now != null && before?.Id == now.Id;
            double seconds = same ? Math.Max(0.2, (now!.Time - before!.Time).TotalSeconds) : 1;
            down.Text = same ? Amount(Math.Max(0, now!.Received - before!.Received) / seconds, "B/s", 1024) : "–";
            up.Text = same ? Amount(Math.Max(0, now!.Sent - before!.Sent) / seconds, "B/s", 1024) : "–";
            before = now;
        };
        _ = RefreshRadio(radio, RadioKind.WiFi);
    }

    private static string Amount(double value, string unit, double step)
    {
        string[] prefixes = ["", "k", "M", "G", "T"];
        int i = 0;
        for (; value >= step && i < prefixes.Length - 1; i++) value /= step;
        return value.ToString(value >= 10 || i == 0 ? "0" : "0.#", Lang.Culture) + " " + prefixes[i] + unit;
    }

    // ---------- Bluetooth ----------

    private void BuildBluetooth()
    {
        var radio = Header("Bluetooth", "ms-settings:bluetooth", RadioKind.Bluetooth);
        var list = new StackPanel();
        var message = Ui.Text(Lang.T("Cerco i dispositivi…", "Looking for devices…"), 12, "SubtleTextBrush");
        message.Margin = new Thickness(6, 4, 6, 6);
        list.Children.Add(message);
        _page.Children.Add(list);
        Open(Lang.T("Aggiungi un dispositivo", "Add a device"), "ms-settings:bluetooth");

        int shown = _shown, ticks = 0;
        bool busy = false;
        List<BluetoothDeviceInfo>? last = null;
        _refresh = async () =>
        {
            if (busy || ticks++ % 4 != 0) return;
            busy = true;
            var devices = await BluetoothDeviceInfo.PairedAsync();
            busy = false;
            if (shown != _shown || (last != null && last.SequenceEqual(devices))) return;
            last = devices;
            list.Children.Clear();
            if (devices.Count == 0)
            {
                message.Text = Lang.T("Nessun dispositivo associato", "No paired devices");
                list.Children.Add(message);
            }
            foreach (var device in devices)
                list.Children.Add(Item("", device.Name, device.Connected ? Lang.T("Connesso", "Connected") : null, device.Connected, null));
            if (_open) Resized?.Invoke();
        };
        _ = RefreshRadio(radio, RadioKind.Bluetooth);
    }

    // ---------- Volume ----------

    private void BuildVolume()
    {
        Header(Lang.T("Volume", "Volume"), "ms-settings:sound");
        var glyph = Ui.Icon("", 16);
        var mute = Ui.Button(glyph, _status.ToggleMute);
        mute.Padding = new Thickness(9);
        mute.ToolTip = Lang.T("Muto", "Mute");
        var percent = Ui.Text("", 12, "SubtleTextBrush");
        (percent.Width, percent.TextAlignment) = (40, TextAlignment.Right);
        var slider = new Slider
        {
            Maximum = 1, SmallChange = 0.02, LargeChange = 0.1, IsMoveToPointEnabled = true, Focusable = false,
            VerticalAlignment = VerticalAlignment.Center, Style = (Style)FindResource("SlimSlider"), Margin = new Thickness(4, 0, 0, 0),
        };
        bool updating = false;
        slider.ValueChanged += (_, e) =>
        {
            if (!updating) _status.SetVolume(e.NewValue);
        };
        var row = new DockPanel();
        DockPanel.SetDock(mute, Dock.Left);
        DockPanel.SetDock(percent, Dock.Right);
        foreach (var child in new UIElement[] { mute, percent, slider }) row.Children.Add(child);
        row.MouseWheel += (_, e) => _status.ChangeVolume(Math.Sign(e.Delta) * 0.02);
        _page.Children.Add(Ui.Card(row, new Thickness(6, 8, 14, 8)));

        var mixer = new StackPanel();
        var mixerCard = Ui.Card(mixer, new Thickness(6, 6, 14, 6));
        mixerCard.Margin = new Thickness(0, 8, 0, 0);
        _page.Children.Add(mixerCard);

        var outputs = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        _page.Children.Add(outputs);
        Open(Lang.T("Uscita di ogni app", "Output of each app"), "ms-settings:apps-volume");

        List<AudioOutput>? last = null;
        List<string>? lastApps = null;
        var rows = new List<Action<AppSound>>();
        _refresh = () =>
        {
            var apps = AppVolumes.Read();
            var paths = apps.Select(a => a.Path).ToList();
            bool changes = lastApps != null && lastApps.Count != paths.Count;
            if (lastApps == null || !lastApps.SequenceEqual(paths))
            {
                lastApps = paths;
                rows.Clear();
                mixer.Children.Clear();
                foreach (var app in apps)
                {
                    var (line, update) = MixerRow(app);
                    mixer.Children.Add(line);
                    rows.Add(update);
                }
                mixerCard.Visibility = apps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            for (int i = 0; i < apps.Count; i++) rows[i](apps[i]);

            var (level, muted) = _status.Volume ?? (0, false);
            row.IsEnabled = _status.Volume != null;
            updating = true;
            slider.Value = level;
            updating = false;
            slider.Opacity = muted ? 0.45 : 1;
            percent.Text = _status.Volume == null ? "–" : level.ToString("P0", Lang.Culture);
            glyph.Text = muted || _status.Volume == null ? "" : "";

            var found = AudioService.Outputs();
            if (last != null && last.SequenceEqual(found))
            {
                if (changes && _open) Resized?.Invoke();
                return;
            }
            bool grows = changes || (last != null && last.Count != found.Count);
            last = found;
            outputs.Children.Clear();
            if (found.Count == 0)
            {
                var none = Ui.Text(Lang.T("Nessuna uscita audio", "No audio output"), 12, "SubtleTextBrush");
                none.Margin = new Thickness(6, 0, 6, 4);
                outputs.Children.Add(none);
            }
            foreach (var output in found)
            {
                outputs.Children.Add(Item("", output.Name, null, output.IsDefault, output.IsDefault ? null : () =>
                {
                    AudioService.Use(output.Id);
                    _status.ReconnectAudio();
                    _refresh?.Invoke();
                }));
            }
            if (grows && _open) Resized?.Invoke();
        };
    }

    /// <summary>Un programma: l'icona lo rende muto, il cursore ne regola il volume.</summary>
    /// <returns>La riga e come aggiornarla con i valori appena letti.</returns>
    private (FrameworkElement line, Action<AppSound> update) MixerRow(AppSound app)
    {
        FrameworkElement picture = AppVolumes.IconOf(app) is { } icon ? new Image { Source = icon, Width = 20, Height = 20 } : Ui.Icon("\uE7F4", 16);
        picture.Width = 20;
        if (picture is Image) RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        Action<AppSound>? update = null;
        var mute = Ui.Button(picture, () =>
        {
            app.ToggleMute();
            update!(app);
        });
        mute.Padding = new Thickness(7);
        var name = Ui.Text(app.Name, 12);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.ToolTip = app.Name;
        var percent = Ui.Text("", 11, "SubtleTextBrush");
        DockPanel.SetDock(percent, Dock.Right);
        var slider = new Slider
        {
            Maximum = 1, SmallChange = 0.02, LargeChange = 0.1, IsMoveToPointEnabled = true, Focusable = false,
            Style = (Style)FindResource("SlimSlider"), Height = 20,
        };
        bool updating = false;
        slider.ValueChanged += (_, e) =>
        {
            if (updating) return;
            app.SetLevel(e.NewValue);
            update!(app);
        };
        slider.MouseWheel += (_, e) =>
        {
            slider.Value += Math.Sign(e.Delta) * 0.02;
            e.Handled = true; // non deve anche scorrere il riquadro
        };
        var line = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
        DockPanel.SetDock(mute, Dock.Left);
        line.Children.Add(mute);
        line.Children.Add(new StackPanel
        {
            Margin = new Thickness(6, 0, 0, 0),
            Children = { new DockPanel { Children = { percent, name } }, slider },
        });
        update = now =>
        {
            app = now;
            updating = true;
            slider.Value = now.Level;
            updating = false;
            picture.Opacity = slider.Opacity = now.IsMuted ? 0.45 : 1;
            percent.Text = now.IsMuted ? Lang.T("Muto", "Muted") : now.Level.ToString("P0", Lang.Culture);
            mute.ToolTip = now.IsMuted ? Lang.T("Riattiva l'audio", "Unmute") : Lang.T("Muto", "Mute");
        };
        return (line, update);
    }

    // ---------- Batteria ----------

    private void BuildBattery()
    {
        Header(Lang.T("Batteria", "Battery"), "ms-settings:powersleep");
        var (percent, state) = Summary();
        percent.FontSize = 26;
        Open(Lang.T("Risparmio energia", "Energy saver"), "ms-settings:batterysaver");
        _refresh = () =>
        {
            if (_status.Battery is not var (value, charging)) return;
            percent.Text = (value / 100.0).ToString("P0", Lang.Culture);
            state.Text = charging ? (value == 100 ? Lang.T("Carica, collegata alla corrente", "Charged, plugged in") : Lang.T("Collegata alla corrente", "Plugged in"))
                : SystemStatus.BatteryLeft is { } left
                    ? Lang.T($"Ancora {(int)left.TotalHours} h {left.Minutes} min circa", $"About {(int)left.TotalHours} h {left.Minutes} min left")
                    : Lang.T("In uso", "On battery");
        };
    }

    // ---------- Pezzi ----------

    /// <summary>Titolo con la rotella delle impostazioni e, per Wi-Fi e Bluetooth, l'interruttore.</summary>
    private CheckBox Header(string title, string settingsPage, RadioKind? radio = null)
    {
        var header = new DockPanel { Margin = new Thickness(6, 0, 0, 8), Height = 34 };
        var gear = Ui.Button(Ui.Icon("", 13, "SubtleTextBrush"), () => OpenSettings(settingsPage));
        gear.Padding = new Thickness(9);
        gear.ToolTip = Lang.T("Impostazioni di Windows", "Windows settings");
        DockPanel.SetDock(gear, Dock.Right);
        header.Children.Add(gear);

        var power = new CheckBox { Style = (Style)FindResource("Switch"), Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        if (radio is { } kind)
        {
            power.Click += async (_, _) =>
            {
                await _radios.SetAsync(kind, power.IsChecked == true);
                await RefreshRadio(power, kind);
            };
            DockPanel.SetDock(power, Dock.Right);
            header.Children.Add(power);
        }
        header.Children.Add(Ui.Text(title, 15, "AccentBrush", bold: true));
        _page.Children.Add(header);
        return power;
    }

    private async Task RefreshRadio(CheckBox power, RadioKind kind)
    {
        await _radios.RefreshAsync();
        if (_radios.IsOn(kind) is not { } on) return; // il PC non ce l'ha
        power.IsChecked = on;
        power.Visibility = Visibility.Visible;
    }

    private (TextBlock title, TextBlock detail) Summary()
    {
        var title = Ui.Text("…", 14, bold: true);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var detail = Ui.Text("…", 12, "SubtleTextBrush");
        var card = Ui.Card(new StackPanel { Children = { title, detail } }, new Thickness(16, 11, 16, 12));
        card.Margin = new Thickness(0, 0, 0, 6);
        _page.Children.Add(card);
        return (title, detail);
    }

    private TextBlock Line(string label)
    {
        var value = Ui.Text("–", 12);
        DockPanel.SetDock(value, Dock.Right);
        _page.Children.Add(new DockPanel { Margin = new Thickness(16, 4, 16, 4), Children = { value, Ui.Text(label, 12, "SubtleTextBrush") } });
        return value;
    }

    private static Button Item(string icon, string name, string? detail, bool on, Action? click)
    {
        var glyph = Ui.Icon(icon, 15, on ? "OnAccentBrush" : "AccentBrush");
        glyph.Margin = new Thickness(0, 0, 12, 0);
        var title = Ui.Text(name, 12, on ? "OnAccentBrush" : "TextBrush", bold: on);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var content = new DockPanel { Children = { glyph } };
        if (detail != null)
        {
            var state = Ui.Text(detail, 11, on ? "OnAccentBrush" : "SubtleTextBrush");
            state.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(state, Dock.Right);
            content.Children.Add(state);
        }
        content.Children.Add(title);
        var item = Ui.Button(content, () => click?.Invoke());
        item.IsHitTestVisible = click != null;
        item.Focusable = click != null;
        item.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        item.Padding = new Thickness(14, 10, 14, 10);
        item.Margin = new Thickness(0, 0, 0, 6);
        item.ToolTip = name;
        item.SetResourceReference(BackgroundProperty, on ? "AccentBrush" : "ContainerBrush");
        return item;
    }

    private void Open(string label, string settingsPage)
    {
        var button = Ui.Button(Ui.Text(label, 12), () => OpenSettings(settingsPage));
        button.Padding = new Thickness(14, 9, 14, 9);
        button.Margin = new Thickness(0, 6, 0, 0);
        button.SetResourceReference(BackgroundProperty, "ContainerHighBrush");
        _page.Children.Add(button);
    }

    private void OpenSettings(string page)
    {
        CloseRequested?.Invoke();
        Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
    }
}
