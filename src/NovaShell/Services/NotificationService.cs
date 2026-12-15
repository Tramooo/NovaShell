using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace NovaShell.Services;

public sealed record NotificationItem(uint Id, string App, string? AppId, string Title, string Body, DateTime Time, ImageSource? Icon);

/// <summary>
/// Le notifiche nel centro notifiche di Windows. L'avviso "ne è arrivata una" funziona solo per le app dello Store,
/// quindi si rilegge l'elenco ogni due secondi.
/// </summary>
public sealed class NotificationService : IDisposable
{
    private readonly DispatcherTimer _timer;
    private UserNotificationListener? _listener;
    private readonly GameWatcher _games;
    private readonly List<NotificationItem> _missed = []; // arrivate durante un gioco
    private bool _reading, _enabled, _firstRead = true;

    /// <summary>Dalla più recente.</summary>
    public IReadOnlyList<NotificationItem> Items { get; private set; } = [];

    /// <summary>Arrivate dopo l'ultima apertura del pannello.</summary>
    public bool HasUnseen { get; private set; }

    /// <summary>Falso se Windows non ha dato il permesso di leggerle.</summary>
    public bool IsAvailable { get; private set; }

    public event Action? Changed;
    public event Action<NotificationItem>? Arrived;
    /// <summary>È finito un gioco durante il quale ne sono arrivate più di una.</summary>
    public event Action<IReadOnlyList<NotificationItem>>? Missed;

    public NotificationService(GameWatcher games)
    {
        _games = games;
        _games.Changed += () =>
        {
            if (!_games.IsPlaying) Later.Run(1500, TellMissed); // passando un attimo a un'altra finestra il gioco può tornare subito
        };
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += async (_, _) => await Read();
        ApplySettings();
    }

    /// <summary>Legge le notifiche solo se l'utente lo vuole.</summary>
    public void ApplySettings()
    {
        if (Config.Current.Notifications == _enabled) return;
        _enabled = Config.Current.Notifications;
        if (_enabled)
        {
            _firstRead = true;
            _ = Start();
            return;
        }
        _timer.Stop();
        _listener = null;
        IsAvailable = HasUnseen = false;
        Items = [];
        Changed?.Invoke();
    }

    private async Task Start()
    {
        try
        {
            var listener = UserNotificationListener.Current;
            if (await listener.RequestAccessAsync() != UserNotificationListenerAccessStatus.Allowed)
            {
                App.Log("Accesso alle notifiche negato da Windows");
                return;
            }
            if (!_enabled) return;
            _listener = listener;
            IsAvailable = true;
            await Read();
            if (_enabled) _timer.Start();
        }
        catch (Exception ex)
        {
            App.Log("Notifiche non disponibili", ex); // per esempio senza explorer
        }
    }

    private async Task Read()
    {
        if (_reading || _listener == null) return;
        _reading = true;
        try
        {
            var current = await _listener.GetNotificationsAsync(NotificationKinds.Toast);
            var known = Items.ToDictionary(i => i.Id);
            var items = new List<NotificationItem>();
            var arrived = new List<NotificationItem>();
            foreach (var notification in current)
            {
                if (!known.TryGetValue(notification.Id, out var item))
                {
                    item = await Describe(notification);
                    if (item == null) continue;
                    arrived.Add(item);
                }
                items.Add(item);
            }
            if (!_enabled || (arrived.Count == 0 && items.Count == Items.Count)) return;

            Items = items.OrderByDescending(i => i.Time).ToList();
            if (!_firstRead && arrived.Count > 0) HasUnseen = true;
            Changed?.Invoke();
            if (!_firstRead)
            {
                if (_games.IsPlaying && Config.Current.QuietGames) _missed.AddRange(arrived);
                else foreach (var item in arrived) Arrived?.Invoke(item);
            }
        }
        catch (Exception ex)
        {
            App.Log("Lettura delle notifiche non riuscita", ex);
            _timer.Interval = TimeSpan.FromSeconds(30); // senza riempire il log
        }
        finally
        {
            _firstRead = false;
            _reading = false;
        }
    }

    private void TellMissed()
    {
        if (_games.IsPlaying) return;
        var missed = _missed.Where(m => Items.Any(i => i.Id == m.Id)).ToList(); // non quelle già tolte o lette altrove
        _missed.Clear();
        if (missed.Count == 1) Arrived?.Invoke(missed[0]);
        else if (missed.Count > 1) Missed?.Invoke(missed);
    }

    private static async Task<NotificationItem?> Describe(UserNotification notification)
    {
        try
        {
            var texts = notification.Notification.Visual.Bindings.FirstOrDefault()?.GetTextElements().Select(t => t.Text).ToList();
            if (texts is not { Count: > 0 }) return null;

            string app = "";
            string? appId = null;
            ImageSource? icon = null;
            try
            {
                var info = notification.AppInfo;
                (app, appId) = (info.DisplayInfo.DisplayName, info.AppUserModelId);
                icon = await LoadIcon(info.DisplayInfo);
            }
            catch (Exception)
            {
                // i programmi classici non sempre hanno nome e icona
            }
            return new NotificationItem(notification.Id, app, appId, texts[0], string.Join("\n", texts.Skip(1)),
                notification.CreationTime.LocalDateTime, icon);
        }
        catch (Exception)
        {
            return null; // rimossa mentre la leggevamo
        }
    }

    private static async Task<ImageSource?> LoadIcon(Windows.ApplicationModel.AppDisplayInfo info)
    {
        try
        {
            using var source = await info.GetLogo(new Windows.Foundation.Size(48, 48)).OpenReadAsync();
            using var buffer = new MemoryStream();
            await source.AsStreamForRead().CopyToAsync(buffer);
            buffer.Position = 0;
            var image = BitmapFrame.Create(buffer, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void MarkSeen()
    {
        _missed.Clear();
        if (!HasUnseen) return;
        HasUnseen = false;
        Changed?.Invoke();
    }

    public void Remove(NotificationItem item)
    {
        Try(() => _listener?.RemoveNotification(item.Id));
        Items = Items.Where(i => i.Id != item.Id).ToList();
        Changed?.Invoke();
    }

    public void Clear()
    {
        Try(() => _listener?.ClearNotifications());
        Items = [];
        HasUnseen = false;
        Changed?.Invoke();
    }

    /// <summary>Apre il programma che l'ha inviata. Windows non permette di aprire il punto preciso da un'altra app.</summary>
    public void Open(NotificationItem item)
    {
        if (!string.IsNullOrEmpty(item.AppId)) AppCatalog.Launch(new AppEntry { Name = item.App, ParsingName = item.AppId });
        Remove(item);
    }

    private static void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            App.Log("Notifica non rimossa", ex);
        }
    }

    public void Dispose() => _timer.Stop();
}
