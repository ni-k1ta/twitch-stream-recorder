namespace TwitchStreamRecorder.Core;

public enum RecorderState
{
    /// <summary>Not running.</summary>
    Stopped,
    /// <summary>Checking tools, authenticating, connecting to Twitch.</summary>
    Starting,
    /// <summary>Connected; waiting for the channel to go live.</summary>
    Waiting,
    /// <summary>The stream is live and being recorded.</summary>
    Recording,
    /// <summary>Stopping (finishing pending work).</summary>
    Stopping,
    /// <summary>Could not start / stopped because of an error (see <see cref="RecorderStatus.Error"/>).</summary>
    Faulted
}

/// <summary>Immutable snapshot of what the recorder is doing, for UIs.</summary>
public sealed record RecorderStatus
{
    public RecorderState State { get; init; } = RecorderState.Stopped;
    public string Channel { get; init; } = string.Empty;
    public string? StreamTitle { get; init; }
    public string? StreamCategory { get; init; }
    public DateTimeOffset? LiveSince { get; init; }
    public bool IsLive { get; init; }

    /// <summary>
    /// Running background work: live transcoding, post-processing, uploads. Post-processing of a finished
    /// stream can still run while waiting for the next one.
    /// </summary>
    public IReadOnlyList<ActivityInfo> Activities { get; init; } = [];

    /// <summary>Video encoder in use, e.g. "NVIDIA NVENC (HEVC)".</summary>
    public string? Encoder { get; init; }
    public IReadOnlyList<string> Gpus { get; init; } = [];

    public string? CurrentSession { get; init; }
    public DateTimeOffset? TokenExpires { get; init; }
    public string? Error { get; init; }

    public static RecorderStatus Stopped { get; } = new();
}

/// <param name="Progress">0..1, or null when unknown.</param>
public sealed record ActivityInfo(string Key, string Text, double? Progress, TimeSpan? Eta);
