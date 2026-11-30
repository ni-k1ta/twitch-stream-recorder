using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Serilog;
using TwitchStreamRecorder.Core.Cleanup;
using TwitchStreamRecorder.Core.Platform;
using TwitchStreamRecorder.Core.Telegram;

namespace TwitchStreamRecorder.Core.Recording;

internal sealed record TranscoderOptions(string Encoder, int SegmentMinutes, bool Publish, bool Upload720p,
                                         long MaxUploadBytes = TranscoderService.TelegramMaxUploadBytes,
                                         string Encoder720p = EncoderDetector.CpuEncoder,
                                         IReadOnlyDictionary<string, string>? Presets = null,
                                         IReadOnlyDictionary<string, string>? Presets720p = null);

/// <summary>
/// Reads the buffer files while they are being written and feeds them into FFmpeg (live transcoding
/// into hour-long MP4 segments). After the stream: faststart pass, optional split for Telegram's 2 GB
/// limit, upload, and an optional 720p pass for the discussion group.
/// </summary>
internal sealed partial class TranscoderService(ILogger logger, StreamState stream, IActivitySink activity, TranscoderOptions options)
{
    /// <summary>Telegram (MTProto bot) upload limit is 2 GB; keep a margin.</summary>
    internal const long TelegramMaxUploadBytes = 1950L * 1024 * 1024;

    private long MaxSizeBytes => options.MaxUploadBytes;

    private int _outputFileIndex;
    private int _bufferSize;
    private BlockingCollection<string>? _bufferFilesQueue;

    private readonly ILogger _log = logger.ForContext("Source", "Transcoder");
    private readonly ILogger _toolLog = logger.ForContext("Source", "ffmpeg");

    internal enum TranscodeMode { Original, P720, FastStart }

    public Process? FfmpegProc { get; set; }
    public Process? FfmpegProc720 { get; set; }

    /// <summary>Set when the user stopped the recording mid-stream: the result is only saved to disk.</summary>
    public volatile bool SuppressPublish;

    /// <summary>Folder of the finished recording (set after the faststart pass).</summary>
    public string? LastResultDirectory { get; private set; }

    [GeneratedRegex(@"frame=\s*\d+.*time=(?<time>\d{2}:\d{2}:\d{2}\.\d+).*speed=\s*(?<speed>(?:N/A|[\d\.]+))x")]
    private static partial Regex ProgressRegex();

    private volatile string _encoder = options.Encoder is "" or "auto" ? EncoderDetector.CpuEncoder : options.Encoder;

    /// <summary>
    /// The encoder in use (already resolved by the host; "auto" is detected there). Switches to the CPU encoder
    /// when the hardware one keeps failing during a recording.
    /// </summary>
    public string Encoder => _encoder;

    /// <summary>After this many failed FFmpeg starts in a row a hardware encoder is replaced with the CPU one.</summary>
    private const int HardwareFailuresBeforeFallback = 3;

    public void SetBufferQueue(BlockingCollection<string> bufferFilesQueue, int bufferSize)
    {
        _bufferFilesQueue = bufferFilesQueue;
        _bufferSize = bufferSize;
    }

    /// <summary>
    /// Live transcoding writes Matroska: unlike MP4 it stays readable when FFmpeg is killed (stop, crash, power
    /// loss). The faststart pass remuxes it into MP4 without re-encoding.
    /// </summary>
    internal const string IntermediateExtension = ".temp.mkv";

    // Zero-padded index keeps lexical order == recording order (rec10 used to sort before rec2).
    private string PrepareToTranscoding(string transcodeResultDirectory) =>
        Path.Combine(transcodeResultDirectory, $"rec{_outputFileIndex++:D3}_%Y-%m-%d_%H-%M-%S{IntermediateExtension}");

    private static string VaapiDevice => EncoderDetector.VaapiDevice() ?? "/dev/dri/renderD128";

