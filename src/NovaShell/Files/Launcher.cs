using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using NovaShell.Services;

namespace NovaShell.Files;

/// <summary>Apre i file con il loro programma, fuori dal thread della finestra: un programma lento non la blocca.</summary>
internal static class Launcher
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenAsInfo
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string File;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Class;
        public uint Flags;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHOpenWithDialog(IntPtr owner, ref OpenAsInfo info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SHObjectProperties(IntPtr owner, uint type, string name, string? page);

    /// <param name="failed">Motivo per cui non si è aperto. Chiamata da un altro thread.</param>
    public static void Open(string path, Action<string>? failed = null, string? arguments = null) => OnThread(() =>
    {
        try
        {
            string? folder = path.Contains(":\\") || path.StartsWith(@"\\") ? Path.GetDirectoryName(path) : null;
            Process.Start(new ProcessStartInfo(path, arguments ?? "") { UseShellExecute = true, WorkingDirectory = folder ?? "" });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1155) // nessun programma per questo tipo di file
        {
            AskProgram(path);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // annullato da chi lo usa
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            failed?.Invoke(ex.Message);
        }
    });

    public static void OpenWith(string path) => OnThread(() => AskProgram(path));

    private static void AskProgram(string path)
    {
        const uint allowRegistration = 1, run = 4;
        var info = new OpenAsInfo { File = path, Flags = allowRegistration | run };
        SHOpenWithDialog(IntPtr.Zero, ref info);
    }

    /// <summary>Dal thread della finestra: il riquadro vive finché vive lei.</summary>
    public static void ShowProperties(IntPtr owner, string path) => SHObjectProperties(owner, 2, path, null);

    /// <summary>Se il collegamento porta a una cartella, quale: altrimenti la aprirebbe Windows.</summary>
    public static Task<string?> FolderBehind(string shortcut)
    {
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        OnThread(() =>
        {
            string? folder = null;
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
                string target = shell.CreateShortcut(shortcut).TargetPath;
                if (Directory.Exists(target)) folder = target;
            }
            catch (Exception ex) when (ex is COMException or IOException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                // si apre come un file qualsiasi
            }
            done.SetResult(folder);
        });
        return done.Task;
    }

    public static void OpenTerminal(string folder) => OnThread(() =>
    {
        try
        {
            Process.Start(new ProcessStartInfo("wt.exe", $"-d \"{folder.TrimEnd('\\')}{(folder.EndsWith(":\\") ? "\\\\" : "")}\"") { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            Process.Start(new ProcessStartInfo("powershell.exe") { UseShellExecute = true, WorkingDirectory = folder }); // Terminale di Windows non installato
        }
    });

    private static void OnThread(Action action)
    {
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                FilesHost.Note("Apertura non riuscita", ex);
            }
        }) { IsBackground = true, Name = "Apertura" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }
}
