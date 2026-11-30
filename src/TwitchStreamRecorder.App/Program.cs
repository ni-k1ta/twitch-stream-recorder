using Avalonia;
using TwitchStreamRecorder.App.Services;

namespace TwitchStreamRecorder.App;

internal static class Program
{
    /// <summary>Set by <c>--minimized</c> (used by autostart): start in the tray without showing the window.</summary>
    public static bool StartMinimized { get; private set; }

    public static SingleInstance? Instance { get; private set; }

    [STAThread]
    public static int Main(string[] args)
    {
        StartMinimized = args.Contains("--minimized");

        using var instance = new SingleInstance();
        if (!instance.IsFirst)
        {
            SingleInstance.SignalFirstInstance();
            return 0;
        }

        Instance = instance;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
    }

    // Also used by the visual designer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
                  .UsePlatformDetect()
                  .WithInterFont()
                  .LogToTrace();
}
