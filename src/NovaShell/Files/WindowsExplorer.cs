using System.Diagnostics;
using System.IO;

namespace NovaShell.Files;

/// <summary>Esplora file di Windows: il ripiego quando il nostro non può.</summary>
internal static class WindowsExplorer
{
    private static readonly string Program = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    /// <param name="select">File da mostrare scelto, dentro la sua cartella.</param>
    public static void Open(string? folder, string? select = null)
    {
        // Chiamato per nome apre la sua finestra, senza passare dal programma predefinito per le cartelle: non può richiamare noi
        string arguments = select != null ? $"/select,\"{select}\"" : folder != null ? $"\"{folder}\"" : "";
        try
        {
            Process.Start(new ProcessStartInfo(Program, arguments) { UseShellExecute = false })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            App.Log("Esplora file di Windows non si è aperto", ex);
        }
    }
}
