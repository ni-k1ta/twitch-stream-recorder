using System.Collections.Concurrent;
using System.Diagnostics;
using FFMpegCore;
using Serilog;
using Serilog.Core;
using Telegram.Bot;
using TwitchLib.Api;
using TwitchLib.EventSub.Websockets;
using TwitchLib.EventSub.Websockets.Core.EventArgs.Channel;
using TwitchStreamRecorder.Core.Cleanup;
using TwitchStreamRecorder.Core.Configuration;
using TwitchStreamRecorder.Core.Logging;
using TwitchStreamRecorder.Core.Platform;
using TwitchStreamRecorder.Core.Recording;
using TwitchStreamRecorder.Core.Telegram;
using TwitchStreamRecorder.Core.Twitch;

namespace TwitchStreamRecorder.Core;

public sealed class RecorderHostOptions
{
    /// <summary>Write the log (including raw Streamlink/FFmpeg output) to the console.</summary>
    public bool ConsoleLogging { get; init; }

    /// <summary>In-app log viewer sink (desktop).</summary>
    public LogBuffer? LogBuffer { get; init; }
}

/// <summary>
/// The recorder: waits for the channel to go live (Twitch EventSub), records it with Streamlink, transcodes
/// with FFmpeg and publishes to Telegram. Can be started and stopped repeatedly (e.g. after settings change).
/// </summary>
public sealed class RecorderHost : IAsyncDisposable
{
    private const int BufferSize = 512 * 1024;
    private static readonly TimeSpan DebounceDelay = TimeSpan.FromSeconds(8);

    private readonly HostPaths _paths;
    private readonly SettingsStore _store;
    private readonly RecorderHostOptions _options;
    private readonly ActivityTracker _activities;
    private readonly object _statusLock = new();
    private readonly SemaphoreSlim _lifecycle = new(1, 1);

    private RecorderStatus _status = RecorderStatus.Stopped;
    private CancellationTokenSource? _runCts;
    private Task? _runTask;

    public RecorderHost(HostPaths paths, RecorderHostOptions? options = null)
    {
        _paths = paths;
        _store = new SettingsStore(paths.ConfigFile);
        _options = options ?? new RecorderHostOptions();
        _activities = new ActivityTracker(list => UpdateStatus(s => s with { Activities = list }));
    }

    public HostPaths Paths => _paths;
    public SettingsStore Store => _store;

    public RecorderStatus Status
    {
        get { lock (_statusLock) return _status; }
    }

    /// <summary>Raised on a background thread whenever <see cref="Status"/> changes.</summary>
    public event Action<RecorderStatus>? StatusChanged;

    public bool IsRunning => _runTask is { IsCompleted: false };

    private void UpdateStatus(Func<RecorderStatus, RecorderStatus> change)
    {
        RecorderStatus next;
        lock (_statusLock)
        {
            next = change(_status);
            if (next == _status) return;
            _status = next;
        }

        try { StatusChanged?.Invoke(next); }
        catch { /* a UI handler must never break the recorder */ }
    }

