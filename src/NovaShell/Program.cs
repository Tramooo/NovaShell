using NovaShell.Files;

namespace NovaShell;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Aprire una cartella è solo una richiesta all'esplora file già pronto: non serve caricare l'interfaccia
        if (args.Length > 0 && args[0].Equals(FilesClient.OpenArgument, StringComparison.OrdinalIgnoreCase)) return FilesClient.Run(args[1..]);

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
