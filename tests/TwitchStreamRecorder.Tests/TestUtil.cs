using Serilog;
using TwitchStreamRecorder.Core.Platform;

namespace TwitchStreamRecorder.Tests;

/// <summary>Temporary directory deleted after the test.</summary>
public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tsr-tests", Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Path);

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch { /* best effort */ }
    }
}

public static class TestLog
{
    public static ILogger Silent { get; } = new LoggerConfiguration().CreateLogger();
}

/// <summary>Skips a fact when FFmpeg is not installed (unit tests must run everywhere).</summary>
public sealed class FfmpegFactAttribute : FactAttribute
{
    public FfmpegFactAttribute()
    {
        if (ToolLocator.Find(Tool.Ffmpeg) == null || ToolLocator.Find(Tool.Ffprobe) == null)
            Skip = "ffmpeg/ffprobe not installed";
    }
}

/// <summary>Runs only when TSR_ALLOW_INSTALL=1 (the test installs software through winget/apt).</summary>
public sealed class InstallFactAttribute : FactAttribute
{
    public InstallFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("TSR_ALLOW_INSTALL") != "1")
            Skip = "set TSR_ALLOW_INSTALL=1 to allow installing software";
    }
}
