using System.Diagnostics;
using System.Globalization;
using Serilog;
using TwitchStreamRecorder.Core.Platform;

namespace TwitchStreamRecorder.Core.Telegram;

/// <summary>Options for a video thumbnail (Telegram requires ≤ 200 KB, ≤ 320 px).</summary>
internal sealed record ThumbnailOptions(
    int Width = 320,
    TimeSpan Seek = default,
    int MaxSizeBytes = 200 * 1024,
    string OutputExtension = ".jpg");

internal sealed class ThumbnailGenerator(ILogger logger)
{
    private readonly ILogger _log = logger.ForContext("Source", "ThumbnailGenerator");

    public async Task<string?> GenerateAsync(string videoPath, ThumbnailOptions opts, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(videoPath)) throw new ArgumentException("Value cannot be null or whitespace.", nameof(videoPath));
        if (!File.Exists(videoPath)) throw new FileNotFoundException("Video file not found", videoPath);

        var thumbPath = Path.ChangeExtension(videoPath, opts.OutputExtension);
        if (File.Exists(thumbPath) && new FileInfo(thumbPath).Length <= opts.MaxSizeBytes)
        {
            _log.Information("Thumbnail для {Video} уже существует: {Thumb}.", videoPath, thumbPath);
            return thumbPath;
        }

        for (int qscale = 1; qscale <= 31; qscale++)
        {
            ct.ThrowIfCancellationRequested();

            var psi = new ProcessStartInfo(ToolLocator.Resolve(Tool.Ffmpeg))
            {
                RedirectStandardError = true,
                RedirectStandardOutput = false,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var a in BuildArgs(videoPath, thumbPath, opts, qscale)) psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi)!;
            var stderr = proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);

            if (proc.ExitCode != 0)
            {
                _log.Error("ffmpeg exited with code {Code}. qscale={QScale}. stderr: {Err}. У загруженных видео не будет thumbnail - не критично.",
                           proc.ExitCode, qscale, await stderr);
                return null;
            }

            var size = new FileInfo(thumbPath).Length;
            if (size <= opts.MaxSizeBytes)
            {
                _log.Information("Thumbnail generated: {Thumb} ({Size} bytes, qscale={QScale})", thumbPath, size, qscale);
                return thumbPath;
            }
        }

        _log.Error("Cannot get thumbnail below {Max} bytes for '{Video}'. У загруженных видео не будет thumbnail - не критично.", opts.MaxSizeBytes, videoPath);
        return null;
    }

    private static IEnumerable<string> BuildArgs(string videoPath, string thumbPath, ThumbnailOptions opts, int qscale)
    {
        var args = new List<string> { "-y", "-loglevel", "error" };
        if (opts.Seek != default)
            args.AddRange(["-ss", opts.Seek.TotalSeconds.ToString(CultureInfo.InvariantCulture)]);
        args.AddRange(
        [
            "-i", videoPath, "-frames:v", "1",
            "-vf", $"scale={opts.Width}:-1:flags=lanczos,format=yuv444p,unsharp=5:5:1.0:5:5:0.0",
            "-c:v", "mjpeg", "-qscale:v", qscale.ToString(CultureInfo.InvariantCulture),
            "-update", "1", "-map_metadata", "-1", thumbPath
        ]);
        return args;
    }
}
