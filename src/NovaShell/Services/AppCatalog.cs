using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ManagedShell.Common.Enums;
using ManagedShell.Common.Helpers;

namespace NovaShell.Services;

/// <summary>Un'app installata, presa da shell:AppsFolder (app classiche + app dello Store).</summary>
public sealed class AppEntry : INotifyPropertyChanged
{
    public required string Name { get; init; }

    /// <summary>Nome di parsing dentro shell:AppsFolder (AUMID o percorso).</summary>
    public required string ParsingName { get; init; }

    private ImageSource? _icon;
    public ImageSource? Icon
    {
        get => _icon;
        set { _icon = value; OnPropertyChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class AppCatalog
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bindingContext, out IntPtr pidl, uint sfgaoIn, out uint psfgaoOut);

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr pv);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    /// <summary>Legge l'elenco delle app. Va chiamato su un thread STA (il thread della UI va bene).</summary>
    public static List<AppEntry> LoadApps()
    {
        var result = new List<AppEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application")!;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic folder = shell.NameSpace("shell:AppsFolder");
            foreach (dynamic item in folder.Items())
            {
                string name = item.Name;
                string path = item.Path;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path)) continue;
                if (IsNoise(name, path)) continue;
                if (!seen.Add(name + "|" + path)) continue;
                result.Add(new AppEntry { Name = name, ParsingName = path });
            }
        }
        catch (Exception ex)
        {
            App.Log("Impossibile leggere shell:AppsFolder", ex);
        }

        return result.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Esclude disinstallatori, guide e link web che finiscono nel menu Start.</summary>
    private static bool IsNoise(string name, string path)
    {
        string n = name.ToLowerInvariant();
        if (n.StartsWith("uninstall") || n.StartsWith("disinstalla")) return true;
        if (path.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return true;
        if (path.EndsWith(".url", StringComparison.OrdinalIgnoreCase)) return true;
        if (path.EndsWith(".chm", StringComparison.OrdinalIgnoreCase)) return true;
        if (path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) return true;
        if (path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static ImageSource? LoadIcon(AppEntry app) => LoadIcon(@"shell:AppsFolder\" + app.ParsingName);

    /// <param name="path">Un file, oppure un elemento di shell:AppsFolder.</param>
    public static ImageSource? LoadIcon(string path)
    {
        IntPtr pidl = IntPtr.Zero, hIcon = IntPtr.Zero;
        try
        {
            if (SHParseDisplayName(path, IntPtr.Zero, out pidl, 0, out _) != 0) return null;
            hIcon = IconHelper.GetIconByPidl(pidl, IconSize.ExtraLarge);
            return ImageOf(hIcon);
        }
        catch (Exception ex)
        {
            App.Log($"Icona non caricata per {path}", ex);
            return null;
        }
        finally
        {
            if (hIcon != IntPtr.Zero) DestroyIcon(hIcon);
            if (pidl != IntPtr.Zero) CoTaskMemFree(pidl);
        }
    }

    private static ImageSource? ImageOf(IntPtr hIcon)
    {
        if (hIcon == IntPtr.Zero) return null;
        var image = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        image.Freeze();
        return image;
    }

    /// <summary>
    /// Avvia l'app su un thread a parte: senza explorer l'attivazione di un'app UWP può restare
    /// in attesa per un minuto, e non deve bloccare barra e launcher.
    /// </summary>
    public static void Launch(AppEntry app)
    {
        var thread = new Thread(() =>
        {
            if (TryLaunch(app)) return;
            Application.Current?.Dispatcher.BeginInvoke(() => MessageBox.Show(
                App.IsShellMode
                    ? Lang.T($"{app.Name} non si è aperta. Alcune app di Windows funzionano solo con explorer attivo.", $"{app.Name} did not open. Some Windows apps only work while explorer is running.")
                    : Lang.T($"{app.Name} non si è aperta. I dettagli sono nel log di NovaShell.", $"{app.Name} did not open. See the NovaShell log for details."),
                "NovaShell", MessageBoxButton.OK, MessageBoxImage.Information));
        })
        { IsBackground = true, Name = "Avvio app" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private static bool TryLaunch(AppEntry app)
    {
        try
        {
            // L'AUMID delle app dello Store contiene '!': si attivano direttamente.
            if (app.ParsingName.Contains('!'))
            {
                if (ShellHelper.ActivateApplication(app.ParsingName, string.Empty)) return true;
                App.Log($"Attivazione non riuscita: {app.Name} ({app.ParsingName})");
                return false;
            }

            Process.Start(new ProcessStartInfo(@"shell:AppsFolder\" + app.ParsingName) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            App.Log($"Avvio non riuscito: {app.Name} ({app.ParsingName})", ex);
            return false;
        }
    }
}