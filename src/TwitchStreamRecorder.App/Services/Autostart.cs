using System.Runtime.Versioning;
using Microsoft.Win32;

namespace TwitchStreamRecorder.App.Services;

/// <summary>
/// "Run at login": HKCU\...\Run on Windows, an XDG autostart .desktop entry on Linux.
/// The app is started with <c>--minimized</c> (tray only).
/// </summary>
public static class Autostart
{
    private const string AppName = "TwitchStreamRecorder";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool IsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux();

    public static bool IsEnabled()
    {
        try
        {
            if (OperatingSystem.IsWindows()) return WindowsIsEnabled();
            if (OperatingSystem.IsLinux()) return File.Exists(DesktopFile());
        }
        catch { /* treat as disabled */ }

        return false;
    }

    public static void Set(bool enabled)
    {
        if (OperatingSystem.IsWindows())
        {
            WindowsSet(enabled);
        }
        else if (OperatingSystem.IsLinux())
        {
            var file = DesktopFile();
            if (!enabled)
            {
                if (File.Exists(file)) File.Delete(file);
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, $"""
                [Desktop Entry]
                Type=Application
                Name=Twitch Stream Recorder
                Comment=Records Twitch streams automatically
                Exec={Command()}
                Icon={Path.Combine(AppContext.BaseDirectory, "Assets", "app.png")}
                Terminal=false
                X-GNOME-Autostart-enabled=true
                """);
        }
    }

    private static string Command()
    {
        var exe = Environment.ProcessPath ?? "";
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var dll = Path.Combine(AppContext.BaseDirectory, "TwitchStreamRecorder.dll");
            return $"\"{exe}\" \"{dll}\" --minimized";
        }

        return $"\"{exe}\" --minimized";
    }

    private static string DesktopFile()
    {
        var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrEmpty(config))
            config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(config, "autostart", "twitch-stream-recorder.desktop");
    }

    [SupportedOSPlatform("windows")]
    private static bool WindowsIsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(AppName) is string value && value.Length > 0;
    }

    [SupportedOSPlatform("windows")]
    private static void WindowsSet(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(AppName, Command());
        else key.DeleteValue(AppName, throwOnMissingValue: false);
    }
}
