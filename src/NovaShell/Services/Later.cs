using System.Windows.Threading;

namespace NovaShell.Services;

/// <summary>Fa una cosa sola, una volta, dopo un po'.</summary>
public static class Later
{
    public static void Run(double milliseconds, Action action)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            action();
        };
        timer.Start();
    }
}
