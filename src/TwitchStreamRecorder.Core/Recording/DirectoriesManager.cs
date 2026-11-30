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