    private static bool Is(string encoder, string family) => encoder.EndsWith(family, StringComparison.Ordinal);

    private List<string> EncoderArgs(string input)
    {
        var enc = Encoder;
        if (enc == "copy") return ["-i", input, "-c:v", "copy"];

        var args = new List<string>();
        if (Is(enc, "_qsv")) args.AddRange(["-hwaccel", "qsv", "-hwaccel_output_format", "qsv", "-extra_hw_frames", "64"]);
        else if (Is(enc, "_nvenc")) args.AddRange(["-hwaccel", "cuda", "-hwaccel_output_format", "cuda"]);
        else if (Is(enc, "_vaapi")) args.AddRange(["-vaapi_device", VaapiDevice]);

        args.AddRange(["-i", input]);
        if (Is(enc, "_vaapi")) args.AddRange(["-vf", "format=nv12,hwupload"]);

        args.AddRange(["-c:v", enc]);
        args.AddRange(EncoderPresets.Tokenize(EncoderPresets.Resolve(enc, options.Presets, p720: false)));
        return args;
    }

    private List<string> Encoder720Args(string input)
    {
        var enc = options.Encoder720p;
        var args = new List<string>();
        if (Is(enc, "_vaapi")) args.AddRange(["-vaapi_device", VaapiDevice]);

        args.AddRange(["-i", input, "-vf", Is(enc, "_vaapi") ? "scale=-2:720,format=nv12,hwupload" : "scale=-2:720", "-c:v", enc]);
        args.AddRange(EncoderPresets.Tokenize(EncoderPresets.Resolve(enc, options.Presets720p, p720: true)));
        return args;
    }

    internal string[] BuildArgs(string input, string output, TranscodeMode quality)
    {
        var args = new List<string> { "-y" };

        switch (quality)
        {
            case TranscodeMode.Original:
                args.AddRange(EncoderArgs(input));
                break;
            case TranscodeMode.P720:
                args.AddRange(Encoder720Args(input));
                break;
        }

        if (quality != TranscodeMode.FastStart)
        {
            args.AddRange(
            [
                "-c:a",                 "copy",
                "-f",                   "segment",
                "-segment_time",        (options.SegmentMinutes * 60).ToString(CultureInfo.InvariantCulture),
                "-reset_timestamps",    "1",
                "-segment_format",      quality == TranscodeMode.Original ? "matroska" : "mp4",
                "-strftime",            "1"
            ]);
        }
        else
        {
            args.AddRange(["-i", input, "-map", "0", "-c", "copy"]);
        }

        if (quality != TranscodeMode.Original)
            args.AddRange(["-movflags", "+faststart"]);

        args.Add(output);
        return args.ToArray();
    }

    private static ProcessStartInfo FfmpegStartInfo(IEnumerable<string> args, bool redirectInput = false)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ToolLocator.Resolve(Tool.Ffmpeg),
            RedirectStandardInput = redirectInput,
            UseShellExecute = false,
            RedirectStandardOutput = false,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    /// <summary>Parses an FFmpeg progress line; returns percent (0..1) and ETA against <paramref name="durationSec"/>.</summary>
    private static bool TryParseProgress(string line, double durationSec, out double progress, out TimeSpan eta) =>
        TryParseProgress(line, durationSec, out progress, out eta, out _);

    private static bool TryParseProgress(string line, double durationSec, out double progress, out TimeSpan eta, out double speed)
    {
        progress = 0;
        eta = TimeSpan.Zero;
        speed = 0;

        var m = ProgressRegex().Match(line);
        if (!m.Success) return false;

        var t = TimeSpan.ParseExact(m.Groups["time"].Value, @"hh\:mm\:ss\.FFFFFFF", CultureInfo.InvariantCulture);
        var speedStr = m.Groups["speed"].Value;
        speed = speedStr != "N/A" ? double.Parse(speedStr, CultureInfo.InvariantCulture) : 0.0;

        var doneSec = t.TotalSeconds;
        progress = Math.Clamp(doneSec / Math.Max(durationSec, 1), 0, 1);
        eta = TimeSpan.FromSeconds(Math.Max(0, (durationSec - doneSec) / Math.Max(speed, 0.01)));
        return true;
    }

