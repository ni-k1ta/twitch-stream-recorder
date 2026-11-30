using System.Collections.Concurrent;
using System.Diagnostics;
using Serilog;
using TwitchStreamRecorder.Core.Cleanup;
using TwitchStreamRecorder.Core.Platform;
using TwitchStreamRecorder.Core.Telegram;

namespace TwitchStreamRecorder.Core.Recording;

/// <summary>
/// Captures the live stream with Streamlink into buffer files (restarting Streamlink when it crashes)
/// and hands the files to the transcoder through a queue.
/// </summary>
internal sealed class RecorderService(ILogger log, StreamState stream, string outputRoot, long minFreeBytes, string streamQuality)
{
    private int _bufferFileIndex;
    private int _bufferSize;
    private BlockingCollection<string>? _bufferFilesQueue;
    private ConcurrentQueue<Task>? _pendingBufferCopies;

    private readonly ILogger _log = log.ForContext("Source", "Recorder");
    private readonly ILogger _toolLog = log.ForContext("Source", "streamlink");
    private DiskSpaceGuard? _diskGuard;

    public Process? StreamlinkProc { get; set; }

    public void SetBufferQueue(BlockingCollection<string> bufferFilesQueue, int bufferSize, ConcurrentQueue<Task> tasks)
    {
        _bufferFilesQueue = bufferFilesQueue;
        _bufferSize = bufferSize;
        _pendingBufferCopies = tasks;
    }

    private string PrepareToRecording(string recordBufferDirectory)
    {
        var bufferFile = Path.Combine(recordBufferDirectory, $"buffer{_bufferFileIndex++}.ts");
        _bufferFilesQueue!.Add(bufferFile);
        return bufferFile;
    }

    private static string[] BuildArgs(string output, string retryStreams, string retryMax, string retryOpen, string streamSegmentAttempts,
                                      string streamTimeout, string hlsPlaylistReloadAttempts, string hlsTimeout, string defaultStream,
                                      string oAuthToken, string twitchChannelLink)
    {
        var args = new List<string>
        {
            output,
            "--twitch-disable-ads",
            "--retry-streams",                  retryStreams,
            "--hls-live-restart",
            "--retry-max",                      retryMax,
            "--retry-open",                     retryOpen,
            "--stream-segment-attempts",        streamSegmentAttempts,
            "--stream-segment-threads",         Math.Clamp(Environment.ProcessorCount, 1, 10).ToString(),
            "--stream-timeout",                 streamTimeout,
            "--hls-playlist-reload-attempts",   hlsPlaylistReloadAttempts
        };

        if (!OperatingSystem.IsWindows())
            args.AddRange(["--hls-timeout", hlsTimeout]);

        args.Add("--default-stream");
        args.Add(defaultStream);

        if (!string.IsNullOrWhiteSpace(oAuthToken))
        {
            args.Add("--twitch-api-header");
            args.Add($"Authorization=Bearer {oAuthToken}");
        }

        args.Add(twitchChannelLink);
        return args.ToArray();
    }

    /// <param name="tokenProvider">Returns the current user token (it may be refreshed during a long stream).</param>
    public async Task StartRecording(string twitchChannelLink, string sessionDirectory, TelegramChannelService? tgChannel,
                                     Func<string> tokenProvider, CancellationToken cts)
    {
        if (_bufferFilesQueue is null)
            throw new InvalidOperationException("Buffer queue is not set. Call SetBufferQueue() first.");

        if (StreamlinkProc is { HasExited: false }) return;

        await using var gateToken = await ToolGates.Streamlink.AcquireAsync(cts);

        var bufferDir = DirectoriesManager.CreateRecordBufferDirectory(sessionDirectory);

        int i = 0;

        _diskGuard = new DiskSpaceGuard(outputRoot, minFreeBytes, _log);
        _ = _diskGuard.RunAsync();

        try
        {
            while (!cts.IsCancellationRequested && stream.IsLive)
            {
                i++;
                if (i % 20 == 0)
                {
                    _log.Fatal("Множество попыток перезапуска Streamlink завершились неудачно. Дальнейшее выполнение невозможно. Требуется ручное вмешательство.");
                    break;
                }

                var bufferFile = PrepareToRecording(bufferDir);

                _log.Information("Запуск Streamlink...");

                var streamlinkPsi = new ProcessStartInfo
                {
                    FileName = ToolLocator.Resolve(Tool.Streamlink),
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                foreach (var arg in BuildArgs("--stdout", "3", "3", "10", "10", "180", "10", "300", streamQuality, tokenProvider(), twitchChannelLink))
                    streamlinkPsi.ArgumentList.Add(arg);

                try
                {
                    StreamlinkProc = Process.Start(streamlinkPsi);
                }
                catch (Exception ex)
                {
                    _log.Fatal(ex, "Запуск Streamlink не удался. Ошибка:");
                    return;
                }

                if (StreamlinkProc is null)
                {
                    _log.Fatal("Запуск Streamlink не удался.");
                    return;
                }

                _log.Information("Streamlink успешно запущен.");

                _pendingBufferCopies!.Enqueue(
                    StartWritingFragmentsToBufferAsync(StreamlinkProc.StandardOutput.BaseStream, bufferFile, cts).ContinueWith(t =>
                    {
                        if (t.Exception != null)
                            _log.Warning(t.Exception, "Ошибка записи потока Streamlink в буффер файл.");
                    }, CancellationToken.None));

                StreamlinkProc.ErrorDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) _toolLog.Verbose("[streamlink]: {Line}", e.Data); };
                StreamlinkProc.BeginErrorReadLine();

                try
                {
                    await StreamlinkProc.WaitForExitAsync(cts);
                }
                catch (OperationCanceledException)
                {
                    break; // shutdown: the host kills the process
                }

                if (StreamlinkProc.ExitCode is 0 or 1)
                {
                    _log.Information("Streamlink закончил работу - Стрим завершён - Запись остановлена");

                    if (tgChannel != null)
                        await tgChannel.FinalizeStreamOnlineMsg(cts);

                    break;
                }

                _log.Warning("!!! Streamlink CRASHED with exit code {Code} — restarting…", StreamlinkProc.ExitCode);
                StreamlinkProc.Dispose();
                StreamlinkProc = null;
            }

            try
            {
                await Task.WhenAll(_pendingBufferCopies!.ToArray());
            }
            catch (Exception ex)
            {
                _log.Error(ex, "Запись буффер файлов не завершилась корректно. Вероятнее всего конечный результат будет повреждён. Ошибка:");
            }
        }
        finally
        {
            _bufferFilesQueue!.CompleteAdding();

            _diskGuard?.Dispose();
            _diskGuard = null;

            StreamlinkProc?.Dispose();
            StreamlinkProc = null;
        }
    }

    private Task StartWritingFragmentsToBufferAsync(Stream stdout, string bufferFile, CancellationToken cts)
    {
        _log.Information("Запущен процесс записи потокового вывода Streamlink в буффер файл ({File})", bufferFile);
        return Task.Run(async () =>
        {
            await using var bufferFileStream = new FileStream(bufferFile, FileMode.Create, FileAccess.Write, FileShare.Read, _bufferSize, useAsync: true);

            await stdout.CopyToAsync(bufferFileStream, _bufferSize, cts);

            _log.Information("Запись в буффер файл ({File}) успешно завершена.", bufferFile);
        }, cts);
    }
}
