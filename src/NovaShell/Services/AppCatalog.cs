using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfo
    {
        public IntPtr Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")]
    private static extern IntPtr SHGetFileInfo(IntPtr pidl, uint attributes, ref FileInfo info, int size, uint flags);

    [DllImport("shell32.dll")]
    private static extern int SHGetImageList(int size, ref Guid id, out IntPtr images);

    [DllImport("comctl32.dll")]
    private static extern IntPtr ImageList_GetIcon(IntPtr images, int index, uint flags);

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
            hIcon = IconOf(pidl);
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

    /// <summary>
    /// L'icona da 48 punti. Non con IconHelper di ManagedShell: tiene da parte un oggetto legato al primo thread che lo usa,
    /// e quando quello finisce (per esempio l'elenco delle app) non dà più icone a nessuno.
    /// </summary>
    private static IntPtr IconOf(IntPtr pidl)
    {
        const uint byPidl = 0x8, systemIndex = 0x4000, transparent = 1;
        const int extraLarge = 2;
        var info = new FileInfo();
        if (SHGetFileInfo(pidl, 0, ref info, Marshal.SizeOf<FileInfo>(), byPidl | systemIndex) == IntPtr.Zero) return IntPtr.Zero;
        var id = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"); // IImageList
        if (SHGetImageList(extraLarge, ref id, out IntPtr images) != 0) return IntPtr.Zero;
        IntPtr icon = ImageList_GetIcon(images, info.Index, transparent);
        Marshal.Release(images);
        return icon;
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
    public static void Launch(AppEntry app) => Launch(app.Name, app.ParsingName.Contains('!') ? app.ParsingName : @"shell:AppsFolder\" + app.ParsingName);

    /// <param name="target">Identificativo di un'app dello Store, oppure quello che aprirebbe Windows: un file o un indirizzo.</param>
    public static void Launch(string name, string target)
    {
        var thread = new Thread(() =>
        {
            if (TryLaunch(name, target)) return;
            Application.Current?.Dispatcher.BeginInvoke(() => MessageBox.Show(
                App.IsShellMode
                    ? Lang.T($"{name} non si è aperta. Alcune app di Windows funzionano solo con explorer attivo.", $"{name} did not open. Some Windows apps only work while explorer is running.")
                    : Lang.T($"{name} non si è aperta. I dettagli sono nel log di NovaShell.", $"{name} did not open. See the NovaShell log for details."),
                "NovaShell", MessageBoxButton.OK, MessageBoxImage.Information));
        })
        { IsBackground = true, Name = "Avvio app" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private static bool TryLaunch(string name, string target)
    {
        try
        {
            // L'AUMID delle app dello Store contiene '!': si attivano direttamente.
            if (target.Contains('!') && !Path.IsPathRooted(target) && !target.StartsWith("shell:"))
            {
                if (ShellHelper.ActivateApplication(target, string.Empty)) return true;
                App.Log($"Attivazione non riuscita: {name} ({target})");
                return false;
            }

            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true, WorkingDirectory = Path.IsPathRooted(target) ? Path.GetDirectoryName(target) : "" });
            return true;
        }
        catch (Exception ex)
        {
            App.Log($"Avvio non riuscito: {name} ({target})", ex);
            return false;
        }
    }
}