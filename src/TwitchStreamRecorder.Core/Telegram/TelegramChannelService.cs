using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;
using Serilog;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types;
using TL;
using TwitchStreamRecorder.Core.Recording;
using WTelegram;

namespace TwitchStreamRecorder.Core.Telegram;

internal sealed record TelegramOptions(
    string ChannelId,
    string ChannelChatId,
    int ApiId,
    string ApiHash,
    string DataDirectory,
    string? PreviewVideo);

/// <summary>
/// Publishes a stream session to a Telegram channel: a headline post when the stream starts (kept up to date
/// with titles/categories), the 1080p VOD as albums in the channel and the 720p VOD as replies in the linked
/// discussion group. Large uploads go through WTelegramBot (MTProto, up to 2 GB per file).
/// </summary>
internal sealed class TelegramChannelService : IAsyncDisposable
{
    private const int CaptionLimit = 1024;
    private const int TextLimit = 4096;

    private readonly ThumbnailGenerator _thumbnailGenerator;
    private readonly HeadlineTelegramMessageBuilder _headline;
    private readonly HeadlineTelegramMessageBuilder.StreamInfo _streamInfo = new();
    private readonly TelegramOptions _opt;
    private readonly TelegramBotClient _tgBot;
    private readonly IActivitySink _activity;
    private int _streamOnlineMsgId = -1;
    private bool _streamOnlineMsgIsMedia = true;
    private WTelegram.Types.Message[]? _1080Msg;
    private readonly MemoryCache _map = new(new MemoryCacheOptions());

    private readonly SqliteConnection _db;
    private readonly Bot _bot;
    private readonly string _updatesStatePath;

    private readonly ILogger _log;

    private static readonly SemaphoreSlim SendLocker = new(1, 1);

    private readonly ConcurrentDictionary<int, TaskCompletionSource<int>> _rootMsgIds = new();
    private int _maxBatch;
    private int _lastPin = -1;
    private readonly UpdateManager? _manager;

