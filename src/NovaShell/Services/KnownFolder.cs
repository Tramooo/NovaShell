using System.IO;
using System.Runtime.InteropServices;

namespace NovaShell.Services;

/// <summary>Le cartelle dell'utente che .NET non conosce, anche se sono state spostate.</summary>
public static class KnownFolder
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(ref Guid folder, uint flags, IntPtr token, out IntPtr path);

    public static string Screenshots => Find("b7bede81-df94-4682-a7d8-57a52620b86f")
                                        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");

    public static string Downloads => Find("374de290-123f-4565-9164-39c4925e467b")
                                      ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    private static string? Find(string id)
    {
        var folder = new Guid(id);
        bool found = SHGetKnownFolderPath(ref folder, 0, IntPtr.Zero, out IntPtr path) == 0;
        string? result = found ? Marshal.PtrToStringUni(path) : null;
        Marshal.FreeCoTaskMem(path);
        return result;
    }
}
