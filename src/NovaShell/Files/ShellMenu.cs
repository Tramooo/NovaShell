using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using System.Windows.Threading;

namespace NovaShell.Files;

/// <summary>
/// Il menu completo di Windows. È l'unico punto in cui entra codice di altri programmi: può essere lento o guastarsi,
/// ed è anche per questo che l'esplora file è un processo a parte. Vive su un thread suo, così mentre si carica la finestra risponde.
/// </summary>
internal static class ShellMenu
{
    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFolder // gli elenchi vanno dichiarati LPArray: nelle interfacce COM il formato sottinteso è un altro
    {
        void ParseDisplayName(IntPtr owner, IntPtr context, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr eaten, out IntPtr pidl, IntPtr attributes);
        void EnumObjects(IntPtr owner, int flags, out IntPtr list);
        void BindToObject(IntPtr pidl, IntPtr context, ref Guid iid, out IntPtr result);
        void BindToStorage(IntPtr pidl, IntPtr context, ref Guid iid, out IntPtr result);
        [PreserveSig] int CompareIDs(IntPtr parameter, IntPtr a, IntPtr b);
        void CreateViewObject(IntPtr owner, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IContextMenu menu);
        void GetAttributesOf(uint count, [In, MarshalAs(UnmanagedType.LPArray)] IntPtr[] items, ref uint attributes);
        void GetUIObjectOf(IntPtr owner, uint count, [In, MarshalAs(UnmanagedType.LPArray)] IntPtr[] items, ref Guid iid, IntPtr reserved, [MarshalAs(UnmanagedType.Interface)] out IContextMenu menu);
    }

