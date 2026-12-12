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

/// <summary>Controlli rapidi e notifiche.</summary>
public sealed class QuickView : UserControl, IDrawerContent
{
    public const double Length = 620, Depth = 340;

    private readonly NotificationService _notifications;
    private readonly RadioService _radios = new();
    private readonly UniformGrid _tiles = new() { Columns = 2 };
    private readonly StackPanel _list = new();
    private readonly TextBlock _empty = Ui.Text("", 13, "SubtleTextBrush");
    private readonly Button _clear;
    private readonly DispatcherTimer _timer;
    private bool _open;

    public event Action? CloseRequested;

    public QuickView(NotificationService notifications)
    {
        _notifications = notifications;
        _notifications.Changed += OnChanged;
        Config.Changed += OnChanged;

        _clear = Ui.Button(Ui.Text(Lang.T("Cancella tutte", "Clear all"), 12, "AccentBrush"), _notifications.Clear);
        var header = new DockPanel { Margin = new Thickness(6, 14, 0, 6), Height = 32 };
        DockPanel.SetDock(_clear, Dock.Right);
        header.Children.Add(_clear);
        header.Children.Add(Ui.Text(Lang.T("Notifiche", "Notifications"), 14, "AccentBrush", bold: true));

        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.TextWrapping = TextWrapping.Wrap;
        var scroll = new ScrollViewer
        {
            Content = _list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Focusable = false,
        };
        scroll.Resources.Add(typeof(ScrollBar), new Style(typeof(ScrollBar), (Style)FindResource("SlimScrollBar")));

        var layout = new DockPanel { Margin = new Thickness(14, 8, 6, 8) };
        DockPanel.SetDock(_tiles, Dock.Top);
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(_tiles);
        layout.Children.Add(header);
        layout.Children.Add(new Grid { Children = { _empty, scroll } });
        Content = layout;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _timer.Tick += async (_, _) => await RefreshRadios();
    }

    /// <summary>Le notifiche vivono più a lungo del pannello, che si ricrea quando cambia la cornice.</summary>
    public void Detach()
    {
        _notifications.Changed -= OnChanged;
        Config.Changed -= OnChanged;
    }

    public void OnOpened()
    {
        _open = true;
        _notifications.MarkSeen();
        BuildTiles();
        BuildList();
        _ = RefreshRadios();
        _timer.Start();
    }

    public void OnClosed()
    {
        _open = false;
        _timer.Stop();
    }

    private void OnChanged()
    {
        if (!_open) return;
        BuildTiles();
        BuildList();
    }

    private async Task RefreshRadios()
    {
        await _radios.RefreshAsync();
        if (_open) BuildTiles();
    }

    // ---------- Controlli ----------

    private void BuildTiles()
    {
        _tiles.Children.Clear();
        AddRadio(RadioKind.WiFi, "", "Wi-Fi", "ms-settings:network-wifi", RadioService.NetworkName());
        AddRadio(RadioKind.Bluetooth, "", "Bluetooth", "ms-settings:bluetooth", null);
        var config = Config.Current;
        AddTile("", Lang.T("Avvisi", "Banners"), config.Banners, config.Banners ? Lang.T("Attivi", "On") : Lang.T("Silenziati", "Silenced"),
            () => Config.Set(c => c.Banners = !c.Banners), null);
        AddTile("", "Tiling", config.Tiling, config.Tiling ? Lang.T("Attivo", "On") : Lang.T("Sospeso", "Paused"),
            () => Config.Set(c => c.Tiling = !c.Tiling), null);
    }

    private void AddRadio(RadioKind kind, string icon, string title, string settingsPage, string? detail)
    {
        if (_radios.IsOn(kind) is not { } on) return; // il PC non ce l'ha
        AddTile(icon, title, on, on ? detail ?? Lang.T("Attivo", "On") : Lang.T("Spento", "Off"), async () =>
        {
            await _radios.SetAsync(kind, !on);
            await RefreshRadios();
        }, settingsPage);
    }

