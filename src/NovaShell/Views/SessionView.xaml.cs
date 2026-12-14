using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ManagedShell.Common.Helpers;

namespace NovaShell.Views;

public partial class SessionView : UserControl, IDrawerContent
{
    public const double Depth = 230;

    /// <summary>Pulsanti da 42, due linee da 11 e i margini.</summary>
    public static double Length => (App.IsShellMode ? 8 : 7) * 42 + 2 * 11 + 16;

    public event Action? CloseRequested;

    public SessionView()
    {
        InitializeComponent();
        // Se explorer è già attivo sotto, basta "Esci da NovaShell"
        if (!App.IsShellMode) RestoreExplorer.Visibility = Visibility.Collapsed;
    }

    public void OnOpened() => Dispatcher.BeginInvoke(DispatcherPriority.Input, () => LockButton.Focus());

    public void OnClosed()
    {
    }

    private void Run(Action action)
    {
        CloseRequested?.Invoke();
        action();
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => Run(App.Instance.ShowSettings);
    private void TaskManager_Click(object sender, RoutedEventArgs e) => Run(() => ShellHelper.StartTaskManager());
    private void Lock_Click(object sender, RoutedEventArgs e) => Run(() => ShellHelper.Lock());
    private void Logoff_Click(object sender, RoutedEventArgs e) => Run(() => ShellHelper.Logoff());
    private void Restart_Click(object sender, RoutedEventArgs e) => Run(() => RunShutdown("/r /t 0"));
    private void Shutdown_Click(object sender, RoutedEventArgs e) => Run(() => RunShutdown("/s /t 0"));
    private void RestoreExplorer_Click(object sender, RoutedEventArgs e) => App.Instance.RestoreExplorerAndExit();
    private void Exit_Click(object sender, RoutedEventArgs e) => App.Instance.ExitShell();

    internal static void RunShutdown(string args) =>
        Process.Start(new ProcessStartInfo("shutdown.exe", args) { CreateNoWindow = true, UseShellExecute = false });
}