    public async Task StartTranscoding(string sessionDirectory, TelegramChannelService? tgChannel, Result720Cleaner result720Cleaner, CancellationToken cts)
    {
        if (_bufferFilesQueue == null)
            throw new InvalidOperationException("Buffer queue is not set. Call SetBufferQueue() first.");

        if (FfmpegProc is { HasExited: false })
            return;

        string? currentBufferFile;
        long currentBufferPos = 0;

        await using var gateToken = await ToolGates.Ffmpeg.AcquireAsync(cts);   // blocks while the tool is being updated

        string resultDir = DirectoriesManager.CreateTranscodeResultDirectory(sessionDirectory);

        var firstFile = _bufferFilesQueue.Take(cts);
        while (!File.Exists(firstFile))
            await Task.Delay(50, cts);

        currentBufferFile = firstFile;

        int i = 0;
        bool isReadyToUpload = false;

        var durationLock = new object();
        double fileDurationSec = 1;

        _ = Task.Run(async () =>
        {
            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
                int dur;

                while (await timer.WaitForNextTickAsync(cts) && stream.IsLive)
                {
                    dur = await MediaInfo.GetDurationSeconds(currentBufferFile!);
                    lock (durationLock) fileDurationSec = dur;
                }

                dur = await MediaInfo.GetDurationSeconds(currentBufferFile!);
                lock (durationLock) fileDurationSec = dur;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _log.Debug(ex, "Не удалось определить длительность буффер файла."); }
        }, cts);

        string? bufferDirectory = Path.GetDirectoryName(currentBufferFile);
        if (bufferDirectory != null)
            BufferState.Write(bufferDirectory, BufferState.Processing, resultDir);

        activity.Report("transcode", "Перекодирование записи");

