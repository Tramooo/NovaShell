using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NovaShell.Controls;
using NovaShell.Services;

namespace NovaShell.Views;

/// <summary>Le impostazioni di NovaShell. Ogni modifica si applica subito.</summary>
public sealed class SettingsWindow : Window
{
    private readonly Func<Action<Shortcut?>, bool> _captureShortcut;
    private readonly Action _cancelCapture;
    private readonly StackPanel _nav = new();
    private readonly StackPanel _page = new() { Margin = new Thickness(24, 4, 18, 18) };
    private readonly ScrollViewer _scroll;
    private readonly (string icon, string title, Action build)[] _pages;
    private const string ResetText = "Ripristina i valori iniziali";
    private readonly TextBlock _resetLabel = Ui.Text(ResetText, 12, "SubtleTextBrush");
    private int _selected;

    /// <param name="captureShortcut">Intercetta la prossima combinazione con Win; falso se il tasto Win non è gestito da qui.</param>
    public SettingsWindow(Func<Action<Shortcut?>, bool> captureShortcut, Action cancelCapture)
    {
        _captureShortcut = captureShortcut;
        _cancelCapture = cancelCapture;
        _pages =
        [
            ("", "Aspetto", BuildAppearance),
            ("", "Finestre", BuildWindows),
            ("", "Pannelli", BuildPanels),
            ("", "Scorciatoie", BuildShortcuts),
            ("\uE770", "Sistema", BuildSystem),
        ];

        Title = "Impostazioni di NovaShell";
        Width = 780;
        Height = 560;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;
        FontFamily = (FontFamily)FindResource("UiFont");
        SetResourceReference(ForegroundProperty, "TextBrush");

        _scroll = new ScrollViewer { Content = _page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        _scroll.Resources.Add(typeof(ScrollBar), new Style(typeof(ScrollBar), (Style)FindResource("SlimScrollBar")));

        var close = Ui.Button(Ui.Icon("", 12, "TextBrush"), Close);
        close.Padding = new Thickness(11);
        DockPanel.SetDock(close, Dock.Right);
        var header = new DockPanel { Margin = new Thickness(22, 12, 12, 8), Background = Brushes.Transparent };
        header.Children.Add(close);
        header.Children.Add(Ui.Text("Impostazioni", 17, bold: true));
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };

        var reset = Ui.Button(_resetLabel, ConfirmReset);
        reset.MouseLeave += (_, _) => _resetLabel.Text = ResetText;
        reset.Margin = new Thickness(0, 0, 0, 14);
        var side = new DockPanel { Width = 190, Margin = new Thickness(12, 4, 0, 0) };
        DockPanel.SetDock(reset, Dock.Bottom);
        side.Children.Add(reset);
        side.Children.Add(_nav);

        var body = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        body.Children.Add(header);
        body.Children.Add(side);
        body.Children.Add(_scroll);

        var frame = new Border { CornerRadius = new CornerRadius(22), BorderThickness = new Thickness(1), Child = body };
        frame.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "OutlineBrush");
        Content = frame;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !_capturing) Close();
        };
        Deactivated += (_, _) => StopCapture();
        Closed += (_, _) => StopCapture();
        Select(0);
    }

    private void Select(int index)
    {
        StopCapture();
        _selected = index;
        _nav.Children.Clear();
        for (int i = 0; i < _pages.Length; i++)
        {
            int target = i;
            var icon = Ui.Icon(_pages[i].icon, 15);
            icon.Margin = new Thickness(0, 0, 14, 0);
            var button = Ui.Button(new StackPanel
            { Orientation = Orientation.Horizontal, Children = { icon, Ui.Text(_pages[i].title, 13, bold: i == index) } }, () => Select(target));
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Padding = new Thickness(16, 0, 16, 0);
            button.Height = 42;
            button.Margin = new Thickness(0, 0, 0, 4);
            if (i == index) button.SetResourceReference(BackgroundProperty, "ContainerHighBrush");
            _nav.Children.Add(button);
        }
        Rebuild();
        _scroll.ScrollToTop();
    }

    private void Rebuild()
    {
        _page.Children.Clear();
        _pages[_selected].build();
    }

    // ---------- Pagine ----------

    private void BuildAppearance()
    {
        var c = Config.Current;
        Section("Colori");
        Switch("Colori dallo sfondo", "Altrimenti scegli tu la tinta", c.AutoColor, v =>
        {
            Config.Set(x => x.AutoColor = v);
            Rebuild();
        });
        if (!c.AutoColor) HueSlider(c.Hue);
        Switch("Colora anche Windows", "Modalità scura e colore principale per Esplora file, Impostazioni e altre app",
            c.SyncWindows, v => Config.Set(x => x.SyncWindows = v));

        Section("Cornice");
        Slider("Spessore", null, 4, 24, 1, c.FrameThickness, v => $"{v:0} px", v => Config.Set(x => x.FrameThickness = v), onRelease: true);
        Slider("Angoli", null, 8, 32, 1, c.CornerRadius, v => $"{v:0} px", v => Config.Set(x => x.CornerRadius = v), onRelease: true);

        Section("Desktop");
        Switch("Nascondi le icone", "Solo finché NovaShell è aperta", c.HideDesktopIcons, v => Config.Set(x => x.HideDesktopIcons = v));
        Action("Sfondo", "Cambia l'immagine del desktop", "Scegli…", App.Instance.ChooseWallpaper);

        Section("Animazioni");
        Slider("Durata", "A zero i pannelli si aprono all'istante", 0, 2, 0.1, c.AnimationScale, v => $"{v:P0}",
            v => Config.Set(x => x.AnimationScale = v));
    }

    private void BuildWindows()
    {
        var c = Config.Current;
        Section("Tiling");
        Switch("Disponi le finestre a riquadri", null, c.Tiling, v => Config.Set(x => x.Tiling = v));
        Slider("Spazio tra le finestre", null, 0, 32, 1, c.Gap, v => $"{v:0} px", v => Config.Set(x => x.Gap = v));
        Switch("Bordo colorato", "Evidenzia la finestra attiva", c.ActiveBorder, v => Config.Set(x => x.ActiveBorder = v));
    }

    private void BuildPanels()
    {
        var c = Config.Current;
        Section("Apertura con il mouse");
        Switch("Dashboard dal bordo in alto", null, c.HoverTop, v => Config.Set(x => x.HoverTop = v));
        Switch("Volume dal bordo destro", null, c.HoverRight, v => Config.Set(x => x.HoverRight = v));

        Section("Notifiche");
        Switch("Leggi le notifiche di Windows", "Restano sul tuo PC", c.Notifications, v => Config.Set(x => x.Notifications = v));
        Switch("Avvisi di NovaShell", "Compaiono in alto a destra, nello stile della shell", c.Banners, v => Config.Set(x => x.Banners = v));
        Action("Avvisi di Windows", "Per non vederli doppi, attiva «Non disturbare» in Windows: le notifiche continuano ad arrivare qui",
            "Apri", () => Process.Start(new ProcessStartInfo("ms-settings:notifications") { UseShellExecute = true }));
    }

    private void BuildShortcuts()
    {
        Section("Scorciatoie");
        foreach (var action in ShellAction.All) ShortcutRow(action);

        Section("Fisse");
        Fixed("Launcher", "Win");
        Fixed("Passa alla finestra accanto", "Win + frecce");
        Fixed("Scambia con la finestra accanto", "Win + Shift + frecce");
        Fixed("Ridimensiona", "Win + Ctrl + frecce");
        Fixed("Cambia workspace", "Win + 1…9");
        Fixed("Porta la finestra in un workspace", "Win + Shift + 1…9");
        Fixed("Chiudi NovaShell", "Ctrl + Alt + Shift + Q");
    }

    private void BuildSystem()
    {
        Section("Avvio");
        if (App.IsShellMode) Fixed("Avvia con Windows", "Sempre, al posto di explorer");
        else Switch("Avvia con Windows", null, Autostart.IsOn, Autostart.Set);

        Section("NovaShell");
        Fixed("Versione", typeof(App).Assembly.GetName().Version!.ToString(3));
        Action("Log degli errori", "Utile per segnalare un problema", "Apri cartella",
            () => Process.Start(new ProcessStartInfo(App.DataFolder) { UseShellExecute = true }));
        bool sure = false;
        Action("Disinstalla", "Toglie l'avvio automatico e le impostazioni, rimette Windows com'era e chiude NovaShell. "
                              + "Poi cancella la cartella del programma, che si apre da sola", "Disinstalla", label =>
        {
            if (sure) App.Instance.Uninstall();
            sure = true;
            label.Text = "Premi ancora";
        });
    }

    private void ConfirmReset()
    {
        // Primo clic: chiede conferma. Spostando il mouse si annulla
        if (_resetLabel.Text == ResetText)
        {
            _resetLabel.Text = "Premi ancora per confermare";
            return;
        }
        _resetLabel.Text = ResetText;
        Config.Reset();
        Rebuild();
    }

    // ---------- Righe ----------

    private void Section(string title)
    {
        var text = Ui.Text(title, 12, "AccentBrush", bold: true);
        text.Margin = new Thickness(6, _page.Children.Count == 0 ? 0 : 14, 0, 8);
        _page.Children.Add(text);
    }

    private void Row(string title, string? detail, FrameworkElement control)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        text.Children.Add(Ui.Text(title));
        if (detail != null)
        {
            var subtitle = Ui.Text(detail, 11, "SubtleTextBrush");
            subtitle.TextWrapping = TextWrapping.Wrap;
            subtitle.Margin = new Thickness(0, 2, 0, 0);
            text.Children.Add(subtitle);
        }
        control.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(control, Dock.Right);
        var card = Ui.Card(new DockPanel { Children = { control, text } }, new Thickness(18, 10, 14, 10));
        card.MinHeight = 54;
        card.Margin = new Thickness(0, 0, 0, 6);
        _page.Children.Add(card);
    }

    private void Switch(string title, string? detail, bool value, Action<bool> changed)
    {
        var box = new CheckBox { IsChecked = value, Style = (Style)FindResource("Switch") };
        box.Click += (_, _) => changed(box.IsChecked == true);
        Row(title, detail, box);
    }

    private void Slider(string title, string? detail, double min, double max, double step, double value,
                        Func<double, string> format, Action<double> changed, bool onRelease = false)
    {
        var label = Ui.Text(format(value), 12, "SubtleTextBrush");
        label.Width = 46;
        label.TextAlignment = TextAlignment.Right;
        var slider = new Slider
        {
            Minimum = min, Maximum = max, Value = value, TickFrequency = step, SmallChange = step, LargeChange = step * 2,
            IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, Width = 190, Style = (Style)FindResource("SlimSlider"),
        };
        slider.ValueChanged += (_, e) =>
        {
            label.Text = format(e.NewValue);
            if (!onRelease || Mouse.LeftButton != MouseButtonState.Pressed) changed(e.NewValue);
        };
        if (onRelease)
            slider.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) => changed(slider.Value)), handledEventsToo: true);
        Row(title, detail, new StackPanel { Orientation = Orientation.Horizontal, Children = { slider, label } });
    }

    private void HueSlider(double hue)
    {
        var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        for (int i = 0; i <= 12; i++) rainbow.GradientStops.Add(new GradientStop(Theme.Preview(i * 30), i / 12.0));
        var slider = new Slider
        {
            Maximum = 360, Value = hue, IsMoveToPointEnabled = true, Width = 236,
            Style = (Style)FindResource("SlimSlider"), Background = rainbow, Tag = "hue",
        };
        slider.ValueChanged += (_, e) => Config.Set(x => x.Hue = e.NewValue);
        Row("Tinta", null, slider);
    }

    private void Action(string title, string? detail, string button, Action click) => Action(title, detail, button, _ => click());

    private void Action(string title, string? detail, string button, Action<TextBlock> click)
    {
        var label = Ui.Text(button, 12);
        var control = Ui.Button(label, () => click(label));
        control.Padding = new Thickness(16, 8, 16, 8);
        control.SetResourceReference(BackgroundProperty, "ContainerHighBrush");
        Row(title, detail, control);
    }

    private void Fixed(string title, string keys)
    {
        var text = Ui.Text(keys, 12, "SubtleTextBrush");
        text.Margin = new Thickness(0, 0, 6, 0);
        Row(title, null, text);
    }

    // ---------- Scorciatoie ----------

    private bool _capturing;

    private void ShortcutRow(ShellAction action)
    {
        var label = Ui.Text(action.Shortcut?.Label ?? "Nessuna", 12, action.Shortcut == null ? "SubtleTextBrush" : "TextBrush");
        Button change = null!;
        change = Ui.Button(label, () =>
        {
            StopCapture();
            Rebuild(); // rimette a posto un'altra riga rimasta in attesa
            Capture(action);
        });
        change.Padding = new Thickness(16, 8, 16, 8);
        change.MinWidth = 120;
        change.Tag = action;
        change.SetResourceReference(BackgroundProperty, "ContainerHighBrush");

        var remove = Ui.Button(Ui.Icon("", 10, "SubtleTextBrush"), () =>
        {
            action.Assign(null);
            Rebuild();
        });
        remove.Padding = new Thickness(8);
        remove.Margin = new Thickness(4, 0, 0, 0);
        remove.ToolTip = "Togli la scorciatoia";
        remove.Visibility = action.Shortcut == null ? Visibility.Hidden : Visibility.Visible;
        Row(action.Title, null, new StackPanel { Orientation = Orientation.Horizontal, Children = { change, remove } });
    }

    private void Capture(ShellAction action)
    {
        var label = FindLabel(action);
        _capturing = _captureShortcut(shortcut =>
        {
            _capturing = false;
            if (shortcut is { } s)
            {
                if (ShellAction.IsReserved(s))
                {
                    label.Text = $"{s.Label} è occupata";
                    return;
                }
                action.Assign(s);
            }
            Rebuild();
        });
        label.Text = _capturing ? "Premi Win + …" : "Non disponibile";
        label.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
    }

    private TextBlock FindLabel(ShellAction action) =>
        _page.Children.OfType<Border>().Select(b => ((DockPanel)b.Child).Children[0]).OfType<StackPanel>()
             .Select(p => p.Children[0]).OfType<Button>().Where(b => ReferenceEquals(b.Tag, action)).Select(b => (TextBlock)b.Content).First();

    private void StopCapture()
    {
        if (!_capturing) return;
        _capturing = false;
        _cancelCapture();
    }
}
