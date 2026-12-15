using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using NovaShell.Services;

namespace NovaShell.Files;

/// <summary>
/// Fa aprire le cartelle a NovaShell anche dagli altri programmi. Aggiunge una voce nostra alle cartelle e ai dischi, solo per questo
/// utente, e la rende quella del doppio clic: le voci di Windows restano, e togliendo la nostra tutto torna com'era.
/// </summary>
internal static class FolderDefault
{
    private const string Verb = "novashell", Previous = "Precedente";
    private static readonly string[] Shells = [@"Software\Classes\Directory\shell", @"Software\Classes\Drive\shell"];

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int change, uint flags, IntPtr a, IntPtr b);

    public static bool IsOn
    {
        get
        {
            using var shell = Registry.CurrentUser.OpenSubKey(Shells[0]);
            return shell?.GetValue("") is Verb;
        }
    }

    public static void Set(bool on)
    {
        try
        {
            if (on) File.Delete(FilesClient.GivenUpFile);
            bool changed = false;
            foreach (string path in Shells) changed |= on ? Add(path) : Remove(path);
            const int associations = 0x8000000;
            if (changed) SHChangeNotify(associations, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            App.Log("Programma predefinito per le cartelle non cambiato", ex);
        }
    }

    private static bool Add(string path)
    {
        string wanted = $"\"{Environment.ProcessPath}\" {FilesClient.OpenArgument} \"%1\"";
        using var shell = Registry.CurrentUser.CreateSubKey(path);
        using var verb = shell.CreateSubKey(Verb);
        using var command = verb.CreateSubKey("command");
        if (shell.GetValue("") is Verb && command.GetValue("") as string == wanted) return false;
        verb.SetValue("", Lang.T("Apri in NovaShell", "Open in NovaShell"));
        command.SetValue("", wanted);
        // Una scelta fatta con un altro programma va rimessa quando ci togliamo
        if (shell.GetValue("") is string other && other != Verb) verb.SetValue(Previous, other);
        shell.SetValue("", Verb);
        return true;
    }

    private static bool Remove(string path)
    {
        using var shell = Registry.CurrentUser.OpenSubKey(path, writable: true);
        if (shell == null) return false;
        bool changed = false;
        if (shell.GetValue("") is Verb)
        {
            using var verb = shell.OpenSubKey(Verb);
            if (verb?.GetValue(Previous) is string other) shell.SetValue("", other);
            else shell.DeleteValue("", throwOnMissingValue: false);
            changed = true;
        }
        shell.DeleteSubKeyTree(Verb, throwOnMissingSubKey: false);
        return changed;
    }
}
