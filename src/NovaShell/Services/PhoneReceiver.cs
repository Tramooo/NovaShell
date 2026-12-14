using System.Buffers;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace NovaShell.Services;

public enum PhoneFileState { Receiving, Done, Failed, NoSpace }

/// <summary>Un file in arrivo dal telefono. Lo scrive il thread che riceve, l'interfaccia lo legge ogni tanto.</summary>
public sealed class PhoneFile(string name, long size)
{
    private long _received;
    private volatile PhoneFileState _state;

    public string Name => name;
    public long Size => size;
    public long Received { get => Interlocked.Read(ref _received); set => Interlocked.Exchange(ref _received, value); }
    public PhoneFileState State { get => _state; set => _state = value; }
    /// <summary>Dov'è finito. Vale quando lo stato è Done.</summary>
    public string? Path { get; set; }
}

/// <summary>
/// Riceve foto e file dal telefono attraverso la rete di casa, finché non viene chiusa.
/// È un piccolo server web: il telefono apre <see cref="Url"/>, che contiene un segreto diverso ogni volta,
/// e il primo che si presenta è l'unico che può inviare. Non manda fuori niente, a parte la pagina.
/// </summary>
public sealed class PhoneReceiver : IDisposable
{
    private const int MaxHeader = 16 * 1024, MaxConnections = 16;
    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(10), IdleTimeout = TimeSpan.FromSeconds(60);

    private readonly TcpListener _listener;
    private readonly string _folder;
    private readonly byte[] _page;
    private readonly byte[] _secret;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _connections = new(MaxConnections);
    private readonly List<PhoneFile> _files = new();
    private string? _phone; // la chiave che il primo telefono si è scelto

    public string Url { get; }

    public bool Paired => Volatile.Read(ref _phone) != null;

    public PhoneFile[] Files
    {
        get
        {
            lock (_files) return _files.ToArray();
        }
    }

