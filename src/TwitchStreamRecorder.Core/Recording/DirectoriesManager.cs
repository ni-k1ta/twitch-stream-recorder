using System.Text.RegularExpressions;

namespace TwitchStreamRecorder.Core.Recording;

/// <summary>
/// Output layout:
/// <code>
/// &lt;output&gt;/&lt;login&gt;_yyyy-MM-dd/            session (one per day)
///     buffer_HH_mm/buffer0.ts ...           raw Streamlink capture
///     result_HH_mm_FINISHED/rec000_*.mp4    transcoded VOD (+ 720p/ while uploading)
/// </code>
/// </summary>
public static partial class DirectoriesManager
{
    [GeneratedRegex(@"^.+_\d{4}-\d{2}-\d{2}$")]
    private static partial Regex SessionNameRegex();

    public static string CreateSessionDirectory(string outputRoot, string twitchChannelLogin)
    {
        var safeLogin = Path.GetInvalidFileNameChars().Aggregate(twitchChannelLogin, (s, c) => s.Replace(c, '_'));
        return CreateTimestampedDirectory(outputRoot, safeLogin, "yyyy-MM-dd");
    }

    public static string CreateRecordBufferDirectory(string sessionDirectory) => CreateTimestampedDirectory(sessionDirectory, "buffer", "HH_mm");

    public static string CreateTranscodeResultDirectory(string sessionDirectory) => CreateTimestampedDirectory(sessionDirectory, "result", "HH_mm");

    /// <summary>Session directories created by the recorder (never anything else in the output folder).</summary>
    public static IEnumerable<DirectoryInfo> EnumerateSessions(string outputRoot)
    {
        if (!Directory.Exists(outputRoot)) return [];

        return new DirectoryInfo(outputRoot)
            .EnumerateDirectories("*_*", SearchOption.TopDirectoryOnly)
            .Where(d => SessionNameRegex().IsMatch(d.Name));
    }

    /// <summary>
    /// Buffer folders whose recording was never finished (crash, power loss, aborted stop): marked by
    /// <see cref="BufferState"/> as recording/processing. Buffers of the original recorder have no marker and are ignored.
    /// </summary>
    public static IEnumerable<(DirectoryInfo Buffer, string? ResultDirectory)> EnumerateUnfinishedBuffers(string outputRoot) =>
        EnumerateSessions(outputRoot)
            .SelectMany(s => s.EnumerateDirectories("buffer_*", SearchOption.TopDirectoryOnly))
            .Select(d => (Dir: d, State: BufferState.Read(d.FullName)))
            .Where(x => x.State is { State: not BufferState.Done } && x.Dir.EnumerateFiles("*.ts").Any(f => f.Length > 0))
            .OrderBy(x => x.Dir.CreationTimeUtc)
            .Select(x => (x.Dir, x.State!.Value.ResultDirectory));

    private static string CreateTimestampedDirectory(string basePath, string directoryPrefix, string timestampFormat)
    {
        var name = $"{directoryPrefix}_{DateTime.Now.ToString(timestampFormat)}";
        var fullPath = Path.Combine(basePath, name);
        try
        {
            Directory.CreateDirectory(fullPath);
            return fullPath;
        }
        catch (Exception ex)
        {
            throw new IOException($"Не удалось создать директорию {fullPath}: {ex.Message}", ex);
        }
    }
}

/// <summary>
/// Marker file in a buffer folder: what happened to the recording. Lets the recorder find recordings that were
/// interrupted and process them later.
/// </summary>
public static class BufferState
{
    public const string Recording = "recording";
    public const string Processing = "processing";
    public const string Done = "done";

    private const string FileName = ".recorder-state";

    public static void Write(string bufferDirectory, string state, string? resultDirectory = null)
    {
        try
        {
            File.WriteAllLines(Path.Combine(bufferDirectory, FileName), resultDirectory == null ? [state] : [state, resultDirectory]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best effort */ }
    }

    public static (string State, string? ResultDirectory)? Read(string bufferDirectory)
    {
        try
        {
            var path = Path.Combine(bufferDirectory, FileName);
            if (!File.Exists(path)) return null;
            var lines = File.ReadAllLines(path);
            if (lines.Length == 0) return null;
            return (lines[0].Trim(), lines.Length > 1 && lines[1].Trim().Length > 0 ? lines[1].Trim() : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
