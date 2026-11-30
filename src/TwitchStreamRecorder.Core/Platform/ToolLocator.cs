using System.Collections.Concurrent;

namespace TwitchStreamRecorder.Core.Platform;

public enum Tool { Ffmpeg, Ffprobe, Streamlink }

/// <summary>
/// Finds external tools. Unlike relying on the process PATH, this also sees tools installed while
/// the app is running (winget updates PATH only for new processes) and common install locations.
/// </summary>
public static class ToolLocator
{
    private static readonly ConcurrentDictionary<Tool, string> Cache = new();
    private static readonly ConcurrentDictionary<Tool, string> Overrides = new();

    public static string FileName(Tool tool) => tool switch
    {
        Tool.Ffmpeg => "ffmpeg",
        Tool.Ffprobe => "ffprobe",
        Tool.Streamlink => "streamlink",
        _ => throw new ArgumentOutOfRangeException(nameof(tool))
    };

    /// <summary>Sets explicit paths from the settings (empty = auto-detect).</summary>
    public static void Configure(string? ffmpegPath, string? streamlinkPath)
    {
        Overrides.Clear();
        Cache.Clear();

        if (!string.IsNullOrWhiteSpace(ffmpegPath))
        {
            var ffmpeg = Path.GetFullPath(Environment.ExpandEnvironmentVariables(ffmpegPath));
            Overrides[Tool.Ffmpeg] = ffmpeg;

            var probe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, ExeName("ffprobe"));
            if (File.Exists(probe)) Overrides[Tool.Ffprobe] = probe;
        }

        if (!string.IsNullOrWhiteSpace(streamlinkPath))
            Overrides[Tool.Streamlink] = Path.GetFullPath(Environment.ExpandEnvironmentVariables(streamlinkPath));
    }

    /// <summary>Forgets cached lookups (after installing or updating a tool).</summary>
    public static void Invalidate() => Cache.Clear();

    /// <summary>Full path of the tool, or <c>null</c> when it is not installed.</summary>
    public static string? Find(Tool tool)
    {
        if (Overrides.TryGetValue(tool, out var over))
            return File.Exists(over) ? over : null;

        if (Cache.TryGetValue(tool, out var cached) && File.Exists(cached))
            return cached;

        var found = Search(FileName(tool));
        if (found != null) Cache[tool] = found;
        return found;
    }

    /// <summary>Path to start the tool with: the resolved full path, or the bare name as a last resort.</summary>
    public static string Resolve(Tool tool) => Find(tool) ?? FileName(tool);

    private static string ExeName(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    private static string? Search(string name)
    {
        var exe = ExeName(name);

        foreach (var dir in CandidateDirectories())
        {
            try
            {
                var full = Path.Combine(dir, exe);
                if (File.Exists(full)) return full;
            }
            catch (ArgumentException) { /* malformed PATH entry */ }
        }

        return null;
    }

    private static IEnumerable<string> CandidateDirectories()
    {
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        IEnumerable<string> Split(string? path) =>
            (path ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                  .Select(Environment.ExpandEnvironmentVariables);

        var dirs = new List<string>();
        dirs.AddRange(Split(Environment.GetEnvironmentVariable("PATH")));

        if (OperatingSystem.IsWindows())
        {
            // Fresh PATH from the registry: picks up tools installed after this process started.
            dirs.AddRange(Split(Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User)));
            dirs.AddRange(Split(Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine)));

            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            dirs.Add(Path.Combine(local, "Microsoft", "WinGet", "Links"));
            dirs.Add(Path.Combine(programFiles, "Streamlink", "bin"));
            dirs.Add(Path.Combine(programFiles, "ffmpeg", "bin"));
            dirs.Add(@"C:\ProgramData\chocolatey\bin");

            // winget's portable FFmpeg package unpacks into a versioned folder.
            var packages = Path.Combine(local, "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(packages))
            {
                foreach (var pkg in SafeDirs(packages, "Gyan.FFmpeg*"))
                    dirs.AddRange(SafeDirs(pkg, "ffmpeg-*").Select(d => Path.Combine(d, "bin")));
            }
        }
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            dirs.AddRange(["/usr/local/bin", "/usr/bin", "/bin", "/snap/bin", Path.Combine(home, ".local", "bin")]);
        }

        foreach (var d in dirs)
            if (seen.Add(d)) yield return d;
    }

    private static IEnumerable<string> SafeDirs(string root, string pattern)
    {
        try { return Directory.EnumerateDirectories(root, pattern).ToList(); }
        catch { return []; }
    }
}
