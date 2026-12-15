using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using NovaShell.Services;

namespace NovaShell.Files;

/// <summary>
/// Chiede all'esplora file di NovaShell, che è un processo a parte, di aprire una cartella. Se non risponde apre quello di Windows.
/// Lo usano sia NovaShell sia il comando che Windows lancia quando siamo noi i predefiniti.
/// </summary>
internal static class FilesClient
{
    public const string OpenArgument = "--files", HostArgument = "--files-host";
    internal const string HostName = @"Local\NovaShell.Files";
    private const int AnswerTime = 3000, StartTime = 10000; // il primo avvio dopo l'accensione può essere lento

    internal static readonly string PipeName = $"NovaShell.Files.{Process.GetCurrentProcess().SessionId}";

    /// <summary>C'è solo se il predefinito è stato spento dopo due guasti: alla partenza NovaShell lo legge e aggiorna le impostazioni.</summary>
    internal static string GivenUpFile => Path.Combine(App.DataFolder, "esplora-file-fermo.txt");
    private static string FailureFile => Path.Combine(App.DataFolder, "esplora-file-guasto.txt");

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int id);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int process);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr owner, string text, string title, uint type);

    /// <summary>Riga di comando: cartella da aprire, oppure --select e il file da mostrare.</summary>
    public static int Run(string[] args)
    {
        string? select = args is ["--select", var file, ..] ? Clean(file) : null;
        string? folder = select != null ? Path.GetDirectoryName(select) : args.Length > 0 ? Clean(args[0]) : null;
        return Open(folder, select) ? 0 : 1;
    }

    /// <summary>Windows scrive "C:\" tra virgolette, e la barra finale si mangia quella di chiusura.</summary>
    private static string Clean(string path)
    {
        path = path.Trim().Trim('"');
        return path.EndsWith(':') ? path + "\\" : path;
    }

    public static void OpenInBackground(string? folder = null, string? select = null) => Task.Run(() => Open(folder, select));

    /// <summary>Aspetta la risposta: va chiamata fuori dal thread dell'interfaccia.</summary>
    public static bool Open(string? folder, string? select = null)
    {
        // Le cartelle che non stanno su un disco, come il Pannello di controllo, restano a Windows
        if (folder != null && !Path.IsPathFullyQualified(folder))
        {
            WindowsExplorer.Open(folder);
            return true;
        }
        if (Ask($"open\t{folder}\t{select}", startIfClosed: true)) return true;
        NoteFailure();
        WindowsExplorer.Open(folder, select);
        return false;
    }

    /// <summary>Lo prepara senza aprire finestre.</summary>
    public static void Prepare() => Ask("ready", startIfClosed: true);

    /// <summary>NovaShell si chiude: se non ha finestre aperte si chiude anche lui.</summary>
    public static void Leave() => Ask("leave", startIfClosed: false);

    private static bool IsRunning
    {
        get
        {
            bool running = Mutex.TryOpenExisting(HostName, out var mutex);
            mutex?.Dispose();
            return running;
        }
    }

    private static bool Ask(string request, bool startIfClosed)
    {
        try
        {
            bool starting = !IsRunning;
            if (starting)
            {
                if (!startIfClosed) return true;
                Process.Start(new ProcessStartInfo(Environment.ProcessPath!, HostArgument) { UseShellExecute = false })?.Dispose();
            }
            using var limit = new CancellationTokenSource(starting ? StartTime : AnswerTime);
            return Send(request, limit.Token).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            App.Log($"L'esplora file di NovaShell non risponde ({ex.GetType().Name})");
            return false;
        }
    }

    private static async Task<bool> Send(string request, CancellationToken cancel)
    {
        // CurrentUserOnly: un altro utente non può né rispondere al posto suo né dargli ordini
        await using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(cancel).ConfigureAwait(false);
        // Solo chi è in primo piano può passare il posto: la finestra nuova deve comparire davanti
        if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out int host)) AllowSetForegroundWindow(host);
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(request + "\n"), cancel).ConfigureAwait(false);
        using var reader = new StreamReader(pipe, Encoding.UTF8);
        return await reader.ReadLineAsync(cancel).ConfigureAwait(false) == "ok";
    }

    /// <summary>Al secondo guasto in un minuto le cartelle tornano a Windows, e lo si dice.</summary>
    public static void NoteFailure()
    {
        try
        {
            Directory.CreateDirectory(App.DataFolder);
            var now = DateTime.UtcNow;
            bool again = File.Exists(FailureFile)
                && DateTime.TryParse(File.ReadAllText(FailureFile), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var last)
                && now - last < TimeSpan.FromMinutes(1);
            File.WriteAllText(FailureFile, now.ToString("O", CultureInfo.InvariantCulture));
            if (!again || !FolderDefault.IsOn) return;

            FolderDefault.Set(false);
            File.WriteAllText(GivenUpFile, "");
            App.Log("Due guasti in un minuto: le cartelle tornano a Esplora file di Windows");
            const uint warning = 0x30, front = 0x10000;
            new Thread(() => MessageBox(IntPtr.Zero,
                Lang.T("L'esplora file di NovaShell si è fermato due volte: le cartelle tornano ad aprirsi con quello di Windows.\n\nPuoi riaccenderlo in Impostazioni di NovaShell → Sistema.",
                    "NovaShell's file manager stopped twice: folders open with the Windows one again.\n\nYou can turn it back on in NovaShell settings → System."),
                "NovaShell", warning | front)).Start(); // in un thread vivo: il processo aspetta che lo si legga
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Log("Guasto dell'esplora file non annotato", ex);
        }
    }
}
