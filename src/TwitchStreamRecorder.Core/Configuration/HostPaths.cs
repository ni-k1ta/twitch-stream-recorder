namespace TwitchStreamRecorder.Core.Configuration;

/// <summary>Filesystem locations used by a recorder host.</summary>
/// <param name="ConfigFile">Settings JSON.</param>
/// <param name="DataDirectory">Telegram session database, update state, preview video.</param>
/// <param name="LogDirectory">Log files.</param>
/// <param name="DefaultOutputDirectory">Recordings when <see cref="RecorderSettings.OutputDirectory"/> is empty.</param>
public sealed record HostPaths(string ConfigFile, string DataDirectory, string LogDirectory, string DefaultOutputDirectory)
{
    public const string AppFolderName = "TwitchStreamRecorder";

    /// <summary>
    /// Headless mode: everything lives next to the config file (by default <c>recorder.json</c> next to the
    /// executable), exactly as in the original console recorder.
    /// </summary>
    public static HostPaths ForConsole(string? configFile)
    {
        var config = Path.GetFullPath(configFile ?? Path.Combine(AppContext.BaseDirectory, "recorder.json"));
        var dir = Path.GetDirectoryName(config)!;
        return new HostPaths(config, dir, dir, dir);
    }

    /// <summary>
    /// Desktop app: per-user config dir (%APPDATA% on Windows, $XDG_CONFIG_HOME or ~/.config on Linux)
    /// and the user's Videos folder for recordings.
    /// </summary>
    public static HostPaths ForDesktop()
    {
        var configRoot = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrEmpty(configRoot))
            configRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");

        var dataDir = Path.Combine(configRoot, OperatingSystem.IsWindows() ? AppFolderName : "twitch-stream-recorder");

        var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if (string.IsNullOrEmpty(videos))
            videos = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Videos");

        return new HostPaths(
            Path.Combine(dataDir, "settings.json"),
            dataDir,
            Path.Combine(dataDir, "logs"),
            Path.Combine(videos, AppFolderName));
    }

    public string ResolveOutputDirectory(RecorderSettings settings) =>
        string.IsNullOrWhiteSpace(settings.OutputDirectory)
            ? DefaultOutputDirectory
            : Path.GetFullPath(Environment.ExpandEnvironmentVariables(settings.OutputDirectory));
}
