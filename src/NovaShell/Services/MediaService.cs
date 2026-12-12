using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace NovaShell.Services;

public sealed record MediaInfo(string Title, string Artist, bool IsPlaying, TimeSpan Position, TimeSpan Duration, ImageSource? Cover);

/// <summary>Quello che sta suonando, da qualunque app che lo comunica a Windows (Spotify, browser, ...).</summary>
public sealed class MediaService
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private bool _failed;
    private string? _coverKey;
    private ImageSource? _cover;

    /// <summary>Null se non c'è niente in riproduzione.</summary>
    public async Task<MediaInfo?> ReadAsync()
    {
        if (_failed) return null;
        try
        {
            _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        }
        catch (Exception ex)
        {
            _failed = true; // inutile ritentare ogni secondo
            App.Log("Controlli multimediali non disponibili", ex);
            return null;
        }

        try
        {
            if (_manager.GetCurrentSession() is not { } session) return null;
            var properties = await session.TryGetMediaPropertiesAsync();
            if (properties == null || string.IsNullOrWhiteSpace(properties.Title)) return null;

            bool playing = session.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var timeline = session.GetTimelineProperties();
            var duration = timeline.EndTime - timeline.StartTime;
            var position = timeline.Position - timeline.StartTime;
            // Le app aggiornano la posizione di rado: si aggiunge il tempo passato da allora
            if (playing && timeline.LastUpdatedTime.Year > 2000) position += DateTimeOffset.Now - timeline.LastUpdatedTime;
            if (position < TimeSpan.Zero) position = TimeSpan.Zero;
            if (position > duration) position = duration;

            string key = properties.Title + "\n" + properties.Artist;
            if (key != _coverKey || _cover == null) // la copertina può arrivare dopo il titolo
            {
                _coverKey = key;
                _cover = await LoadCoverAsync(properties.Thumbnail);
            }
            return new MediaInfo(properties.Title, properties.Artist, playing, position, duration, _cover);
        }
        catch (Exception)
        {
            return null; // l'app si è chiusa mentre la leggevamo
        }
    }

    public Task TogglePlay() => Send(s => s.TryTogglePlayPauseAsync().AsTask());
    public Task Next() => Send(s => s.TrySkipNextAsync().AsTask());
    public Task Previous() => Send(s => s.TrySkipPreviousAsync().AsTask());

    private async Task Send(Func<GlobalSystemMediaTransportControlsSession, Task<bool>> command)
    {
        try
        {
            if (_manager?.GetCurrentSession() is { } session) await command(session);
        }
        catch (Exception ex)
        {
            App.Log("Comando multimediale non riuscito", ex);
        }
    }

    private static async Task<ImageSource?> LoadCoverAsync(IRandomAccessStreamReference? reference)
    {
        if (reference == null) return null;
        try
        {
            using var source = await reference.OpenReadAsync();
            using var buffer = new MemoryStream();
            await source.AsStreamForRead().CopyToAsync(buffer);
            buffer.Position = 0;

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 280;
            image.StreamSource = buffer;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            return null; // copertina mancante o in un formato sconosciuto
        }
    }
}
