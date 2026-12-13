using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace NovaShell.Services;

/// <summary>Il browser predefinito di Windows.</summary>
public static class Browser
{
    private const int ASSOCF_IS_PROTOCOL = 0x1000, ASSOCSTR_EXECUTABLE = 2;

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(int flags, int str, string assoc, string? extra, StringBuilder result, ref int length);

    /// <summary>Apre una finestra nuova, con la pagina iniziale scelta nel browser. Restituisce il nome del processo.</summary>
    public static string? Open()
    {
        // Si chiede a Windows: la voce UserChoice del registro può essere rimasta a una scelta vecchia
        var path = new StringBuilder(1024);
        int length = path.Capacity;
        int result = AssocQueryString(ASSOCF_IS_PROTOCOL, ASSOCSTR_EXECUTABLE, "https", null, path, ref length);
        try
        {
            if (result != 0) throw new InvalidOperationException($"Nessun browser predefinito (errore {result:X8})");
            Process.Start(new ProcessStartInfo(path.ToString()) { UseShellExecute = true });
            return Path.GetFileNameWithoutExtension(path.ToString());
        }
        catch (Exception ex)
        {
            App.Log("Browser non aperto", ex);
            return null;
        }
    }
}
