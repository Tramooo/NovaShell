using System.IO;
using System.Runtime.InteropServices;

namespace NovaShell.Files;

public enum SortBy { Name, Date, Type, Size }

/// <summary>Un file o una cartella, con quello che si sa dalla sola lettura dell'elenco: niente altre domande al disco.</summary>
public sealed record FileItem(string Path, string Name, bool IsFolder, long Size, DateTime Modified, FileAttributes Attributes)
{
    // Su OneDrive ma non sul PC: leggerli li scaricherebbe
    private const FileAttributes RecallOnOpen = (FileAttributes)0x40000, RecallOnRead = (FileAttributes)0x400000;

    public bool IsHidden => (Attributes & FileAttributes.Hidden) != 0;
    public bool IsOnlineOnly => (Attributes & (FileAttributes.Offline | RecallOnOpen | RecallOnRead)) != 0;
    public string Extension => IsFolder ? "" : System.IO.Path.GetExtension(Name).ToLowerInvariant();

    /// <summary>Per i risultati della ricerca: la cartella che lo contiene, a partire da quella cercata.</summary>
    public string Place { get; init; } = "";

    /// <summary>Per una cartella: se <see cref="Size"/> è il peso di ciò che contiene, e non ancora zero.</summary>
    public bool IsWeighed { get; init; }

    /// <summary>La stessa voce con il peso della cartella, se si conosce.</summary>
    public FileItem Weighed() => IsFolder && FolderSizes.Known(Path) is { } size && (!IsWeighed || size.Bytes != Size) ? this with { Size = size.Bytes, IsWeighed = true } : this;

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string a, string b);

    /// <summary>Prima le cartelle (per peso invece stanno insieme ai file), poi l'ordine scelto; a parità, il nome come lo ordina Windows (2 prima di 10).</summary>
    public static Comparison<FileItem> Order(SortBy by, bool descending) => (a, b) =>
    {
        if (a.IsFolder != b.IsFolder && by != SortBy.Size) return a.IsFolder ? -1 : 1;
        int result = by switch
        {
            SortBy.Date => a.Modified.CompareTo(b.Modified),
            SortBy.Type => string.Compare(a.Extension, b.Extension, StringComparison.OrdinalIgnoreCase),
            SortBy.Size => a.Size.CompareTo(b.Size),
            _ => 0,
        };
        if (result == 0 && by != SortBy.Name) return StrCmpLogicalW(a.Name, b.Name);
        if (by == SortBy.Name) result = StrCmpLogicalW(a.Name, b.Name);
        if (result == 0) result = string.CompareOrdinal(a.Path, b.Path);
        return descending ? -result : result;
    };
}
