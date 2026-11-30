using FFMpegCore;

namespace TwitchStreamRecorder.Core.Recording;

/// <summary>Live flag shared by the host and the recording pipeline (replaces the old static Program.IsLive).</summary>
internal sealed class StreamState
{
    private volatile bool _isLive;

    public bool IsLive
    {
        get => _isLive;
        set => _isLive = value;
    }
}

/// <summary>Receives post-processing progress (transcoding, uploads) for the status shown in the UI.</summary>
internal interface IActivitySink
{
    /// <param name="key">Identifies a parallel activity ("transcode", "upload1080", ...).</param>
    /// <param name="text">What is happening; <c>null</c> = this activity finished.</param>
    void Report(string key, string? text, double? progress = null, TimeSpan? eta = null);
}

internal sealed class NullActivitySink : IActivitySink
{
    public static readonly NullActivitySink Instance = new();
    public void Report(string key, string? text, double? progress = null, TimeSpan? eta = null) { }
}

internal static class MediaInfo
{
    /// <summary>Duration in whole seconds (at least 1), via ffprobe.</summary>
    public static async Task<int> GetDurationSeconds(string videoFile)
    {
        if (!File.Exists(videoFile))
            return 1;

        var mediaInfo = await FFProbe.AnalyseAsync(videoFile);
        int seconds = (int)Math.Round(mediaInfo.Duration.TotalSeconds);
        return seconds == 0 ? 1 : seconds;
    }

    /// <summary>Video resolution from the MP4 header.</summary>
    public static (int Width, int Height) GetVideoResolution(string mp4)
    {
        using var info = TagLib.File.Create(mp4);
        return (info.Properties.VideoWidth, info.Properties.VideoHeight);
    }
}
