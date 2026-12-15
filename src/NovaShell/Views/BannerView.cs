using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NovaShell.Controls;
using NovaShell.Services;

namespace NovaShell.Views;

/// <summary>L'avviso che compare in alto a destra quando arriva una notifica, o dopo una cattura dello schermo.</summary>
public sealed class BannerView : UserControl, IDrawerContent
{
    public const double Length = 108, Depth = 330;

    private readonly NotificationService _notifications;
    private readonly DispatcherTimer _timer;

    public event Action? CloseRequested;

    /// <summary>Mostra una cattura dello schermo, non una notifica.</summary>
    public bool IsCapture { get; private set; }

    public BannerView(NotificationService notifications)
    {
        _notifications = notifications;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timer.Tick += (_, _) =>
        {
            if (!IsMouseOver) CloseRequested?.Invoke(); // sotto il mouse resta, così si può leggere
        };
    }

    public void Show(NotificationItem item) => Show(item, () => _notifications.Open(item), () => _notifications.Remove(item));

    /// <summary>Un riassunto di quelle arrivate durante un gioco.</summary>
    /// <param name="open">Apre l'elenco.</param>
    public void ShowMissed(IReadOnlyList<NotificationItem> items, Action open)
    {
        string title = Lang.T($"{items.Count} notifiche mentre giocavi", $"{items.Count} notifications while you played");
        string apps = string.Join(", ", items.GroupBy(i => i.App).Where(g => g.Key != "").OrderByDescending(g => g.Count()).Select(g => g.Count() > 1 ? $"{g.Key} ({g.Count()})" : g.Key));
        Show(new NotificationItem(0, "NovaShell", null, title, apps, DateTime.Now, null), open, () => { });
    }

    private void Show(NotificationItem item, Action open, Action remove)
    {
        IsCapture = false;
        var card = QuickView.NotificationCard(item, () =>
        {
            CloseRequested?.Invoke();
            open();
        }, () =>
        {
            CloseRequested?.Invoke();
            remove();
        });
        card.Margin = new Thickness(10, 4, 6, 4);
        card.VerticalAlignment = VerticalAlignment.Stretch;
        Content = card;
        Restart();
    }

    public void ShowCapture(BitmapSource image, bool copied)
    {
        IsCapture = true;
        string? file = null;
        var title = Ui.Text(copied ? Lang.T("Copiata negli appunti", "Copied to the clipboard") : Lang.T("Appunti occupati, non copiata", "Clipboard busy, not copied"), 13, bold: true);
        var size = Ui.Text($"{image.PixelWidth} × {image.PixelHeight}", 11, "SubtleTextBrush");
        title.TextTrimming = size.TextTrimming = TextTrimming.CharacterEllipsis;

        Button? save = null;
        save = Choice(Lang.T("Salva", "Save"), async () =>
        {
            if (file != null) return;
            save!.IsEnabled = false;
            file = await ScreenShot.Save(image);
            save.IsEnabled = file == null;
            title.Text = file != null ? Lang.T("Salvata", "Saved") : Lang.T("Non salvata", "Not saved");
            if (file != null) size.Text = System.IO.Path.GetFileName(file);
            Restart();
        });
        var open = Choice(Lang.T("Apri", "Open"), () =>
        {
            CloseRequested?.Invoke();
            _ = ScreenShot.Open(image, file);
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0), Children = { save, open } };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, size, buttons } };

        var picture = new Border
        {
            Width = 104, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 12, 0),
            Background = new ImageBrush(Preview(image)) { Stretch = Stretch.UniformToFill },
        };
        DockPanel.SetDock(picture, Dock.Left);

        var card = Ui.Card(new DockPanel { Children = { picture, text } }, new Thickness(10));
        card.Margin = new Thickness(10, 4, 6, 4);
        Content = card;
        Restart();
    }

    private static Button Choice(string text, Action click)
    {
        var button = Ui.Button(Ui.Text(text, 12), click);
        button.Padding = new Thickness(12, 4, 12, 5);
        button.Margin = new Thickness(0, 0, 6, 0);
        button.SetResourceReference(BackgroundProperty, "ContainerHighBrush");
        return button;
    }

    /// <summary>Rimpicciolita: un foglio intero in 104 punti sarebbe sgranato.</summary>
    private static BitmapSource Preview(BitmapSource image)
    {
        double scale = Math.Min(1, 320.0 / Math.Min(image.PixelWidth, image.PixelHeight));
        if (scale >= 1) return image;
        var small = new TransformedBitmap(image, new ScaleTransform(scale, scale));
        small.Freeze();
        return small;
    }

    private void Restart()
    {
        _timer.Stop();
        _timer.Start();
    }

    public void OnOpened()
    {
    }

    public void OnClosed() => _timer.Stop();
}
