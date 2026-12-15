using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace NovaShell.Files;

/// <summary>Un programma che tiene aperto un file.</summary>
public sealed record FileUser(int Process, string Name)
{
    public bool IsUs => Process == Environment.ProcessId;
}

/// <summary>Perché un'operazione non può partire.</summary>
/// <param name="Paths">Le voci chieste che sono occupate.</param>
/// <param name="Example">Uno dei file occupati, anche in fondo a una cartella.</param>
public sealed record Locked(IReadOnlyList<string> Paths, string Example, IReadOnlyList<FileUser> Users);

/// <summary>Scopre quale programma tiene occupato un file. Il nome lo dice il Gestore riavvio di Windows, quello degli aggiornamenti.</summary>
public static class FileLocks
{
    private const int MostFiles = 3000, SharingViolation = 32, LockViolation = 33, MoreData = 234;
    private static readonly TimeSpan LongestLook = TimeSpan.FromSeconds(2);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct UniqueProcess
    {
        public int Process;
        public System.Runtime.InteropServices.ComTypes.FILETIME Started;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessInfo
    {
        public UniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Service;
        public int Type;
        public uint Status, Session;
        [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint session, int flags, char[] key);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint session);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint session, uint files, string[] names, uint processes, IntPtr list, uint services, IntPtr serviceNames);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] ProcessInfo[]? list, out uint reasons);

    /// <summary>Se Windows rifiuterebbe di eliminare o spostare qualcosa perché è in uso. Null se è tutto libero, o se non si capisce.</summary>
    public static Task<Locked?> Check(IReadOnlyList<string> paths) => Task.Run(() =>
    {
        var busy = new List<string>();
        var examples = new List<string>();
        var started = Stopwatch.StartNew();
        foreach (string path in paths)
        {
            if (started.Elapsed > LongestLook) break;
            var held = FilesOf(path, started).Where(IsHeld).Take(20).ToList();
            if (held.Count == 0) continue;
            busy.Add(path);
            examples.AddRange(held);
        }
        return busy.Count == 0 ? null : new Locked(busy, examples[0], UsersOf(examples));
    });

    /// <summary>Chi ha aperto questi file, anche se non impedisce niente.</summary>
    public static Task<IReadOnlyList<FileUser>> Who(string path) => Task.Run(() => UsersOf(FilesOf(path, Stopwatch.StartNew()).ToList()));

    /// <summary>Il file, o la cartella con i file che contiene.</summary>
    private static IEnumerable<string> FilesOf(string path, Stopwatch started)
    {
        if (!Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return [path];
        var inside = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        return Directory.EnumerateFiles(path, "*", inside).Take(MostFiles).TakeWhile(_ => started.Elapsed < LongestLook);
    }

    /// <summary>Chiede il permesso di eliminarlo, senza farlo: è la stessa domanda che farà Windows.</summary>
    private static bool IsHeld(string path)
    {
        const uint delete = 0x10000, shareAll = 7, openExisting = 3, backup = 0x02000000, noRecall = 0x00100000, linkItself = 0x00200000;
        var handle = CreateFileW(path, delete, shareAll, IntPtr.Zero, openExisting, backup | noRecall | linkItself, IntPtr.Zero);
        if (handle != new IntPtr(-1))
        {
            CloseHandle(handle);
            return false;
        }
        return Marshal.GetLastPInvokeError() is SharingViolation or LockViolation;
    }

    private static IReadOnlyList<FileUser> UsersOf(IReadOnlyList<string> files)
    {
        // Con una cartella, e con certi percorsi di rete, il Gestore riavvio rifiuta tutto l'elenco
        var names = files.Where(File.Exists).ToArray();
        if (names.Length == 0 || RmStartSession(out uint session, 0, new char[33]) != 0) return [];
        try
        {
            if (RmRegisterResources(session, (uint)names.Length, names, 0, IntPtr.Zero, 0, IntPtr.Zero) != 0) return [];
            uint count = 0;
            ProcessInfo[]? list = null;
            int result = RmGetList(session, out uint needed, ref count, null, out _);
            for (int i = 0; result == MoreData && i < 4; i++) // nel frattempo può aggiungersene un altro
            {
                count = needed + 2;
                list = new ProcessInfo[count];
                result = RmGetList(session, out needed, ref count, list, out _);
            }
            if (result != 0 || list == null) return [];
            return list.Take((int)count).Select(p => new FileUser(p.Process.Process, NameOf(p))).DistinctBy(u => u.Name).ToList();
        }
        finally
        {
            RmEndSession(session);
        }
    }

    private static string NameOf(ProcessInfo info)
    {
        if (info.Name.Length > 0) return info.Name;
        try
        {
            using var process = Process.GetProcessById(info.Process.Process);
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return $"#{info.Process.Process}";
        }
    }
}
