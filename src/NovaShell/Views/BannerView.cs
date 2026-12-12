using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NovaShell.Services;

namespace NovaShell.Views;

/// <summary>L'avviso che compare in alto a destra quando arriva una notifica.</summary>
public sealed class BannerView : UserControl, IDrawerContent
{
    public const double Length = 108, Depth = 330;

    private readonly NotificationService _notifications;
    private readonly DispatcherTimer _timer;

    public event Action? CloseRequested;

    public BannerView(NotificationService notifications)
    {
        _notifications = notifications;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timer.Tick += (_, _) =>
        {
            if (!IsMouseOver) CloseRequested?.Invoke(); // sotto il mouse resta, così si può leggere
        };
    }

    public void Show(NotificationItem item)
    {
        var card = QuickView.NotificationCard(item, () =>
        {
            CloseRequested?.Invoke();
            _notifications.Open(item);
        }, () =>
        {
            CloseRequested?.Invoke();
            _notifications.Remove(item);
        });
        card.Margin = new Thickness(10, 4, 6, 4);
        card.VerticalAlignment = VerticalAlignment.Stretch;
        Content = card;
        _timer.Stop();
        _timer.Start();
    }

    public void OnOpened()
    {
    }

    public void OnClosed() => _timer.Stop();
}