    [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref Command command);
        [PreserveSig] int GetCommandString(UIntPtr id, uint type, IntPtr reserved, [Out, MarshalAs(UnmanagedType.LPArray)] byte[] name, uint size);
    }

    [ComImport, Guid("bcfce0a0-ec17-11d0-8d10-00a0c90f2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref Command command);
        [PreserveSig] int GetCommandString(UIntPtr id, uint type, IntPtr reserved, [Out, MarshalAs(UnmanagedType.LPArray)] byte[] name, uint size);
        [PreserveSig] int HandleMenuMsg(uint message, IntPtr wParam, IntPtr lParam);
        [PreserveSig] int HandleMenuMsg2(uint message, IntPtr wParam, IntPtr lParam, IntPtr result);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Command
    {
        public int Size;
        public uint Mask;
        public IntPtr Owner, Verb, Parameters, Directory;
        public int Show;
        public uint HotKey;
        public IntPtr Icon, Title, VerbW, ParametersW, DirectoryW, TitleW;
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Place { public int X, Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr context, out IntPtr pidl, uint flags, out uint attributes);

    [DllImport("shell32.dll")]
    private static extern int SHBindToParent(IntPtr pidl, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellFolder folder, out IntPtr child);

    [DllImport("shell32.dll")]
    private static extern int SHBindToObject(IntPtr folder, IntPtr pidl, IntPtr context, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellFolder result);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr owner, IntPtr parameters);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Place point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    // Senza nome perché Microsoft non le documenta, ma ci sono da Windows 10 1903 e le usano in molti
    [DllImport("uxtheme.dll", EntryPoint = "#135")]
    private static extern int SetPreferredAppMode(int mode);

    private static Dispatcher? _thread;

    /// <summary>Menu scuro, come il resto: di suo sarebbe sempre bianco.</summary>
    private static void Darken()
    {
        try
        {
            const int alwaysDark = 2;
            SetPreferredAppMode(alwaysDark);
        }
        catch (EntryPointNotFoundException)
        {
            // resta chiaro
        }
    }

    /// <summary>Lo mostra sotto il mouse ed esegue la voce scelta.</summary>
    /// <param name="paths">Vuoto per il menu della cartella stessa. Altrimenti tutti nella stessa cartella.</param>
    /// <returns>Vero se è stato scelto «Rinomina», che tocca a chi mostra i file.</returns>
    public static Task<bool> Show(IntPtr window, string folder, IReadOnlyList<string> paths)
    {
        if (_thread == null)
        {
            // Resta vivo: riquadri come «Proprietà» appartengono al thread che li ha aperti
            using var ready = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                Darken();
                _thread = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            }) { IsBackground = true, Name = "Menu di Windows" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();
        }
        GetCursorPos(out var at);
        return _thread!.InvokeAsync(() => ShowHere(window, folder, paths, at)).Task;
    }

    private static bool ShowHere(IntPtr main, string folder, IReadOnlyList<string> paths, Place at)
    {
        const int popup = unchecked((int)0x80000000);
        using var window = new HwndSource(new HwndSourceParameters("NovaShell menu", 0, 0) { WindowStyle = popup, ParentWindow = main });
        var pidls = new List<IntPtr>();
        IntPtr menu = IntPtr.Zero;
        HwndSourceHook? hook = null;
        try
        {
            if (ContextFor(main, folder, paths, pidls) is not { } context) return false;

            const uint canRename = 0x10, pickCommand = 0x100, rightButton = 0x2;
            menu = CreatePopupMenu();
            if (context.QueryContextMenu(menu, 0, 1, 0x7FFF, canRename) < 0) return false;

            // I sottomenu (Invia a, Apri con) si riempiono e si disegnano solo se il menu riceve i messaggi della finestra
            if (context is IContextMenu3 live)
            {
                hook = (IntPtr _, int message, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                {
                    const int initPopup = 0x117, drawItem = 0x2B, measureItem = 0x2C;
                    if (message is initPopup or drawItem or measureItem && live.HandleMenuMsg((uint)message, wParam, lParam) == 0) handled = true;
                    return IntPtr.Zero;
                };
                window.AddHook(hook);
            }
            SetForegroundWindow(window.Handle); // altrimenti un clic altrove non lo chiuderebbe
            int chosen = TrackPopupMenuEx(menu, pickCommand | rightButton, at.X, at.Y, window.Handle, IntPtr.Zero);
            SetForegroundWindow(main);
            if (chosen == 0) return false;

            var verb = new byte[512];
            const uint verbName = 4;
            if (context.GetCommandString(new UIntPtr((uint)chosen - 1), verbName, IntPtr.Zero, verb, 255) == 0
                && Encoding.Unicode.GetString(verb).Split('\0')[0].Equals("rename", StringComparison.OrdinalIgnoreCase)) return true;

            const uint unicode = 0x4000, hasPoint = 0x20000000;
            var command = new Command
            {
                Size = Marshal.SizeOf<Command>(), Mask = unicode | hasPoint, Owner = main, Show = 1, X = at.X, Y = at.Y,
                Verb = chosen - 1, VerbW = chosen - 1, Directory = Marshal.StringToHGlobalAnsi(folder), DirectoryW = Marshal.StringToHGlobalUni(folder),
            };
            context.InvokeCommand(ref command);
            Marshal.FreeHGlobal(command.Directory);
            Marshal.FreeHGlobal(command.DirectoryW);
            return false;
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidCastException or ArgumentException)
        {
            FilesHost.Note("Menu di Windows non mostrato", ex);
            return false;
        }
        finally
        {
            if (hook != null) window.RemoveHook(hook);
            if (menu != IntPtr.Zero) DestroyMenu(menu);
            foreach (IntPtr pidl in pidls) Marshal.FreeCoTaskMem(pidl);
        }
    }

    private static IContextMenu? ContextFor(IntPtr owner, string folder, IReadOnlyList<string> paths, List<IntPtr> pidls)
    {
        var folderId = typeof(IShellFolder).GUID;
        var menuId = typeof(IContextMenu).GUID;
        IContextMenu context;
        if (paths.Count == 0)
        {
            if (SHParseDisplayName(folder, IntPtr.Zero, out IntPtr own, 0, out _) != 0) return null;
            pidls.Add(own);
            if (SHBindToObject(IntPtr.Zero, own, IntPtr.Zero, ref folderId, out var itself) != 0) return null;
            itself.CreateViewObject(owner, ref menuId, out context);
            return context;
        }
        IShellFolder? parent = null;
        var children = new List<IntPtr>();
        foreach (string path in paths)
        {
            if (SHParseDisplayName(path, IntPtr.Zero, out IntPtr pidl, 0, out _) != 0) continue;
            pidls.Add(pidl);
            if (SHBindToParent(pidl, ref folderId, out parent, out IntPtr child) == 0) children.Add(child);
        }
        if (parent == null || children.Count == 0) return null;
        parent.GetUIObjectOf(owner, (uint)children.Count, children.ToArray(), ref menuId, IntPtr.Zero, out context);
        return context;
    }
}
