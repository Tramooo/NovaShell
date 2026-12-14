using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NovaShell.Controls;
using NovaShell.Services;

namespace NovaShell.Views;

/// <summary>
/// Primo avvio: spiega cosa cambia in Windows e chiede il consenso. Finché non si accetta non si tocca nulla.
/// </summary>
public sealed class WelcomeWindow : Window
{
    private readonly CheckBox _colors, _notifications, _autostart;

    public WelcomeWindow()
    {
        Title = Lang.T("Benvenuto in NovaShell", "Welcome to NovaShell");
        Width = 620;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;
        FontFamily = (FontFamily)FindResource("UiFont");
        SetResourceReference(ForegroundProperty, "TextBrush");

        var page = new StackPanel { Margin = new Thickness(30, 26, 30, 24) };
        page.Children.Add(Ui.Text(Lang.T("Benvenuto in NovaShell", "Welcome to NovaShell"), 22, bold: true));
        page.Children.Add(Paragraph(Lang.T("NovaShell cambia l'aspetto di Windows finché è aperta. Quando la chiudi torna tutto com'era.", "NovaShell changes how Windows looks while it is open. When you close it, everything goes back as it was."), 4, 16));

        page.Children.Add(Heading(Lang.T("Sempre", "Always")));
        page.Children.Add(Fact("", Lang.T("Nasconde la barra delle applicazioni e mette la sua a sinistra", "Hides the taskbar and puts its own bar on the left")));
        page.Children.Add(Fact("", Lang.T("Dispone le finestre a riquadri. Si può sospendere con Win + Alt + P", "Tiles your windows. Pause it with Win + Alt + P")));
        page.Children.Add(Fact("", Lang.T("Usa il tasto Win per il launcher e per altre scorciatoie, che puoi cambiare", "Uses the Win key for the launcher and other shortcuts, which you can change")));

        page.Children.Add(Heading(Lang.T("Scegli tu", "Your choice")));
        bool shell = App.IsShellMode;
        _colors = Choice(page, Lang.T("Colora anche Windows", "Colour Windows too"), Lang.T("Modalità scura e colore principale presi dallo sfondo", "Dark mode, and an accent colour taken from the wallpaper"), Config.Current.SyncWindows);
        _notifications = Choice(page, Lang.T("Mostra le notifiche", "Show notifications"), Lang.T("NovaShell le legge da Windows. Restano sul tuo PC", "NovaShell reads them from Windows. They stay on your PC"), Config.Current.Notifications);
        _autostart = Choice(page, Lang.T("Avvia con Windows", "Start with Windows"), null, !shell && (Autostart.IsOn || Autostart.IsFirst));
        if (shell) ((UIElement)((FrameworkElement)_autostart.Parent).Parent).Visibility = Visibility.Collapsed; // parte già da sola

        page.Children.Add(Paragraph(Lang.T("Per uscire in qualsiasi momento: Ctrl + Alt + Shift + Q.\nNovaShell non si collega a internet e non raccoglie dati.", "To exit at any time: Ctrl + Alt + Shift + Q.\nNovaShell does not go online and collects no data."), 12, 18));

        var decline = Ui.Button(Ui.Text(Lang.T("Esci senza cambiare nulla", "Exit without changing anything"), 13, "SubtleTextBrush"), () => DialogResult = false);
        decline.Padding = new Thickness(18, 11, 18, 11);
        var accept = Ui.Button(Ui.Text(Lang.T("Inizia", "Start"), 13, "OnAccentBrush", bold: true), Accept);
        accept.Padding = new Thickness(30, 11, 30, 11);
        accept.IsDefault = true;
        accept.SetResourceReference(BackgroundProperty, "AccentBrush");
        DockPanel.SetDock(accept, Dock.Right);
        decline.HorizontalAlignment = HorizontalAlignment.Left;
        page.Children.Add(new DockPanel { Children = { accept, decline } });

        var frame = new Border { CornerRadius = new CornerRadius(22), BorderThickness = new Thickness(1), Child = page };
        frame.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "OutlineBrush");
        Content = frame;

        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) DialogResult = false;
        };
    }

    private void Accept()
    {
        Config.Set(c =>
        {
            c.SyncWindows = _colors.IsChecked == true;
            c.Notifications = _notifications.IsChecked == true;
            c.Welcomed = true;
        });
        Config.Flush();
        if (!App.IsShellMode && !(Autostart.IsFirst && _autostart.IsChecked == true)) Autostart.Set(_autostart.IsChecked == true);
        DialogResult = true;
    }

    private static TextBlock Paragraph(string text, double top, double bottom)
    {
        var block = Ui.Text(text, 13, "SubtleTextBrush");
        block.TextWrapping = TextWrapping.Wrap;
        block.Margin = new Thickness(0, top, 0, bottom);
        return block;
    }

    private static TextBlock Heading(string text)
    {
        var block = Ui.Text(text, 12, "AccentBrush", bold: true);
        block.Margin = new Thickness(0, 6, 0, 8);
        return block;
    }

    private static DockPanel Fact(string icon, string text)
    {
        var glyph = Ui.Icon(icon, 15);
        glyph.Width = 34;
        glyph.HorizontalAlignment = HorizontalAlignment.Left;
        var block = Ui.Text(text);
        block.TextWrapping = TextWrapping.Wrap;
        return new DockPanel { Children = { glyph, block }, Margin = new Thickness(0, 0, 0, 10) };
    }

    private CheckBox Choice(Panel page, string title, string? detail, bool value)
    {
        var box = new CheckBox { IsChecked = value, Style = (Style)FindResource("Switch"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(box, Dock.Right);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Ui.Text(title) } };
        if (detail != null) text.Children.Add(Ui.Text(detail, 11, "SubtleTextBrush"));
        var card = Ui.Card(new DockPanel { Children = { box, text } }, new Thickness(18, 9, 14, 9));
        card.MinHeight = 50;
        card.Margin = new Thickness(0, 0, 0, 6);
        page.Children.Add(card);
        return box;
    }
}
