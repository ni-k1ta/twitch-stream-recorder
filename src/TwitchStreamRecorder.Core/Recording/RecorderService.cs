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

    /// <summary>Set when the recording stopped because of the length limit (the stream may still be live).</summary>
    public bool LimitReached { get; private set; }

    /// <summary>Set when the recording was stopped by <see cref="StopRecording"/> or the length limit.</summary>
    public bool StopRequested => _stopCts.IsCancellationRequested;

    private readonly CancellationTokenSource _stopCts = new();

    /// <summary>
    /// Ends the recording of the current stream without aborting the pipeline: Streamlink is stopped, what was
    /// captured is handed to the transcoder as usual.
    /// </summary>
    public void StopRecording()
    {
        try { _stopCts.Cancel(); } catch (ObjectDisposedException) { }

        try
        {
            if (StreamlinkProc is { HasExited: false } p)
                p.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    /// <summary>
    /// How often Streamlink is restarted when it reports the end of the stream although Twitch still lists the
    /// channel as live (network failure longer than the retries of Streamlink). Twitch keeps listing a stream for
    /// a short while after it really ended, so the attempts are limited.
    /// </summary>
    private const int MaxRestartsWhileLive = 5;
    internal static TimeSpan RestartWhileLiveDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <param name="tokenProvider">Returns the current user token (it may be refreshed during a long stream).</param>
    /// <param name="isChannelLive">Asks Twitch whether the channel is live; null = trust the exit code of Streamlink.</param>
    /// <param name="maxDuration">Stop recording after this time; null = until the stream ends.</param>
    public async Task StartRecording(string twitchChannelLink, string sessionDirectory, TelegramChannelService? tgChannel,
                                     Func<string> tokenProvider, CancellationToken cts,
                                     Func<CancellationToken, Task<bool>>? isChannelLive = null, TimeSpan? maxDuration = null)
    {
        if (_bufferFilesQueue is null)
            throw new InvalidOperationException("Buffer queue is not set. Call SetBufferQueue() first.");

        if (StreamlinkProc is { HasExited: false }) return;

        await using var gateToken = await ToolGates.Streamlink.AcquireAsync(cts);

        var bufferDir = DirectoriesManager.CreateRecordBufferDirectory(sessionDirectory);
        BufferState.Write(bufferDir, BufferState.Recording);

        int crashes = 0, restartsWhileLive = 0;

        _diskGuard = new DiskSpaceGuard(outputRoot, minFreeBytes, _log);
        _ = _diskGuard.RunAsync();

        using var stopOrAbort = CancellationTokenSource.CreateLinkedTokenSource(cts, _stopCts.Token);

        if (maxDuration is { } limit && limit > TimeSpan.Zero)
        {
            _log.Information("Ограничение длительности записи: {Limit}.", limit);
            _ = Task.Delay(limit, stopOrAbort.Token).ContinueWith(t =>
            {
                if (t.IsCanceled) return;
                LimitReached = true;
                _log.Information("Достигнута максимальная длительность записи ({Limit}) – запись этого стрима остановлена.", limit);
                StopRecording();
            }, TaskScheduler.Default);
        }

        try
        {
            while (!cts.IsCancellationRequested && stream.IsLive && !StopRequested)
            {
                if (crashes > 0 && crashes % 20 == 0)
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

                // StopRecording() may have run between the loop check and Process.Start.
                if (StopRequested)
                    StopRecording();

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

                if (StopRequested)
                {
                    _log.Information(LimitReached
                        ? "Запись остановлена по ограничению длительности."
                        : "Запись остановлена вручную – записанное будет обработано.");

                    if (tgChannel != null && LimitReached)
                        await tgChannel.FinalizeStreamOnlineMsg(cts);
                    break;
                }

                if (StreamlinkProc.ExitCode is 0 or 1)
                {
                    // Exit code 1 is also any error (e.g. the network was down longer than Streamlink retries).
                    // Trust it only when Twitch agrees that the stream is over.
                    if (isChannelLive != null && stream.IsLive && restartsWhileLive < MaxRestartsWhileLive
                        && await IsStillLiveAsync(isChannelLive, stopOrAbort.Token))
                    {
                        restartsWhileLive++;
                        _log.Warning("Streamlink завершился (код {Code}), но стрим всё ещё идёт – перезапуск записи через {Delay} с (попытка {N} из {Max}).",
                                     StreamlinkProc.ExitCode, RestartWhileLiveDelay.TotalSeconds, restartsWhileLive, MaxRestartsWhileLive);

                        StreamlinkProc.Dispose();
                        StreamlinkProc = null;

                        try { await Task.Delay(RestartWhileLiveDelay, stopOrAbort.Token); }
                        catch (OperationCanceledException) { if (cts.IsCancellationRequested) break; }
                        continue;
                    }

                    _log.Information("Streamlink закончил работу - Стрим завершён - Запись остановлена");

                    if (tgChannel != null)
                        await tgChannel.FinalizeStreamOnlineMsg(cts);

                    break;
                }

                crashes++;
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
            stopOrAbort.Cancel(); // ends the limit timer

            _bufferFilesQueue!.CompleteAdding();

            _diskGuard?.Dispose();
            _diskGuard = null;

            StreamlinkProc?.Dispose();
            StreamlinkProc = null;
        }
    }

    private async Task<bool> IsStillLiveAsync(Func<CancellationToken, Task<bool>> isChannelLive, CancellationToken ct)
    {
        try
        {
            return await isChannelLive(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            // No answer from Twitch usually means the network is still down: keep trying while the stream is live.
            _log.Warning(ex, "Не удалось проверить у Twitch, идёт ли стрим – считаем, что идёт.");
            return true;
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