    /// <param name="address">L'indirizzo del PC nella rete di casa: sulle altre reti non si ascolta.</param>
    public PhoneReceiver(IPAddress address, string folder, string page)
    {
        _folder = folder;
        _page = Encoding.UTF8.GetBytes(page);
        string secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(10));
        _secret = Encoding.ASCII.GetBytes(secret);
        _listener = new TcpListener(address, 0);
        _listener.Start();
        Url = $"http://{_listener.LocalEndpoint}/{secret}";
        _ = Task.Run(Listen);
    }

    public void Dispose()
    {
        _stop.Cancel(); // i file a metà li cancella chi li stava ricevendo
        _listener.Stop();
    }

    private async Task Listen()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await _connections.WaitAsync(_stop.Token);
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_stop.Token);
                }
                catch
                {
                    _connections.Release();
                    throw;
                }
                _ = Task.Run(() => Serve(client));
            }
            catch (SocketException) when (!_stop.IsCancellationRequested)
            {
                await Task.Delay(100); // il telefono ha rinunciato: si aspetta il prossimo
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }
        }
    }

    private async Task Serve(TcpClient client)
    {
        try
        {
            using (client) await Answer(client.GetStream());
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // il telefono si è staccato, o il riquadro è stato chiuso
        }
        catch (Exception ex)
        {
            App.Log("Ricezione dal telefono interrotta", ex);
        }
        finally
        {
            _connections.Release();
        }
    }

    private async Task Answer(NetworkStream stream)
    {
        var buffer = new byte[MaxHeader];
        int length = 0, end;
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
        {
            limit.CancelAfter(HeaderTimeout);
            while ((end = buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8)) < 0)
            {
                if (length == buffer.Length) return;
                int read = await stream.ReadAsync(buffer.AsMemory(length), limit.Token);
                if (read == 0) return;
                length += read;
            }
        }
        string[] lines = Encoding.ASCII.GetString(buffer, 0, end).Split("\r\n");
        string[] request = lines[0].Split(' ');
        if (request.Length != 3) return;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.Skip(1))
            if (line.IndexOf(':') is > 0 and var colon) headers[line[..colon]] = line[(colon + 1)..].Trim();

        string[] path = request[1].Split('/');
        if (path.Length < 2 || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(path[1]), _secret))
        {
            await Reply(stream, 404);
            return;
        }
        switch (request[0], path.Length == 3 ? path[2] : path.Length == 2 ? "" : null)
        {
            case ("GET", ""):
                await Reply(stream, 200, _page);
                break;
            case ("POST", "hello"):
                await Reply(stream, IsMine(headers, claim: true) ? 200 : 403);
                break;
            case ("POST", "file"):
                if (!IsMine(headers, claim: false)) await Reply(stream, 403);
                else if (!long.TryParse(headers.GetValueOrDefault("Content-Length"), out long size) || size < 0) await Reply(stream, 411);
                else await Receive(stream, headers, buffer.AsMemory(end + 4, length - end - 4), size);
                break;
            default:
                await Reply(stream, 404);
                break;
        }
    }

    /// <summary>Il telefono si fa riconoscere da una chiave che ha scelto lui. La prima che arriva vale fino alla chiusura.</summary>
    private bool IsMine(Dictionary<string, string> headers, bool claim)
    {
        if (headers.GetValueOrDefault("X-Key") is not { Length: 32 } key || !key.All(char.IsAsciiHexDigit)) return false;
        if (claim) Interlocked.CompareExchange(ref _phone, key, null);
        return Volatile.Read(ref _phone) is { } phone
               && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(key), Encoding.ASCII.GetBytes(phone));
    }

    private async Task Receive(NetworkStream stream, Dictionary<string, string> headers, ReadOnlyMemory<byte> start, long size)
    {
        var file = new PhoneFile(CleanName(headers.GetValueOrDefault("X-Name")), size);
        lock (_files) _files.Add(file);
        string part = Path.Combine(_folder, $"{Guid.NewGuid():N}.novashell");
        byte[] buffer = ArrayPool<byte>.Shared.Rent(256 * 1024);
        try
        {
            Directory.CreateDirectory(_folder);
            if (FreeSpace() is { } free && free < size + (100 << 20))
            {
                file.State = PhoneFileState.NoSpace;
                await Reply(stream, 507);
                return;
            }
            await using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, useAsync: true))
            {
                if (start.Length > size) start = start[..(int)size];
                await output.WriteAsync(start, _stop.Token);
                file.Received = start.Length;
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                while (file.Received < size)
                {
                    idle.CancelAfter(IdleTimeout);
                    int wanted = (int)Math.Min(buffer.Length, size - file.Received);
                    int read = await stream.ReadAsync(buffer.AsMemory(0, wanted), idle.Token);
                    if (read == 0) throw new EndOfStreamException();
                    await output.WriteAsync(buffer.AsMemory(0, read), _stop.Token);
                    file.Received += read;
                }
            }
            file.Path = MoveToFree(part, file.Name);
            file.State = PhoneFileState.Done;
            await Reply(stream, 200);
        }
        catch (Exception ex)
        {
            if (file.State == PhoneFileState.Receiving) file.State = PhoneFileState.Failed;
            if (ex is UnauthorizedAccessException || ex is IOException and not EndOfStreamException && ex.InnerException is not SocketException)
                App.Log("File dal telefono non salvato", ex);
            if (ex is not UnauthorizedAccessException) throw;
            await Reply(stream, 500);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            try
            {
                File.Delete(part);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Log("File incompleto non cancellato", ex);
            }
        }
    }

    private long? FreeSpace()
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_folder))!).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null; // per esempio una cartella di rete: si prova lo stesso
        }
    }

    /// <summary>Non sovrascrive mai: se il nome c'è già aggiunge un numero.</summary>
    private string MoveToFree(string part, string name)
    {
        string title = Path.GetFileNameWithoutExtension(name), extension = Path.GetExtension(name);
        for (int i = 1;; i++)
        {
            string path = Path.Combine(_folder, i == 1 ? name : $"{title} ({i}){extension}");
            if (Path.Exists(path)) continue;
            try
            {
                File.Move(part, path);
                return path;
            }
            catch (IOException) when (Path.Exists(path) && i < 10_000)
            {
                // creato da altri in quell'istante
            }
        }
    }

    /// <summary>Il nome scelto dal telefono, reso innocuo: niente cartelle, caratteri vietati o nomi riservati di Windows.</summary>
    internal static string CleanName(string? encoded)
    {
        string name = Uri.UnescapeDataString(encoded ?? "").Split('/', '\\')[^1];
        var bad = Path.GetInvalidFileNameChars();
        name = string.Concat(name.Select(c => bad.Contains(c) || char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format ? '_' : c))
            .Trim().TrimEnd('.', ' ');
        string extension = Path.GetExtension(name), title = Path.GetFileNameWithoutExtension(name);
        if (extension.Length > 20) (title, extension) = (name, "");
        if (title.Length > 120) title = title[..120];
        string device = title.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (device is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" || device.Length == 4 && device[..3] is "COM" or "LPT") title = "_" + title;
        if (title.Length == 0) title = "file";
        return title + extension;
    }

    private async Task Reply(NetworkStream stream, int status, byte[]? page = null)
    {
        string head = $"HTTP/1.1 {status} {(status == 200 ? "OK" : "Error")}\r\nContent-Length: {page?.Length ?? 0}\r\nConnection: close\r\n"
                      + "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\nX-Frame-Options: DENY\r\n"
                      + "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; img-src blob:; connect-src 'self'; base-uri 'none'; form-action 'none'\r\n"
                      + (page != null ? "Content-Type: text/html; charset=utf-8\r\n" : "") + "\r\n";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        limit.CancelAfter(IdleTimeout);
        await stream.WriteAsync((byte[])[.. Encoding.ASCII.GetBytes(head), .. page ?? []], limit.Token);
        // Chiudendo di colpo, con il telefono che sta ancora inviando, la risposta andrebbe persa
        stream.Socket.Shutdown(SocketShutdown.Send);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        var rest = new byte[64 * 1024];
        while (await stream.ReadAsync(rest, limit.Token) > 0)
        {
        }
    }
}