    private void AddTile(string icon, string title, bool on, string detail, Action toggle, string? settingsPage)
    {
        string text = on ? "OnAccentBrush" : "TextBrush";
        var name = Ui.Text(title, 13, text, bold: true);
        var state = Ui.Text(detail, 11, on ? "OnAccentBrush" : "SubtleTextBrush");
        state.TextTrimming = TextTrimming.CharacterEllipsis;

        var content = new DockPanel();
        var glyph = Ui.Icon(icon, 17, on ? "OnAccentBrush" : "AccentBrush");
        glyph.Margin = new Thickness(0, 0, 12, 0);
        content.Children.Add(glyph);
        if (settingsPage != null)
        {
            var more = Ui.Button(Ui.Icon("", 11, text), () => OpenSettings(settingsPage));
            more.ToolTip = Lang.T("Reti e dispositivi", "Networks and devices");
            more.Padding = new Thickness(7);
            more.Margin = new Thickness(0, 0, -6, 0);
            DockPanel.SetDock(more, Dock.Right);
            content.Children.Add(more);
        }
        content.Children.Add(new StackPanel { Children = { name, state }, VerticalAlignment = VerticalAlignment.Center });

        var button = Ui.Button(content, toggle);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Height = 58;
        button.Padding = new Thickness(16, 0, 14, 0);
        button.Margin = new Thickness(0, 0, 8, 8);
        button.SetResourceReference(BackgroundProperty, on ? "AccentBrush" : "ContainerBrush");
        _tiles.Children.Add(button);
    }

    private void OpenSettings(string page)
    {
        CloseRequested?.Invoke();
        Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
    }

    // ---------- Notifiche ----------

    private void BuildList()
    {
        _list.Children.Clear();
        foreach (var item in _notifications.Items)
        {
            var card = NotificationCard(item, () =>
            {
                CloseRequested?.Invoke();
                _notifications.Open(item);
            }, () => _notifications.Remove(item));
            card.Margin = new Thickness(0, 0, 8, 8);
            _list.Children.Add(card);
        }
        bool empty = _notifications.Items.Count == 0;
        _clear.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        _empty.Text = !empty ? "" : _notifications.IsAvailable ? Lang.T("Nessuna notifica", "No notifications") : !Config.Current.Notifications ? Lang.T("Notifiche disattivate nelle impostazioni", "Notifications are turned off in settings") : Lang.T("Windows non permette di leggere le notifiche", "Windows does not allow reading notifications");
    }

    /// <summary>Usata anche dall'avviso che compare all'arrivo.</summary>
    public static Button NotificationCard(NotificationItem item, Action open, Action dismiss)
    {
        var close = Ui.Button(Ui.Icon("", 10, "SubtleTextBrush"), dismiss);
        close.Padding = new Thickness(7);
        close.VerticalAlignment = VerticalAlignment.Top;
        close.Margin = new Thickness(6, -2, -8, 0);
        close.ToolTip = Lang.T("Rimuovi", "Dismiss");
        DockPanel.SetDock(close, Dock.Right);

        FrameworkElement icon = item.Icon == null ? Ui.Icon("", 18) : new Image { Source = item.Icon, Width = 24, Height = 24 };
        if (item.Icon != null) RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 12, 0);

        string time = item.Time.Date == DateTime.Today ? item.Time.ToString("t", Lang.Culture) : item.Time.ToString("d MMM", Lang.Culture);
        var source = Ui.Text(item.App.Length > 0 ? $"{item.App} · {time}" : time, 11, "SubtleTextBrush");
        source.TextTrimming = TextTrimming.CharacterEllipsis;
        var title = Ui.Text(item.Title, 13, bold: true);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var text = new StackPanel { Children = { source, title } };
        if (item.Body.Length > 0)
        {
            var body = Ui.Text(item.Body, 12, "SubtleTextBrush");
            body.TextWrapping = TextWrapping.Wrap;
            body.TextTrimming = TextTrimming.CharacterEllipsis;
            body.MaxHeight = 50;
            text.Children.Add(body);
        }

        var card = Ui.Button(new DockPanel { Children = { close, icon, text } }, open);
        card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        card.Padding = new Thickness(14, 11, 14, 12);
        card.SetResourceReference(BackgroundProperty, "ContainerBrush");
        return card;
    }
}