        try
        {
            while (!cts.IsCancellationRequested)
            {
                i++;
                if (i % 20 == 0)
                {
                    _log.Fatal("Множество попыток перезапуска ffmpeg завершились неудачно. Дальнейшее выполнение невозможно. Требуется ручное вмешательство.");
                    break;
                }

                if (i > HardwareFailuresBeforeFallback && _encoder is not (EncoderDetector.CpuEncoder or "libx265" or "copy"))
                {
                    _log.Error("Аппаратный кодировщик {Encoder} повторно завершился с ошибкой – переключение на {Cpu}.", _encoder, EncoderDetector.CpuEncoder);
                    _encoder = EncoderDetector.CpuEncoder;
                }

                var outFile = PrepareToTranscoding(resultDir);

                _log.Information("Запуск ffmpeg ({Encoder})...", Encoder);

                try
                {
                    FfmpegProc = Process.Start(FfmpegStartInfo(BuildArgs("pipe:0", outFile, TranscodeMode.Original), redirectInput: true));
                }
                catch (Exception ex)
                {
                    _log.Fatal(ex, "Запуск ffmpeg не удался. Ошибка:");
                    return;
                }

                if (FfmpegProc is null)
                {
                    _log.Fatal("Запуск ffmpeg не удался.");
                    return;
                }

                var writer = FfmpegProc.StandardInput;
                var stdin = writer.BaseStream;

                FfmpegProc.ErrorDataReceived += (_, e) =>
                {
                    if (string.IsNullOrEmpty(e.Data)) return;

                    double durationSec;
                    lock (durationLock) durationSec = fileDurationSec;

                    if (TryParseProgress(e.Data, durationSec, out var progress, out var eta, out var speed))
                    {
                        // While live the buffer keeps growing, so a percentage is meaningless. The speed shows whether
                        // the machine keeps up: below 1x the backlog grows (nothing is lost, it is processed later).
                        if (stream.IsLive)
                            activity.Report("transcode", speed > 0
                                ? $"Перекодирование записи (в реальном времени, скорость {speed.ToString("0.00", CultureInfo.InvariantCulture)}x{(speed < 0.97 ? " – не успевает, догонит после стрима" : "")})"
                                : "Перекодирование записи (в реальном времени)");
                        else activity.Report("transcode", "Перекодирование записи", progress, eta);
                    }
                    else
                    {
                        _toolLog.Verbose("[ffmpeg]: {Line}", e.Data);
                    }
                };
                FfmpegProc.BeginErrorReadLine();

                _log.Information("ffmpeg успешно запущен.");

                try
                {
                    (currentBufferFile, currentBufferPos) = await StartStreamFragmentsFromBufferAsync(stdin, writer, currentBufferFile, currentBufferPos, cts);

                    if (currentBufferFile is null && _bufferFilesQueue.IsCompleted)
                    {
                        await FfmpegProc.WaitForExitAsync(cts);
                        isReadyToUpload = true;
                        _log.Information("ffmpeg успешно закончил перекодирование - все буффер-файлы обработаны.");
                        break;
                    }
                }
                catch (IOException io) when (io.InnerException is { HResult: unchecked((int)0x8007006D) } /*ERROR_BROKEN_PIPE*/ || io.HResult == 32 /*EPIPE*/)
                {
                    _log.Warning(io, "ffmpeg pipe-поток закрылся неожиданно - перезапуск ffmpeg...");
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    _log.Warning(ex, "Неожиданное завершение ffmpeg - перезапуск...");
                }
                finally
                {
                    // End of input lets FFmpeg flush the encoder and close the file properly (abort, pipe errors);
                    // it is killed only if it does not exit within a few seconds.
                    try { FfmpegProc.StandardInput.Close(); }
                    catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException) { }

                    await StopProcessAsync(FfmpegProc);
                    FfmpegProc = null;
                }
            }
        }
        finally
        {
            activity.Report("transcode", null);
        }

        if (!isReadyToUpload)
            return;

        try
        {
            activity.Report("faststart", "Подготовка файлов к воспроизведению");
            await FastStartPassAsync(resultDir, cts);
        }
        catch (Exception ex) when (ex is ThreadStateException or AggregateException)
        {
            return;
        }
        finally
        {
            activity.Report("faststart", null);
        }

        string? finalDir = FinalizeOutputFolder(resultDir);
        if (finalDir == null) return;

        if (bufferDirectory != null)
            BufferState.Write(bufferDirectory, BufferState.Done, finalDir);
        LastResultDirectory = finalDir;

        if (tgChannel == null)
        {
            _log.Information("Запись сохранена: {Dir}. Публикация в Telegram отключена.", finalDir);
            return;
        }

        if (SuppressPublish)
        {
            _log.Information("Запись сохранена: {Dir}. Запись остановлена вручную – в Telegram не публикуется.", finalDir);
            return;
        }

        await SplitOversizedFilesAsync(finalDir, cts);

        var videosList = Directory.GetFiles(finalDir, "*.mp4");
        var testVideo = videosList.Order(StringComparer.Ordinal).FirstOrDefault();
        if (testVideo == null) return;

        (int width, int height) = MediaInfo.GetVideoResolution(testVideo);

        var upload1080 = tgChannel.SendFinalStreamVOD(videosList, width, height, cts);

        if (options.Upload720p && height > 720)
        {
            await StartTranscoding720(bufferDirectory!, finalDir, tgChannel, result720Cleaner, cts);
        }
        else if (options.Upload720p)
        {
            _log.Error("Качество оригинальной записи <= 720p => перекодирование в 720p не будет запущено, но это не учтено при формировании заглавного сообщения в канал. Требуется ручное редактирование сообщения.");
        }

        await upload1080;
    }

    private async Task StopProcessAsync(Process? proc)
    {
        if (proc == null) return;

        try
        {
            if (!proc.HasExited)
            {
                try
                {
                    using var to = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await proc.WaitForExitAsync(to.Token);
                }
                catch (OperationCanceledException) { }

                if (!proc.HasExited)
                    proc.Kill(entireProcessTree: true);
            }

            _log.Information("ffmpeg exit code = {Code}", proc.ExitCode);
        }
        catch (InvalidOperationException) { /* never started / already disposed */ }
        finally
        {
            proc.Dispose();
        }
    }

    /// <summary>
    /// Telegram rejects files over 2 GB. Splits such segments into equal parts by duration (stream copy, no
    /// re-encode) and replaces the original.
    /// </summary>
    internal async Task SplitOversizedFilesAsync(string dir, CancellationToken ct)
    {
        var oversized = Directory.GetFiles(dir, "*.mp4").Where(f => new FileInfo(f).Length > MaxSizeBytes).ToList();
        if (oversized.Count == 0) return;

        activity.Report("split", "Разделение больших файлов");

        try
        {
            foreach (var file in oversized)
            {
                var size = new FileInfo(file).Length;
                int parts = (int)Math.Ceiling(size / (MaxSizeBytes * 0.9));
                double duration = await MediaInfo.GetDurationSeconds(file);
                double partDuration = duration / parts;

                _log.Information("{File} больше {Max} MB ({Size} MB). Разделение на {Parts} части...",
                                 Path.GetFileName(file), MaxSizeBytes / (1024 * 1024), size / (1024 * 1024), parts);

                var outputs = new List<string>();
                bool ok = true;

                for (int k = 0; k < parts && ok; k++)
                {
                    var output = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(file)}_p{k + 1}.mp4");
                    outputs.Add(output);

                    var args = new List<string> { "-y", "-loglevel", "error", "-ss", (k * partDuration).ToString("F3", CultureInfo.InvariantCulture), "-i", file };
                    if (k < parts - 1) args.AddRange(["-t", partDuration.ToString("F3", CultureInfo.InvariantCulture)]);
                    args.AddRange(["-map", "0", "-c", "copy", "-movflags", "+faststart", output]);

                    var result = await ProcessRunner.RunAsync(ToolLocator.Resolve(Tool.Ffmpeg), args, ct);
                    ok = result.Success;
                    if (!ok) _log.Error("Не удалось разделить {File}: {Err}", file, result.StdErr);
                }

                if (!ok)
                {
                    foreach (var o in outputs.Where(File.Exists)) File.Delete(o);
                    continue;
                }

                File.Delete(file);
                var thumb = Path.ChangeExtension(file, ".jpg");
                if (File.Exists(thumb)) File.Delete(thumb);

                foreach (var o in outputs.Where(o => new FileInfo(o).Length > MaxSizeBytes))
                    _log.Error("Часть {File} всё ещё больше лимита Telegram – она не будет загружена.", Path.GetFileName(o));
            }
        }
        finally
        {
            activity.Report("split", null);
        }
    }

    private async Task<(string? bufferFile, long readPos)> StartStreamFragmentsFromBufferAsync(Stream stdIn, StreamWriter writer, string? bufferFile, long readPos, CancellationToken cts)
    {
        bufferFile ??= _bufferFilesQueue!.Take(cts);

        while (bufferFile is not null)
        {
            await using var bufferFileStream = new FileStream(bufferFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, _bufferSize, useAsync: true);
            var buffer = new byte[_bufferSize];

            _log.Information("Начало чтения буффер файла ({File}) и перекодирование видео потока.", bufferFile);

            var stableFor = TimeSpan.Zero;

            while (true)
            {
                if (readPos < bufferFileStream.Length)
                {
                    bufferFileStream.Seek(readPos, SeekOrigin.Begin);
                    int read = await bufferFileStream.ReadAsync(buffer.AsMemory(), cts);
                    if (read > 0)
                    {
                        await stdIn.WriteAsync(buffer.AsMemory(0, read), cts);
                        readPos += read;
                        continue;
                    }
                }

                if (bufferFileStream.Length == readPos)
                {
                    await Task.Delay(100, cts);
                    stableFor += TimeSpan.FromMilliseconds(100);
                    if (stableFor < TimeSpan.FromMilliseconds(500))
                        continue;
                }
                else
                {
                    stableFor = TimeSpan.Zero;
                }

                if (_bufferFilesQueue!.IsAddingCompleted && bufferFileStream.Length == readPos)
                {
                    _log.Information("Завершение чтения буффер файла ({File}).", bufferFile);
                    break;
                }

                await Task.Delay(50, cts);
            }

            if (_bufferFilesQueue.IsAddingCompleted)
            {
                if (!_bufferFilesQueue.TryTake(out bufferFile))
                    bufferFile = null;
            }
            else bufferFile ??= _bufferFilesQueue.Take(cts);

            readPos = 0;
        }

        await writer.WriteAsync("q\n".AsMemory(), cts);
        await writer.FlushAsync(cts);

        writer.Close();
        stdIn.Close();
        return (null, 0);
    }

    private async Task StartTranscoding720(string currBuffDir, string pathForOutputResult, TelegramChannelService tgChannel, Result720Cleaner result720Cleaner, CancellationToken cts)
    {
        if (FfmpegProc720 is { HasExited: false })
            return;

        string resultDir = Path.Combine(pathForOutputResult, "720p");
        Directory.CreateDirectory(resultDir);

        var files = Directory.EnumerateFiles(currBuffDir, "*.ts", SearchOption.TopDirectoryOnly)
                             .OrderBy(f => int.TryParse(Path.GetFileNameWithoutExtension(f).AsSpan("buffer".Length), out var n) ? n : int.MaxValue)
                             .ToList();

        int i = 0;

        try
        {
            foreach (var buff in files)
            {
                i++;

                var outFile = Path.Combine(resultDir, $"720rec{i:D3}_%Y-%m-%d_%H-%M-%S.mp4");

                _log.Information("Запуск ffmpeg для перекодирования в 720p для файла {File} ({I} из {N})...", buff, i, files.Count);

                try
                {
                    FfmpegProc720 = Process.Start(FfmpegStartInfo(BuildArgs(buff, outFile, TranscodeMode.P720)));
                }
                catch (Exception ex)
                {
                    _log.Fatal(ex, "Запуск ffmpeg для перекодирования в 720p для файла {File} не удался. Ошибка:", buff);
                    return;
                }

                if (FfmpegProc720 is null)
                {
                    _log.Fatal("Запуск ffmpeg для перекодирования в 720p для файла {File} не удался.", buff);
                    return;
                }

                double fileDurationSec = await MediaInfo.GetDurationSeconds(buff);
                var label = files.Count > 1 ? $"Перекодирование в 720p ({i} из {files.Count})" : "Перекодирование в 720p";
                activity.Report("transcode720", label, 0);

                FfmpegProc720.ErrorDataReceived += (_, e) =>
                {
                    if (string.IsNullOrEmpty(e.Data)) return;

                    if (TryParseProgress(e.Data, fileDurationSec, out var progress, out var eta))
                        activity.Report("transcode720", label, progress, eta);
                    else
                        _toolLog.Verbose("[ffmpeg 720p]: {Line}", e.Data);
                };
                FfmpegProc720.BeginErrorReadLine();

                _log.Information("ffmpeg для перекодирования в 720p для файла {File} успешно запущен.", buff);

                try
                {
                    await FfmpegProc720.WaitForExitAsync(cts);
                }
                catch (Exception ex)
                {
                    _log.Error(ex, "Неожиданное завершение ffmpeg при перекодировании файла {File} в 720p. Оставшиеся файлы не будут перекодированы -> фрагменты в 720p не будут загружены в чат канала. Требуется ручное вмешательство. Ошибка:", buff);
                    return;
                }
                finally
                {
                    var p = FfmpegProc720;
                    FfmpegProc720 = null;
                    await StopProcessAsync(p);
                }
            }
        }
        finally
        {
            activity.Report("transcode720", null);
        }

        await tgChannel.SendFinalStreamVOD720(Directory.GetFiles(resultDir, "*.mp4"), cts);

        try { Directory.Delete(resultDir, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warning(ex, "Не удалось удалить директорию 720p {Dir}; она будет удалена очисткой позже.", resultDir);
        }

        _ = result720Cleaner.StartAsync(2);
    }

    private async Task FastStartPassAsync(string dir, CancellationToken cts)
    {
        _log.Information("Упаковка перекодированных фрагментов в MP4 (метаданные в начале файла для потокового воспроизведения)...");

        var maxDegree = Math.Max(1, Environment.ProcessorCount);
        using var limiter = new SemaphoreSlim(maxDegree);

        var tasks = new List<Task>();

        foreach (var tmp in Directory.EnumerateFiles(dir, "*" + IntermediateExtension, SearchOption.TopDirectoryOnly).ToList())
        {
            await limiter.WaitAsync(cts);

            tasks.Add(Task.Run(async () =>
            {
                try
                {
                    var src = tmp[..^IntermediateExtension.Length] + ".mp4";

                    _log.Information("Запуск ffmpeg для файла {File} для копирования и сдвига метаданных...", tmp);

                    Process? proc = null;
                    try
                    {
                        proc = Process.Start(FfmpegStartInfo(BuildArgs(tmp, src, TranscodeMode.FastStart)));

                        if (proc is null)
                        {
                            _log.Fatal("Запуск ffmpeg для сдвига метаданных файла {File} не удался. Записи не будут выгружены в Telegram.", tmp);
                            throw new ThreadStateException();
                        }

                        proc.ErrorDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) _toolLog.Verbose("[ffmpeg faststart]: {Line}", e.Data); };
                        proc.BeginErrorReadLine();

                        await proc.WaitForExitAsync(cts);

                        if (proc.ExitCode != 0)
                        {
                            _log.Error("Возможна ошибка при сдвиге метаданных для файла {File}, ffmpeg завершился с кодом {Code}. temp файл оставлен для диагностики; в Telegram будет загружен возможно повреждённый файл {Src}.", tmp, proc.ExitCode, src);
                        }
                        else
                        {
                            _log.Information("ffmpeg успешно сдвинул метаданные. Старый файл {Tmp} удалён, результат в {Src}.", tmp, src);
                            File.Delete(tmp);
                        }
                    }
                    catch (OperationCanceledException) { throw new ThreadStateException(); }
                    catch (ThreadStateException) { throw; }
                    catch (Exception ex)
                    {
                        _log.Fatal(ex, "Сдвиг метаданных для файла {File} не удался. Записи не будут выгружены в Telegram. Ошибка:", tmp);
                        throw new ThreadStateException();
                    }
                    finally
                    {
                        proc?.Dispose();
                    }
                }
                finally
                {
                    limiter.Release();
                }
            }, cts));
        }

        await Task.WhenAll(tasks);
        _log.Information("Сдвиг метаданных завершён для всех фрагментов.");
    }

    private string? FinalizeOutputFolder(string transcodeResultDirectory)
    {
        var src = transcodeResultDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var dst = src + "_FINISHED";
        int i = 1;

        while (Directory.Exists(dst))
            dst = $"{src}_FINISHED_{++i}";

        try
        {
            Directory.Move(src, dst);
            _log.Information("Директория с результатами перекодирования переименована -> {Dir}.", dst);
            return dst;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Не удалось переименовать директорию с результатами перекодирования. Файлы не будут загружены в Telegram. Требуется ручное вмешательство. Ошибка:");
            return null;
        }
    }
}