    private TaskCompletionSource<int> GetTcs(int batchNo) => _rootMsgIds.GetOrAdd(batchNo, _ => new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously));

    public TelegramChannelService(TelegramOptions options, TelegramBotClient tgBot, HeadlineTelegramMessageBuilder headline,
                                  IActivitySink activity, ILogger logger)
    {
        _opt = options;
        _tgBot = tgBot;
        _headline = headline;
        _activity = activity;
        _log = logger.ForContext("Source", "TelegramChannelService");

        WTelegram.Helpers.Log = (lvl, txt) =>
        {
            if (lvl == 4 && txt.Contains("RpcError 420"))
            {
                _log.Warning(txt);
                return;
            }

            switch (lvl)
            {
                case 2:
                    if (!txt.StartsWith("Got Updates_State")) _log.Information(txt);
                    else _log.Verbose(txt);
                    break;
                case 3: _log.Warning(txt); break;
                case 4: _log.Error(txt); break;
                case 5: _log.Fatal(txt); break;
            }
        };

        Directory.CreateDirectory(_opt.DataDirectory);
        _updatesStatePath = Path.Combine(_opt.DataDirectory, "Updates.state");

        _db = new SqliteConnection($"Data Source={Path.Combine(_opt.DataDirectory, "wtbot.db")}");
        _db.Open();

        string? TgConfig(string key) => key switch
        {
            "bot_token" => _tgBot.Token,
            "api_id" => _opt.ApiId.ToString(),
            "api_hash" => _opt.ApiHash,
            "session_pathname" => Path.Combine(_opt.DataDirectory, "WTelegram.session"),

            "upload_threads" => "2",
            "upload_chunk" => "2097152",
            "flood_delay" => "750",
            _ => null
        };

        _bot = new Bot(TgConfig, _db);

        _bot.Client.PingInterval = 300;
        _manager = _bot.Client.WithUpdateManager(OnUpdate, _updatesStatePath);
        _manager.InactivityThreshold = TimeSpan.FromMinutes(60);

        _thumbnailGenerator = new ThumbnailGenerator(logger);
    }

    public async Task BotLoginAsync() => await _bot.Client.LoginBotIfNeeded();

    private async Task OnUpdate(TL.Update upd)
    {
        if (upd is UpdateNewChannelMessage { message: MessageService svc })
            await TryDeleteIfJoinOrLeaveAsync(svc);

        if (upd is UpdateEditChannelMessage edited)
            await TryEdit720MediaCaption(edited);
    }

    /// <summary>Mirrors caption edits of a 1080p album item in the channel onto its 720p twin in the discussion group.</summary>
    private async Task TryEdit720MediaCaption(UpdateEditChannelMessage edited)
    {
        if (!_map.TryGetValue(edited.message.ID, out int chatMsgId))
            return;

        var m = (TL.Message)edited.message;
        var htmlCaption = _bot.Client.EntitiesToHtml(m.message, m.entities);
        var normalized = string.IsNullOrWhiteSpace(htmlCaption) ? string.Empty : htmlCaption;

        try
        {
            await _tgBot.EditMessageCaption(
                chatId: _opt.ChannelChatId,
                messageId: chatMsgId,
                caption: normalized == string.Empty ? null : normalized,
                parseMode: global::Telegram.Bot.Types.Enums.ParseMode.Html);
        }
        catch (ApiRequestException apiEx) when (apiEx.ErrorCode == 400 && apiEx.Message.Contains("message is not modified"))
        {
            _log.Information("Подпись у видео в канале по ID: {Id} не изменилась — игнорирую (скорее всего была проставлена реакция).", edited.message.ID);
            return;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Не удалось добавить описание для 720p видео в чате канала по ID: {Id}. Требуется ручное вмешательство. Ошибка:", chatMsgId);
            return;
        }

        _log.Information("Успешное добавление описания для 720p видео в чате канала по ID: {Id}.", chatMsgId);
    }

    private async Task TryDeleteIfJoinOrLeaveAsync(MessageService svc)
    {
        if (svc.action is not (MessageActionChatAddUser or MessageActionChatJoinedByLink or MessageActionChatJoinedByRequest or MessageActionChatDeleteUser))
            return;

        try
        {
            var chat = await _bot.GetChat(_opt.ChannelChatId);
            await _bot.DeleteMessages(chat, svc.ID);
            _log.Information("Удалено сервисное сообщение о входе/выходе участника в чате канала.");
        }
        catch (Exception ex)
        {
            _log.Error(ex, "Не удалось удалить сервисное сообщение о входе/выходе участника в чате канала. Ошибка:");
        }
    }

    // ---- Headline post ----------------------------------------------------------------------------

    private string? ResolvePreviewVideo()
    {
        if (!string.IsNullOrWhiteSpace(_opt.PreviewVideo))
            return File.Exists(_opt.PreviewVideo) ? _opt.PreviewVideo : null;

        // Backwards compatibility: the original recorder looked for this file next to the executable.
        foreach (var dir in new[] { _opt.DataDirectory, AppContext.BaseDirectory })
        {
            var legacy = Path.Combine(dir, "newStreamPreview_720p.mp4");
            if (File.Exists(legacy)) return legacy;
        }

        return null;
    }

    /// <param name="thumbnailUrl">Twitch stream thumbnail, used when no preview video is configured.</param>
    public async Task SendStreamOnlineMsg(string title, string category, string? thumbnailUrl, CancellationToken cts)
    {
        _streamInfo.Titles.Add(title);
        _streamInfo.Categories.Add(category);
        _streamInfo.Date = DateTime.Now;

        (var msgText, var entities) = _headline.Build(_streamInfo, HeadlineTelegramMessageBuilder.SessionStage.Live);

        var previewPath = ResolvePreviewVideo();

        for (int i = 1; i <= 10; i++)
        {
            try
            {
                if (previewPath != null)
                {
                    await using var streamPreview = File.OpenRead(previewPath);
                    var duration = await MediaInfo.GetDurationSeconds(previewPath);
                    var (width, height) = TryGetResolution(previewPath) ?? (1280, 720);

                    var msg = await _tgBot.SendVideo(
                        chatId: _opt.ChannelId,
                        video: global::Telegram.Bot.Types.InputFile.FromStream(streamPreview, Path.GetFileName(previewPath)),
                        duration: duration,
                        width: width,
                        height: height,
                        caption: msgText,
                        captionEntities: entities,
                        supportsStreaming: true,
                        cancellationToken: cts);

                    (_streamOnlineMsgId, _streamOnlineMsgIsMedia) = (msg.MessageId, true);
                }
                else if (!string.IsNullOrWhiteSpace(thumbnailUrl) && i <= 3)
                {
                    // Cache-buster: Twitch serves the previous broadcast's thumbnail for a while.
                    var url = $"{thumbnailUrl}{(thumbnailUrl.Contains('?') ? '&' : '?')}t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";

                    var msg = await _tgBot.SendPhoto(
                        chatId: _opt.ChannelId,
                        photo: global::Telegram.Bot.Types.InputFile.FromUri(url),
                        caption: msgText,
                        captionEntities: entities,
                        cancellationToken: cts);

                    (_streamOnlineMsgId, _streamOnlineMsgIsMedia) = (msg.MessageId, true);
                }
                else
                {
                    var msg = await _tgBot.SendMessage(
                        chatId: _opt.ChannelId,
                        text: msgText,
                        entities: entities,
                        cancellationToken: cts);

                    (_streamOnlineMsgId, _streamOnlineMsgIsMedia) = (msg.MessageId, false);
                }

                _log.Information("Сообщение о начале стрима опубликовано успешно.");
                return;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Error(ex, "Не удалось открыть файл превью {File}; сообщение будет отправлено без него. Ошибка:", previewPath);
                previewPath = null;
            }
            catch (Exception ex)
            {
                if (i == 10)
                {
                    _log.Error(ex, "Не удалось опубликовать сообщение о начале стрима после нескольких попыток. Требуется ручное вмешательство.");
                    return;
                }

                _log.Warning(ex, "Попытка ({Attempt}) опубликовать сообщение о начале стрима не удалась. Повтор через: {Delay}c. Ошибка:", i, 5 * i);
                await Task.Delay(TimeSpan.FromSeconds(5 * i), cts);
            }
        }
    }

    private static (int, int)? TryGetResolution(string path)
    {
        try
        {
            var (w, h) = MediaInfo.GetVideoResolution(path);
            return w > 0 && h > 0 ? (w, h) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Edits the headline post (caption for media posts, text otherwise) with retries.</summary>
    /// <returns><c>false</c> when the edit ultimately failed (the post is then no longer tracked).</returns>
    private async Task<bool> EditHeadlineAsync(HeadlineTelegramMessageBuilder.SessionStage stage, string what, CancellationToken cts)
    {
        if (_streamOnlineMsgId == -1)
            return false;

        (var msgText, var entities) = _headline.Build(_streamInfo, stage);

        var limit = _streamOnlineMsgIsMedia ? CaptionLimit : TextLimit;
        if (msgText.Length > limit)
        {
            _log.Error("Текст заглавного сообщения превысил {Limit} символов => редактирование ({What}) отменено.", limit, what);
            return false;
        }

        for (int i = 1; i <= 10; i++)
        {
            try
            {
                if (_streamOnlineMsgIsMedia)
                    await _tgBot.EditMessageCaption(chatId: _opt.ChannelId, messageId: _streamOnlineMsgId, caption: msgText,
                                                    captionEntities: entities, cancellationToken: cts);
                else
                    await _tgBot.EditMessageText(chatId: _opt.ChannelId, messageId: _streamOnlineMsgId, text: msgText,
                                                 entities: entities, cancellationToken: cts);

                _log.Information("Редактирование сообщения о начале стрима прошло успешно ({What}).", what);
                return true;
            }
            catch (ApiRequestException apiEx) when (apiEx.ErrorCode == 400 && apiEx.Message.Contains("message is not modified"))
            {
                return true;
            }
            catch (OperationCanceledException) { return false; }
            catch (Exception ex)
            {
                if (i == 10)
                {
                    _log.Error(ex, "Редактирование сообщения о начале стрима ({What}) не удалось после нескольких попыток. Требуется ручное вмешательство. Ошибка:", what);
                    _streamOnlineMsgId = -1;
                    return false;
                }

                _log.Warning(ex, "Попытка ({Attempt}) редактирования сообщения о начале стрима ({What}) не удалась. Повтор через: {Delay}c. Ошибка:", i, what, 5 * i);
                await Task.Delay(TimeSpan.FromSeconds(5 * i), cts);
            }
        }

        return false;
    }

    public async Task UpdateStreamOnlineMsg(string newTitle, string newCategory, CancellationToken cts)
    {
        if (_streamOnlineMsgId == -1)
            return;

        bool nt = false, nc = false;

        if (!string.IsNullOrWhiteSpace(newTitle) && !_streamInfo.Titles.Contains(newTitle))
        {
            _streamInfo.Titles.Add(newTitle);
            nt = true;
        }

        if (!string.IsNullOrWhiteSpace(newCategory) && !_streamInfo.Categories.Contains(newCategory))
        {
            _streamInfo.Categories.Add(newCategory);
            nc = true;
        }

        if (!nt && !nc)
            return;

        var what = string.Join("; ", new[] { nt ? "новый тайтл: " + newTitle : null, nc ? "новая категория: " + newCategory : null }.OfType<string>());

        if (!await EditHeadlineAsync(HeadlineTelegramMessageBuilder.SessionStage.Live, what, cts))
        {
            // Keep the post consistent with what is shown if the edit was rejected (e.g. too long).
            if (nt) _streamInfo.Titles.Remove(newTitle);
            if (nc) _streamInfo.Categories.Remove(newCategory);
        }
    }

    public Task FinalizeStreamOnlineMsg(CancellationToken cts) =>
        EditHeadlineAsync(HeadlineTelegramMessageBuilder.SessionStage.LiveEnded, "стрим завершён", cts);

    // ---- VOD uploads ------------------------------------------------------------------------------

    public async Task SendFinalStreamVOD(IEnumerable<string> VODsFiles, int videoWidth, int videoHeight, CancellationToken cts)
    {
        await _bot.Client.LoginBotIfNeeded();

        const int BatchSize = 10;

        var vodFiles = VODsFiles.Where(f => !Path.GetFileName(f).Contains("temp")).Order(StringComparer.Ordinal).ToArray();

        try
        {
            for (int offset = 0; offset < vodFiles.Length; offset += BatchSize)
            {
                var media = new List<IAlbumInputMedia>();
                var openedStreams = new List<Stream>();

                _activity.Report("upload1080", $"Загрузка {videoHeight}p в Telegram ({offset + 1}–{Math.Min(offset + BatchSize, vodFiles.Length)} из {vodFiles.Length})",
                                 (double)offset / vodFiles.Length);

                _log.Information("Подготовка перекодированных фрагментов стрима ({Height}p) для загрузки в телеграм канал {Channel}...", videoHeight, _opt.ChannelId);

                try
                {
                    foreach (var file in vodFiles.Skip(offset).Take(BatchSize))
                    {
                        var thumb = await _thumbnailGenerator.GenerateAsync(file, new ThumbnailOptions(Seek: TimeSpan.FromSeconds(2)), cts);
                        var duration = await MediaInfo.GetDurationSeconds(file);

                        var fs = File.OpenRead(file);
                        FileStream? thumbStream = thumb != null ? File.OpenRead(thumb) : null;

                        openedStreams.Add(fs);
                        if (thumbStream != null)
                            openedStreams.Add(thumbStream);

                        media.Add(new InputMediaVideo(new InputFileStream(fs, Path.GetFileName(file)))
                        {
                            Width = videoWidth,
                            Height = videoHeight,
                            Duration = duration,
                            Thumbnail = thumbStream != null ? new InputFileStream(thumbStream, Path.GetFileName(thumb)) : null,
                            SupportsStreaming = true
                        });
                    }

                    _log.Information("{Ready} из {Total} перекодированных фрагментов ({Height}p) стрима готовы к загрузке.", offset + media.Count, vodFiles.Length, videoHeight);
                }
                catch (Exception ex)
                {
                    _log.Error(ex, "Не удалось подготовить список перекодированных фрагментов ({Height}p) для загрузки. Требуется ручное вмешательство. Ошибка:", videoHeight);

                    foreach (var s in openedStreams)
                        s.Dispose();

                    _streamInfo.Titles.Clear();
                    _streamInfo.Categories.Clear();
                    _streamOnlineMsgId = -1;

                    break;
                }

                var batchNo = offset / BatchSize;
                var tcs = GetTcs(batchNo);

                await SendLocker.WaitAsync(cts);
                try
                {
                    _log.Information("Начало загрузки фрагментов ({Height}p) стрима в телеграм канал {Channel}...", videoHeight, _opt.ChannelId);

                    _1080Msg = await Retry(async () => await _bot.SendMediaGroup(_opt.ChannelId, media), cts);

                    _log.Information("Фрагменты ({Height}p) ({Done} из {Total}) загружены успешно.", videoHeight, offset + media.Count, vodFiles.Length);

                    // A post in the channel is automatically forwarded into the linked group and pinned there.
                    // Find that pinned copy and unpin it so only headline posts stay pinned; its ID is what the
                    // 720p album replies to.
                    await Task.Delay(TimeSpan.FromSeconds(3), cts);
                    var chat = await _bot.GetChat(_opt.ChannelChatId);
                    var message = chat.PinnedMessage;

                    if (message != null)
                    {
                        int i = 0;
                        while ((_lastPin != -1 && message!.MessageId == _lastPin) || !string.IsNullOrEmpty(message!.Caption))
                        {
                            if (i == 10)
                            {
                                _log.Warning("Не удалось получить нужное закреплённое сообщение в чате канала. Требуется ручное вмешательство.");
                                throw new OperationCanceledException();
                            }

                            i++;
                            await Task.Delay(TimeSpan.FromSeconds(3), cts);
                            chat = await _bot.GetChat(_opt.ChannelChatId); // the chat object is a snapshot; re-read it
                            message = chat.PinnedMessage;
                        }

                        _lastPin = message.MessageId;
                        await _bot.PinUnpinChatMessage(_opt.ChannelChatId, message.MessageId, false, true);
                        _log.Information("Сообщение с фрагментами записи в {Height}p откреплено в чате {Chat}.", videoHeight, _opt.ChannelChatId);

                        tcs.TrySetResult(message.MessageId);
                        _maxBatch = batchNo;
                    }
                    else
                    {
                        _log.Warning("Не было найдено закреплённое сообщение.");
                    }
                }
                catch (OperationCanceledException)
                {
                    _streamInfo.Titles.Clear();
                    _streamInfo.Categories.Clear();
                    _streamOnlineMsgId = -1;
                    tcs.TrySetCanceled(cts);

                    break;
                }
                catch (Exception ex)
                {
                    _log.Error(ex, "Неожиданные проблемы при загрузке в телеграм канал и последующей обработке фрагментов в {Height}p. Ошибка:", videoHeight);
                    tcs.TrySetCanceled(CancellationToken.None);
                    break;
                }
                finally
                {
                    SendLocker.Release();

                    foreach (var s in openedStreams)
                        s.Dispose();
                }
            }
        }
        finally
        {
            _activity.Report("upload1080", null);
        }

        _lastPin = -1;

        if (!await EditHeadlineAsync(HeadlineTelegramMessageBuilder.SessionStage.Vod1080Uploaded, $"записи {videoHeight}p загружены", cts))
        {
            _streamInfo.Titles.Clear();
            _streamInfo.Categories.Clear();
        }
    }

    public async Task SendFinalStreamVOD720(IEnumerable<string> VODsFiles, CancellationToken cts)
    {
        await _bot.Client.LoginBotIfNeeded();

        const int BatchSize = 10;

        var vodFiles = VODsFiles.Order(StringComparer.Ordinal).ToArray();

        try
        {
            for (int offset = 0; offset < vodFiles.Length; offset += BatchSize)
            {
                var media = new List<IAlbumInputMedia>();
                var openedStreams = new List<Stream>();

                _activity.Report("upload720", $"Загрузка 720p в Telegram ({offset + 1}–{Math.Min(offset + BatchSize, vodFiles.Length)} из {vodFiles.Length})",
                                 (double)offset / vodFiles.Length);

                _log.Information("Подготовка фрагментов стрима (720p) для загрузки в комментарии телеграм канала {Channel}...", _opt.ChannelId);

                try
                {
                    foreach (var file in vodFiles.Skip(offset).Take(BatchSize))
                    {
                        var thumb = await _thumbnailGenerator.GenerateAsync(file, new ThumbnailOptions(Seek: TimeSpan.FromSeconds(2)), cts);
                        var duration = await MediaInfo.GetDurationSeconds(file);

                        var fs = File.OpenRead(file);
                        FileStream? thumbStream = thumb != null ? File.OpenRead(thumb) : null;

                        openedStreams.Add(fs);
                        if (thumbStream != null)
                            openedStreams.Add(thumbStream);

                        media.Add(new InputMediaVideo(new InputFileStream(fs, Path.GetFileName(file)))
                        {
                            Width = 1280,
                            Height = 720,
                            Duration = duration,
                            Thumbnail = thumbStream != null ? new InputFileStream(thumbStream, Path.GetFileName(thumb)) : null,
                            SupportsStreaming = true
                        });
                    }

                    _log.Information("{Ready} из {Total} фрагментов (720p) стрима готовы к загрузке.", offset + media.Count, vodFiles.Length);
                }
                catch (Exception ex)
                {
                    _log.Error(ex, "Не удалось подготовить список фрагментов (720p) для загрузки. Требуется ручное вмешательство. Ошибка:");

                    foreach (var s in openedStreams)
                        s.Dispose();

                    _streamInfo.Titles.Clear();
                    _streamInfo.Categories.Clear();
                    _streamOnlineMsgId = -1;

                    break;
                }

                await SendLocker.WaitAsync(cts);
                try
                {
                    _log.Information("Начало загрузки фрагментов (720p) стрима в комментарии телеграм канала {Channel}...", _opt.ChannelId);

                    var batch = offset / BatchSize;
                    var batchNo = batch > _maxBatch ? _maxBatch : batch;
                    var tcs = GetTcs(batchNo);

                    int replyTo;
                    try
                    {
                        replyTo = await tcs.Task;
                    }
                    catch (OperationCanceledException)
                    {
                        _log.Error("Batch {Batch}: загрузка 1080p отменена – пропускаем 720p.", batchNo);
                        throw;
                    }

                    var replyParameters = new ReplyParameters
                    {
                        AllowSendingWithoutReply = true,
                        MessageId = replyTo
                    };

                    var message720 = await Retry(async () => await _bot.SendMediaGroup(
                        _opt.ChannelChatId,
                        media,
                        disableNotification: true,
                        replyParameters: replyParameters), cts);

                    _log.Information("Фрагменты (720p) ({Done} из {Total}) загружены успешно.", offset + media.Count, vodFiles.Length);

                    var cacheOptions = new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromDays(14) };

                    if (_1080Msg != null)
                    {
                        foreach (var (msg1080, msg720) in _1080Msg.Zip(message720))
                            _map.Set(key: msg1080.MessageId, value: msg720.MessageId, options: cacheOptions);

                        _log.Information("Сохранены связи между альбомом 1080p в канале и альбомом 720p в чате: правки подписей будут копироваться до {Date}.",
                                         DateTime.Now.AddDays(14));
                    }
                }
                catch (OperationCanceledException)
                {
                    _streamInfo.Titles.Clear();
                    _streamInfo.Categories.Clear();
                    _streamOnlineMsgId = -1;

                    break;
                }
                finally
                {
                    SendLocker.Release();

                    foreach (var s in openedStreams)
                        s.Dispose();

                    _1080Msg = null;
                }
            }
        }
        finally
        {
            _activity.Report("upload720", null);
        }

        if (await EditHeadlineAsync(HeadlineTelegramMessageBuilder.SessionStage.Final, "записи 720p загружены", cts))
        {
            _log.Information("Финальное редактирование сообщения о стриме выполнено.\n================================================================================");
        }

        _rootMsgIds.Clear();
        _streamOnlineMsgId = -1;
        _streamInfo.Titles.Clear();
        _streamInfo.Categories.Clear();
    }

    private async Task<WTelegram.Types.Message[]> Retry(Func<Task<WTelegram.Types.Message[]>> action, CancellationToken ct, int max = 10)
    {
        for (int i = 1; i <= max; i++)
        {
            try
            {
                return await action();
            }
            catch (RpcException ex) when (ex.Code == 420 && i < max)
            {
                var secs = int.TryParse(ex.Message.AsSpan(Math.Min(11, ex.Message.Length)), out var s) ? s : 30;
                _log.Warning(ex, "Слишком много запросов при загрузке фрагментов, повторная попытка через {Secs}с.", secs);
                await Task.Delay(TimeSpan.FromSeconds(secs), ct);
            }
            catch (RpcException ex) when (ex.Code == 303 && i < max)
            {
                _log.Warning(ex, "FILE/NETWORK_MIGRATE (DC migrate) при загрузке фрагментов. Повтор...");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (i < max)
            {
                _log.Warning(ex, "Попытка ({Attempt}) загрузки фрагментов не удалась. Повтор через: {Delay}c. Ошибка:", i, 5 * i);
                await Task.Delay(TimeSpan.FromSeconds(i * 5), ct);
            }
            catch (Exception ex)
            {
                _log.Error(ex, "Не удалось загрузить фрагменты трансляции после нескольких попыток. Требуется ручное вмешательство. Ошибка:");
                throw new OperationCanceledException();
            }
        }

        throw new OperationCanceledException();
    }

    public async ValueTask DisposeAsync()
    {
        _manager?.SaveState(_updatesStatePath);
        _bot.Dispose();
        await _db.DisposeAsync();
        _map.Dispose();
    }
}
