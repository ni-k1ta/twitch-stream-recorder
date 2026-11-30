using System.Diagnostics;

namespace TwitchStreamRecorder.App.Services;

/// <summary>Opens folders / files / URLs with the system handler (Explorer, xdg-open, open).</summary>
public static class PlatformShell
{
    public static void Open(string target)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            }
            else
            {
                var opener = OperatingSystem.IsMacOS() ? "open" : "xdg-open";
                var psi = new ProcessStartInfo(opener) { UseShellExecute = false };
                psi.ArgumentList.Add(target);
                Process.Start(psi);
            }
        }
        catch
        {
            // nothing sensible to do if the desktop has no handler
        }
    }

    public static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Open(path);
    }
}
