using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Media;
using Microsoft.Win32;

namespace NovaShell.Services;

/// <summary>
/// Porta i colori della shell nelle app di Windows: modalità scura e colore principale.
/// I valori dell'utente sono salvati su file prima di toccarli, così si ripristinano anche dopo un crash.
/// </summary>
public static class WindowsColors
{
    private const string Themes = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string Accent = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent";
    private const string Dwm = @"Software\Microsoft\Windows\DWM";
    private const string Desktop = @"Control Panel\Desktop";

    private static readonly (string key, string name)[] Touched =
    [
        (Themes, "AppsUseLightTheme"), (Themes, "SystemUsesLightTheme"),
        (Accent, "AccentPalette"), (Accent, "AccentColorMenu"), (Accent, "StartColorMenu"),
        (Dwm, "AccentColor"), (Dwm, "ColorizationColor"), (Dwm, "ColorizationAfterglow"),
        (Desktop, "AutoColorization"),
    ];

    private sealed record Saved(string Key, string Name, RegistryValueKind Kind, string? Value);

    private static string BackupFile => Path.Combine(App.DataFolder, "colori-windows.json");

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, int msg, IntPtr wParam, string lParam, int flags, int timeout, out IntPtr result);

    /// <param name="shades">Sette tonalità dalla più chiara alla più scura; la quarta è il colore principale.</param>
    public static void Apply(Color[] shades)
    {
        try
        {
            // Senza copia dei valori originali non si tocca niente
            if (!File.Exists(BackupFile)) SaveOriginals();

            using (var themes = Registry.CurrentUser.CreateSubKey(Themes))
            {
                themes.SetValue("AppsUseLightTheme", 0);
                themes.SetValue("SystemUsesLightTheme", 0);
            }
            using (var desktop = Registry.CurrentUser.CreateSubKey(Desktop))
                desktop.SetValue("AutoColorization", 0); // altrimenti Windows sceglierebbe da sé un altro colore

            using (var accent = Registry.CurrentUser.CreateSubKey(Accent))
            {
                var palette = accent.GetValue("AccentPalette") as byte[];
                if (palette is not { Length: 32 }) palette = new byte[32];
                for (int i = 0; i < 7; i++)
                    (palette[i * 4], palette[i * 4 + 1], palette[i * 4 + 2], palette[i * 4 + 3]) = (shades[i].R, shades[i].G, shades[i].B, 0);
                accent.SetValue("AccentPalette", palette, RegistryValueKind.Binary);
                accent.SetValue("AccentColorMenu", Abgr(shades[3]));
                accent.SetValue("StartColorMenu", Abgr(shades[4]));
            }
            using (var dwm = Registry.CurrentUser.CreateSubKey(Dwm))
            {
                var c = shades[3];
                int argb = unchecked((int)0xC4000000) | c.R << 16 | c.G << 8 | c.B;
                dwm.SetValue("AccentColor", Abgr(c));
                dwm.SetValue("ColorizationColor", argb);
                dwm.SetValue("ColorizationAfterglow", argb);
            }
            Task.Run(Broadcast);
        }
        catch (Exception ex)
        {
            App.Log("Colori di Windows non impostati", ex);
        }
    }

    /// <summary>Rimette i colori che c'erano prima di NovaShell.</summary>
    public static void Restore()
    {
        try
        {
            if (!File.Exists(BackupFile)) return;
            foreach (var saved in JsonSerializer.Deserialize<Saved[]>(File.ReadAllText(BackupFile))!)
            {
                using var key = Registry.CurrentUser.CreateSubKey(saved.Key);
                if (saved.Value == null) key.DeleteValue(saved.Name, throwOnMissingValue: false);
                else if (saved.Kind == RegistryValueKind.DWord) key.SetValue(saved.Name, int.Parse(saved.Value), saved.Kind);
                else if (saved.Kind == RegistryValueKind.Binary) key.SetValue(saved.Name, Convert.FromBase64String(saved.Value), saved.Kind);
                else key.SetValue(saved.Name, saved.Value, RegistryValueKind.String);
            }
            File.Delete(BackupFile);
            Broadcast();
        }
        catch (Exception ex)
        {
            App.Log("Colori di Windows non ripristinati", ex);
        }
    }

    private static void SaveOriginals()
    {
        var saved = Touched.Select(t =>
        {
            using var key = Registry.CurrentUser.OpenSubKey(t.key);
            object? value = key?.GetValue(t.name);
            return value == null
                ? new Saved(t.key, t.name, RegistryValueKind.None, null)
                : new Saved(t.key, t.name, key!.GetValueKind(t.name), value is byte[] bytes ? Convert.ToBase64String(bytes) : value.ToString());
        }).ToArray();
        Directory.CreateDirectory(App.DataFolder);
        File.WriteAllText(BackupFile, JsonSerializer.Serialize(saved));
    }

    private static int Abgr(Color c) => unchecked((int)0xFF000000) | c.B << 16 | c.G << 8 | c.R;

    /// <summary>Avvisa le app aperte, che si ricolorano subito.</summary>
    private static void Broadcast()
    {
        const int WM_SETTINGCHANGE = 0x1A, SMTO_ABORTIFHUNG = 2;
        SendMessageTimeout(new IntPtr(0xFFFF), WM_SETTINGCHANGE, IntPtr.Zero, "ImmersiveColorSet", SMTO_ABORTIFHUNG, 100, out _);
    }
}