    /// <summary>Starts recording with the settings currently saved in the store. No-op when already running.</summary>
    public async Task StartAsync()
    {
        await _lifecycle.WaitAsync();
        try
        {
            if (IsRunning) return;

            _runCts = new CancellationTokenSource();
            var token = _runCts.Token;
            _activities.Clear();
            UpdateStatus(_ => new RecorderStatus { State = RecorderState.Starting });
            _runTask = Task.Run(() => RunAsync(token));
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <summary>Stops gracefully: lets the current pipeline wind down, kills child processes, removes EventSub subscriptions.</summary>
    public async Task StopAsync()
    {
        await _lifecycle.WaitAsync();
        try
        {
            if (_runCts == null || _runTask == null) return;

            if (IsRunning)
                UpdateStatus(s => s.State == RecorderState.Faulted ? s : s with { State = RecorderState.Stopping });

            _runCts.Cancel();
            try { await _runTask; } catch { /* reported through status */ }

            // Never leave the status at "Stopping"; keep "Faulted" so the error stays visible.
            UpdateStatus(s => s.State == RecorderState.Stopping ? RecorderStatus.Stopped with { Channel = s.Channel } : s);

            _runCts.Dispose();
            _runCts = null;
            _runTask = null;
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async Task RestartAsync()
    {
        await StopAsync();
        await StartAsync();
    }

    /// <summary>Completes when the current run ends (stopped or faulted).</summary>
    public Task Completion => _runTask ?? Task.CompletedTask;

    public async ValueTask DisposeAsync() => await StopAsync();

    // ============================================================================================

    private async Task RunAsync(CancellationToken ct)
    {
        RecorderSettings settings;
        try
        {
            settings = _store.Load();
        }
        catch (Exception ex)
        {
            Fault($"Не удалось прочитать настройки: {ex.Message}");
            return;
        }

        var problems = settings.Validate();
        if (problems.Count > 0)
        {
            Fault(string.Join(Environment.NewLine, problems));
            return;
        }

        var session = new Session(this, settings, ct);
        try
        {
            await session.RunAsync();
            UpdateStatus(_ => RecorderStatus.Stopped);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            UpdateStatus(_ => RecorderStatus.Stopped);
        }
        catch (Exception ex)
        {
            session.Log.Fatal(ex, "Запись остановлена из-за ошибки.");
            Fault(ex.Message);
        }
        finally
        {
            await session.DisposeAsync();
            _activities.Clear();
        }
    }

    private void Fault(string error) =>
        UpdateStatus(s => new RecorderStatus { State = RecorderState.Faulted, Channel = s.Channel, Error = error });

    /// <summary>Saves only the Twitch tokens, so a refresh never overwrites other settings edited meanwhile.</summary>
    private void PersistTokens(RecorderSettings live, ILogger log)
    {
        try
        {
            var onDisk = _store.Load();
            onDisk.UserToken = live.UserToken;
            onDisk.RefreshToken = live.RefreshToken;
            _store.Save(onDisk);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Не удалось сохранить обновлённые токены.");
        }
    }

    // ============================================================================================

    /// <summary>One run of the recorder, from start to stop. Mirrors the original console program.</summary>
    private sealed class Session : IAsyncDisposable
    {
        private readonly RecorderHost _host;
        private readonly RecorderSettings _cfg;
        private readonly CancellationToken _ct;
        private readonly Logger _logger;
        private readonly HttpClient _http = new();
        private readonly EventSubWebsocketClient _ws = new();
        private readonly StreamState _stream = new();
        private readonly TelegramBotClient? _tgBot;
        private readonly string _outputRoot;
        private string _encoder = EncoderDetector.CpuEncoder;

        private TelegramChannelService? _tgChannel;
        private Result720Cleaner? _result720Cleaner;
        private TwitchEventSubscribeManager? _eventSubscribe;
        private TokenRefresher? _token;

        private BlockingCollection<string> _bufferFilesQueue = new();
        private ConcurrentQueue<Task> _pendingBufferCopies = new();
        private RecorderService _recorder = null!;
        private TranscoderService _transcoder = null!;
        private Task? _recordingTask;
        private Task? _transcodingTask;

        private CancellationTokenSource? _debounceCts;
        private TwitchLib.EventSub.Core.AsyncEventHandler<ChannelUpdateArgs>? _channelUpdHandler;

        public ILogger Log { get; }

        public Session(RecorderHost host, RecorderSettings cfg, CancellationToken ct)
        {
            _host = host;
            _cfg = cfg;
            _ct = ct;
            _outputRoot = host._paths.ResolveOutputDirectory(cfg);

            if (!string.IsNullOrWhiteSpace(cfg.TelegramBotToken) && (cfg.IsTelegramEnabled || cfg.TelegramLogChatId != 0))
                _tgBot = new TelegramBotClient(cfg.TelegramBotToken);

            _logger = LoggingSetup.Create(host._paths.LogDirectory, cfg.ChannelLogin, host._options.ConsoleLogging,
                                          host._options.LogBuffer, _tgBot, cfg.TelegramLogChatId);
            Log = _logger.ForContext("Channel", cfg.ChannelLogin).ForContext("Source", "Main");

            host.UpdateStatus(s => s with { Channel = cfg.ChannelLogin });
        }

        private TranscoderOptions TranscoderOptions =>
            new(_encoder, _cfg.SegmentMinutes, _cfg.IsTelegramEnabled, _cfg.IsTelegramEnabled && _cfg.Upload720p);

        private RecorderService NewRecorder() =>
            new(_logger, _stream, _outputRoot, (long)(_cfg.MinFreeSpaceGb * 1024 * 1024 * 1024), _cfg.StreamQuality);

        private TranscoderService NewTranscoder() => new(_logger, _stream, _host._activities, TranscoderOptions);

        public async Task RunAsync()
        {
            Log.Information("Инициализация и запуск всех внутренних сервисов... (ОС: {OS})", System.Runtime.InteropServices.RuntimeInformation.OSDescription);
            Directory.CreateDirectory(_outputRoot);
            Log.Information("Папка для записей: {Dir}", _outputRoot);

            // ---- tools -----------------------------------------------------------------------
            ToolLocator.Configure(_cfg.FfmpegPath, _cfg.StreamlinkPath);
            await new ToolInstaller(_logger).EnsureToolsInstalledAsync(_cfg.AutoInstallTools, _ct);

            var ffprobe = ToolLocator.Find(Tool.Ffprobe) ?? ToolLocator.Find(Tool.Ffmpeg);
            if (ffprobe != null)
                GlobalFFOptions.Configure(new FFOptions { BinaryFolder = Path.GetDirectoryName(ffprobe)! });

            // ---- video encoder: detect the best one for this machine, or use the configured one ---
            IReadOnlyList<string> gpus = [];
            if (_cfg.VideoEncoder is "" or "auto")
            {
                var detection = await EncoderDetector.DetectAsync(_logger, _ct);
                _encoder = detection.Encoder;
                gpus = detection.Gpus;
            }
            else
            {
                _encoder = _cfg.VideoEncoder;
                gpus = await EncoderDetector.ListGpusAsync(_ct);
            }

            Log.Information("Видеокодек: {Encoder} ({Name})", _encoder, EncoderDetector.Describe(_encoder));
            _host.UpdateStatus(s => s with { Encoder = EncoderDetector.Describe(_encoder), Gpus = gpus });

            _recorder = NewRecorder();
            _transcoder = NewTranscoder();

            // ---- Twitch auth -----------------------------------------------------------------
            var api = new TwitchAPI();
            api.Settings.ClientId = _cfg.ClientId;
            api.Settings.AccessToken = _cfg.UserToken;

            _token = new TokenRefresher(_cfg, api, _http, () => _host.PersistTokens(_cfg, Log), _logger);
            _token.TokenUpdated += exp => _host.UpdateStatus(s => s with { TokenExpires = new DateTimeOffset(exp, TimeSpan.Zero) });
            await _token.RefreshAccessTokenAsync(_ct);

            string channelId;
            while (true)
            {
                channelId = await ResolveChannelIdAsync(api);
                if (!string.IsNullOrEmpty(channelId)) break;

                Log.Information("Повторная попытка получить Twitch логин в Helix через 1 мин...");
                await Task.Delay(TimeSpan.FromMinutes(1), _ct);
            }

            Log.Information("channelId = {Id} for user login = {Login}", channelId, _cfg.ChannelLogin);

            _eventSubscribe = new TwitchEventSubscribeManager(api, _ws, _cfg, channelId, _token, _logger);

            // ---- Telegram --------------------------------------------------------------------
            if (_cfg.IsTelegramEnabled && _tgBot != null)
            {
                var links = new Dictionary<string, string>(_cfg.SocialLinks);
                var liveUrl = links.TryGetValue("Twitch", out var tw) ? tw : $"https://www.twitch.tv/{_cfg.ChannelLogin}";

                _tgChannel = new TelegramChannelService(
                    new TelegramOptions(_cfg.TelegramChannelId, _cfg.TelegramChannelChatId, _cfg.TelegramApiId, _cfg.TelegramApiHash,
                                        _host._paths.DataDirectory, string.IsNullOrWhiteSpace(_cfg.TelegramPreviewVideo) ? null : _cfg.TelegramPreviewVideo),
                    _tgBot, new HeadlineTelegramMessageBuilder(links, liveUrl), _host._activities, _logger);

                // Needed to receive updates: join/leave service messages in the discussion group are deleted automatically.
                await _tgChannel.BotLoginAsync();
            }
            else
            {
                Log.Information("Публикация в Telegram отключена – записи только сохраняются на диск.");
            }

            _result720Cleaner = new Result720Cleaner(_outputRoot, TimeSpan.FromHours(_cfg.Result720RetentionHours), _logger);

            var twitchLink = $"twitch.tv/{_cfg.ChannelLogin}";

            // ---- EventSub --------------------------------------------------------------------
            _ws.WebsocketConnected += async (_, _) =>
            {
                Log.Information("WebSocket connected (session {Session})", _ws.SessionId);
                await _eventSubscribe.SubscribeStreamStatusAsync(_ct);
                _host.UpdateStatus(s => s.State == RecorderState.Starting ? s with { State = RecorderState.Waiting } : s);

                if (!_stream.IsLive)
                    await CheckLiveAndStartAsync(api, twitchLink, channelId);
            };

            _ws.WebsocketReconnected += (_, _) =>
            {
                Log.Information("WebSocket reconnected — re‑subscribing (подписки будут пересозданы, т.к. прежний ID WebSocket'а более невалидный)...");
                return Task.CompletedTask;
            };

            _ws.WebsocketDisconnected += async (_, _) =>
            {
                if (_ct.IsCancellationRequested) return;

                Log.Warning("WebSocket disconnected");
                await _token.RefreshAccessTokenAsync(_ct);
                await _eventSubscribe.EnsureConnectedAsync(_ct);
            };

            _ws.ErrorOccurred += (_, e) =>
            {
                Log.Warning(e.Exception, "WebSocket error: {Message}", e.Message);
                return Task.CompletedTask;
            };

            _ws.StreamOnline += async (_, _) =>
            {
                if (_stream.IsLive) return;

                Log.Information("================================================================================\nСтрим запущен, начало записи...");
                await StartSessionAsync(api, twitchLink, channelId);
            };

            _ws.StreamOffline += async (_, _) =>
            {
                _stream.IsLive = false;
                Log.Information("Стрим завершён.");

                _host.UpdateStatus(s => s with { State = RecorderState.Waiting, IsLive = false, LiveSince = null });

                // Fresh pipeline objects for the next stream; the finishing ones keep their own references.
                _pendingBufferCopies = new ConcurrentQueue<Task>();
                _bufferFilesQueue = new BlockingCollection<string>();
                _recorder = NewRecorder();
                _transcoder = NewTranscoder();

                await Task.Delay(TimeSpan.FromSeconds(10));

                if (_channelUpdHandler != null)
                {
                    _ws.ChannelUpdate -= _channelUpdHandler;
                    _channelUpdHandler = null;
                }
            };

            if (!await _ws.ConnectAsync())
            {
                Log.Warning("Не удалось подключиться к Twitch EventSub – повторные попытки...");
                await _eventSubscribe.EnsureConnectedAsync(_ct);
            }

            // ---- background services ---------------------------------------------------------
            _ = _token.RefreshLoopAsync(_ct);
            _ = PendingQueueWatchDogAsync();

            _ = new BufferCleaner(_outputRoot, TimeSpan.FromDays(_cfg.BufferRetentionDays), _logger).RunAsync(_ct);
            if (_cfg.ResultRetentionDays > 0)
                _ = new ResultCleaner(_outputRoot, TimeSpan.FromDays(_cfg.ResultRetentionDays), _logger).RunAsync(_ct);
            _ = new EmptyDirectoryCleaner(_outputRoot).RunAsync(_ct);
            _ = new LogCleaner(_host._paths.LogDirectory, "*.log", TimeSpan.FromDays(_cfg.LogRetentionDays), _logger).RunAsync(_ct);

            if (_cfg.AutoUpdateTools)
            {
                _ = new ToolUpdater(Tool.Ffmpeg, ToolGates.Ffmpeg, TimeSpan.FromDays(14), TimeSpan.FromHours(5), _logger).RunAsync(_ct);
                _ = new ToolUpdater(Tool.Streamlink, ToolGates.Streamlink, TimeSpan.FromDays(14), TimeSpan.FromHours(5), _logger).RunAsync(_ct);
            }

            // ---- run until stopped -----------------------------------------------------------
            try
            {
                await Task.Delay(Timeout.Infinite, _ct);
            }
            catch (OperationCanceledException) { }

            await ShutdownAsync();
        }

        private async Task StartSessionAsync(TwitchAPI api, string twitchLink, string channelId)
        {
            _stream.IsLive = true;

            var sessionDirectory = DirectoriesManager.CreateSessionDirectory(_outputRoot, _cfg.ChannelLogin);

            var recorder = _recorder;
            var transcoder = _transcoder;
            recorder.SetBufferQueue(_bufferFilesQueue, BufferSize, _pendingBufferCopies);
            transcoder.SetBufferQueue(_bufferFilesQueue, BufferSize);

            _host.UpdateStatus(s => s with
            {
                State = RecorderState.Recording,
                IsLive = true,
                LiveSince = DateTimeOffset.Now,
                CurrentSession = sessionDirectory
            });

            _recordingTask = Task.Run(() => recorder.StartRecording(twitchLink, sessionDirectory, _tgChannel, () => _cfg.UserToken, _ct));
            _transcodingTask = Task.Run(() => transcoder.StartTranscoding(sessionDirectory, _tgChannel, _result720Cleaner!, _ct));

            if (_channelUpdHandler == null)
            {
                _channelUpdHandler = async (_, _) =>
                {
                    _debounceCts?.Cancel();
                    _debounceCts?.Dispose();
                    _debounceCts = new CancellationTokenSource();

                    try
                    {
                        await Task.Delay(DebounceDelay, _debounceCts.Token);

                        var (newTitle, newCategory) = await GetStreamInfoAsync(api, channelId);
                        _host.UpdateStatus(s => s with { StreamTitle = newTitle, StreamCategory = newCategory });

                        if (_tgChannel != null)
                            await _tgChannel.UpdateStreamOnlineMsg(newTitle, newCategory, _ct);
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { Log.Warning(ex, "Не удалось обработать изменение информации о канале."); }
                };

                _ws.ChannelUpdate += _channelUpdHandler;
            }

            try
            {
                var (title, category) = await GetStreamInfoAsync(api, channelId);
                _host.UpdateStatus(s => s with { StreamTitle = title, StreamCategory = category });

                if (_tgChannel != null)
                {
                    var thumbnail = await GetThumbnailUrlAsync(api, channelId);
                    await _tgChannel.SendStreamOnlineMsg(title, category, thumbnail, _ct);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log.Error(ex, "Не удалось получить информацию о стриме / опубликовать сообщение о начале стрима.");
            }
        }

        private async Task CheckLiveAndStartAsync(TwitchAPI api, string twitchLink, string channelId)
        {
            var live = await api.Helix.Streams.GetStreamsAsync(userIds: [channelId]);

            if (live.Streams.Length > 0 && !_stream.IsLive)
            {
                Log.Information("Стрим уже идёт, начало записи (но не с начала стрима)...");
                await StartSessionAsync(api, twitchLink, channelId);
            }
        }

        private static async Task<(string title, string game)> GetStreamInfoAsync(TwitchAPI api, string channelId)
        {
            var resp = await api.Helix.Channels.GetChannelInformationAsync(broadcasterId: channelId);
            var ch = resp.Data[0];
            return (ch.Title, ch.GameName);
        }

        private async Task<string?> GetThumbnailUrlAsync(TwitchAPI api, string channelId)
        {
            try
            {
                var live = await api.Helix.Streams.GetStreamsAsync(userIds: [channelId]);
                var url = live.Streams.FirstOrDefault()?.ThumbnailUrl;
                return string.IsNullOrEmpty(url) ? null : url.Replace("{width}", "1280").Replace("{height}", "720");
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Не удалось получить миниатюру стрима.");
                return null;
            }
        }

        private async Task<string> ResolveChannelIdAsync(TwitchAPI api)
        {
            try
            {
                var users = await api.Helix.Users.GetUsersAsync(logins: [_cfg.ChannelLogin]);
                if (users.Users.Length > 0)
                    return users.Users[0].Id;

                Log.Warning("Twitch логин не найден в Helix. Неверный логин или проблемы с подключением.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warning(ex, "Не удалось получить ID канала.");
            }

            return string.Empty;
        }

        private async Task PendingQueueWatchDogAsync()
        {
            try
            {
                while (!_ct.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromMinutes(5), _ct);
                    if (_stream.IsLive)
                    {
                        while (_pendingBufferCopies.TryPeek(out var t) && t.IsCompleted)
                            _pendingBufferCopies.TryDequeue(out _);
                    }
                }
            }
            catch (OperationCanceledException) { }
        }

        private async Task ShutdownAsync()
        {
            Log.Information("Остановка...");
            try
            {
                await Task.WhenAll(_recordingTask ?? Task.CompletedTask, _transcodingTask ?? Task.CompletedTask)
                          .WaitAsync(TimeSpan.FromSeconds(30));
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or AggregateException) { }
            catch (Exception ex) { Log.Warning(ex, "Ошибка при завершении записи."); }

            _bufferFilesQueue.CompleteAdding();

            while (_pendingBufferCopies.TryDequeue(out var t))
            {
                try { await t.WaitAsync(TimeSpan.FromSeconds(10)); } catch { /* best effort */ }
            }

            await KillProcessAsync(_recorder.StreamlinkProc);
            _recorder.StreamlinkProc = null;

            await KillProcessAsync(_transcoder.FfmpegProc);
            _transcoder.FfmpegProc = null;
            await KillProcessAsync(_transcoder.FfmpegProc720);
            _transcoder.FfmpegProc720 = null;

            if (_eventSubscribe != null)
            {
                try
                {
                    using var subCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await _eventSubscribe.DeleteAllSubscriptionsAsync(subCts.Token);
                }
                catch { /* best effort */ }
            }

            try { await _ws.DisconnectAsync().WaitAsync(TimeSpan.FromSeconds(5)); } catch { /* best effort */ }

            Log.Information("Shutdown finished.");
        }

        private static async Task KillProcessAsync(Process? p)
        {
            if (p is null) return;

            try
            {
                if (!p.HasExited)
                    p.Kill(entireProcessTree: true);

                using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await p.WaitForExitAsync(timeoutCts.Token); }
                catch (OperationCanceledException) { }
            }
            catch (InvalidOperationException) { /* not started / already disposed */ }
            finally
            {
                p.Dispose();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_tgChannel != null)
            {
                try { await _tgChannel.DisposeAsync(); } catch (Exception ex) { Log.Debug(ex, "Telegram dispose failed."); }
            }

            if (_result720Cleaner != null)
                await _result720Cleaner.DisposeAsync();

            _debounceCts?.Dispose();
            _http.Dispose();
            await _logger.DisposeAsync();
        }
    }

    // ============================================================================================

    private sealed class ActivityTracker(Action<IReadOnlyList<ActivityInfo>> publish) : IActivitySink
    {
        private readonly object _lock = new();
        private readonly List<ActivityInfo> _items = [];

        public void Report(string key, string? text, double? progress = null, TimeSpan? eta = null)
        {
            IReadOnlyList<ActivityInfo> snapshot;
            lock (_lock)
            {
                var idx = _items.FindIndex(a => a.Key == key);
                if (text == null)
                {
                    if (idx < 0) return;
                    _items.RemoveAt(idx);
                }
                else
                {
                    var item = new ActivityInfo(key, text, progress, eta);
                    if (idx < 0) _items.Add(item);
                    else if (_items[idx] == item) return;
                    else _items[idx] = item;
                }

                snapshot = _items.ToList();
            }

            publish(snapshot);
        }

        public void Clear()
        {
            lock (_lock) _items.Clear();
            publish([]);
        }
    }
}
