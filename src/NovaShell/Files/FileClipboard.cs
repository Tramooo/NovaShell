using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace NovaShell.Files;

/// <summary>File copiati e tagliati, nel modo che capiscono anche Esplora file e gli altri programmi.</summary>
internal static class FileClipboard
{
    private const string Effect = "Preferred DropEffect";

    /// <param name="effect">Copiare o spostare; null trascinando, dove lo decide chi li riceve.</param>
    public static DataObject DataFor(IEnumerable<string> paths, DragDropEffects? effect = null)
    {
        var list = new StringCollection();
        list.AddRange(paths.ToArray());
        var data = new DataObject();
        data.SetFileDropList(list);
        if (effect != null) data.SetData(Effect, new MemoryStream(BitConverter.GetBytes((int)effect)));
        return data;
    }

    public static bool Set(IEnumerable<string> paths, bool cut) =>
        Try(() => Clipboard.SetDataObject(DataFor(paths, cut ? DragDropEffects.Move : DragDropEffects.Copy | DragDropEffects.Link), copy: true));

    public static bool SetText(string text) => Try(() => Clipboard.SetDataObject(text, copy: true));

    public static bool HasFiles
    {
        get
        {
            bool has = false;
            Try(() => has = Clipboard.ContainsFileDropList());
            return has;
        }
    }

    public static (List<string> paths, bool cut) Get()
    {
        var paths = new List<string>();
        bool cut = false;
        Try(() =>
        {
            if (Clipboard.GetDataObject() is not { } data || data.GetData(DataFormats.FileDrop) is not string[] files) return;
            paths.AddRange(files);
            if (data.GetData(Effect) is MemoryStream stream && stream.Length >= 4)
                cut = (BitConverter.ToInt32(stream.ToArray(), 0) & (int)DragDropEffects.Move) != 0;
        });
        return (paths, cut);
    }

    public static void Clear() => Try(Clipboard.Clear);

    /// <summary>Un altro programma può tenere gli appunti occupati per un istante.</summary>
    private static bool Try(Action action)
    {
        for (int i = 0; i < 4; i++)
        {
            try
            {
                action();
                return true;
            }
            catch (ExternalException)
            {
                Thread.Sleep(25);
            }
        }
        return false;
    }
}
