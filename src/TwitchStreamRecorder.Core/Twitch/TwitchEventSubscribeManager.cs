using System.Net;
using Serilog;
using TwitchLib.Api;
using TwitchLib.Api.Core.Enums;
using TwitchLib.Api.Core.Exceptions;
using TwitchLib.EventSub.Websockets;
using TwitchStreamRecorder.Core.Configuration;

namespace TwitchStreamRecorder.Core.Twitch;

/// <summary>Creates/removes the EventSub WebSocket subscriptions for the channel, with token refresh and backoff.</summary>
internal sealed class TwitchEventSubscribeManager(TwitchAPI api, EventSubWebsocketClient ws, RecorderSettings cfg,
                                                  string channelId, TokenRefresher token, ILogger logger)
{
    private static readonly (string Type, string Version)[] Events =
    [
        ("stream.online",  "1"),
        ("stream.offline", "1"),
        ("channel.update", "2")
    ];

    private readonly ILogger _log = logger.ForContext("Source", "TwitchEventSubscriber");
    private int _isRunning;

    public async Task SubscribeStreamStatusAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _isRunning, 1) == 1)
        {
            _log.Debug("SubscribeStreamStatusAsync: уже в процессе — пропускаем новый вызов.");
            return;
        }

        try
        {
            await DeleteAllSubscriptionsAsync(ct);

            var condition = new Dictionary<string, string> { { "broadcaster_user_id", channelId } };
            await CreateAllSubscriptionsAsync(condition, ct);

            _log.Information("All subscriptions (online/offline/channel.update) created successfully.");
        }
        finally
        {
            Interlocked.Exchange(ref _isRunning, 0);
        }
    }

    private async Task<T> CallWithTokenRetryAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        int delayMs = 2000;
        int maxDelayMs = 30_000;
        int i = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                i++;
                return await action();
            }
            catch (BadScopeException ex)
            {
                LogFailure(ex, i, ref maxDelayMs, $"BadScopeException 401 ⇒ попытка ({i}) с обновлением токена. Повтор через {delayMs} мс.");
                delayMs = Backoff(delayMs, maxDelayMs);
                await Task.Delay(delayMs, ct);
                await token.RefreshAccessTokenAsync(ct);
            }
            catch (TooManyRequestsException ex)
            {
                if (i % 10 == 0)
                    _log.Error(ex, "Длительное время наблюдается TooManyRequestsException. Возможно требуется ручное вмешательство. Ошибка:");

                var delay = TimeSpan.FromSeconds(10);
                if (ex.Data["Ratelimit-Reset"]?.ToString() is { } reset && long.TryParse(reset, out var unix))
                    delay = DateTimeOffset.FromUnixTimeSeconds(unix) - DateTimeOffset.UtcNow + TimeSpan.FromSeconds(2);
                if (delay < TimeSpan.FromSeconds(1)) delay = TimeSpan.FromSeconds(1);

                _log.Warning(ex, "429 ⇒ Слишком много запросов, попытка ({Attempt}) повтор через {Delay:F0}с.", i, delay.TotalSeconds);
                await Task.Delay(delay, ct);
            }
            catch (InternalServerErrorException ex)
            {
                LogFailure(ex, i, ref maxDelayMs, $"Внутренняя ошибка сервера. Попытка ({i}) не удалась. Повтор через {delayMs} мс.");
                delayMs = Backoff(delayMs, maxDelayMs);
                await Task.Delay(delayMs, ct);
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.BadGateway || ex.StatusCode == null)
            {
                LogFailure(ex, i, ref maxDelayMs, $"Ошибка сети. Попытка ({i}) не удалась. Повтор через {delayMs} мс.");
                delayMs = Backoff(delayMs, maxDelayMs);
                await Task.Delay(delayMs, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                LogFailure(ex, i, ref maxDelayMs, $"Неожиданное исключение. Попытка ({i}) не удалась. Повтор через {delayMs} мс.");
                delayMs = Backoff(delayMs, maxDelayMs);
                await Task.Delay(delayMs, ct);
            }
        }
    }

    private void LogFailure(Exception ex, int attempt, ref int maxDelayMs, string warning)
    {
        if (attempt % 10 == 0)
        {
            _log.Error(ex, "Длительное время не получается выполнить обработку подписок. Вероятно проблемы на стороне сервера или с интернетом. Ошибка:");
            maxDelayMs = Math.Min(maxDelayMs * 2, 300_000);
        }
        else
        {
            _log.Warning(ex, warning);
        }
    }

    private static int Backoff(int delayMs, int maxDelayMs) => (int)Math.Min(Math.Round(delayMs * 1.5), maxDelayMs);

    private async Task CreateAllSubscriptionsAsync(Dictionary<string, string> condition, CancellationToken ct)
    {
        _log.Information("Создание подписок...");
        foreach (var (type, version) in Events)
        {
            await CallWithTokenRetryAsync(() => api.Helix.EventSub.CreateEventSubSubscriptionAsync(
                type, version, condition,
                EventSubTransportMethod.Websocket,
                ws.SessionId,
                accessToken: cfg.UserToken), ct);

            _log.Information("Created subscription for {Type}", type);
        }
    }

    public async Task DeleteAllSubscriptionsAsync(CancellationToken ct)
    {
        string? cursor = null;
        do
        {
            _log.Information("Запрос существующих подписок...");
            var page = await CallWithTokenRetryAsync(
                () => api.Helix.EventSub.GetEventSubSubscriptionsAsync(after: cursor, clientId: cfg.ClientId, accessToken: cfg.UserToken), ct);

            var toDelete = page.Subscriptions
                .Where(s => Events.Any(e => e.Type == s.Type)
                            && s.Condition.TryGetValue("broadcaster_user_id", out var id) && id == channelId)
                .Select(s => (s.Id, s.Type))
                .ToList();

            if (toDelete.Count > 0)
                _log.Information("Удаление подписок...");

            foreach (var (subId, subType) in toDelete)
            {
                await CallWithTokenRetryAsync(() => api.Helix.EventSub.DeleteEventSubSubscriptionAsync(subId, cfg.ClientId, cfg.UserToken), ct);
                _log.Information("Deleted subscription {Id} (type: {Type})", subId, subType);
            }

            cursor = page.Pagination?.Cursor;
        } while (cursor is not null);
    }

    public async Task EnsureConnectedAsync(CancellationToken ct)
    {
        int delayMs = 3000;
        int maxDelayMs = 30_000;
        int i = 1;

        while (!ct.IsCancellationRequested && !await ws.ReconnectAsync())
        {
            i++;

            if (i % 10 == 0)
            {
                _log.Error("Длительное время не получается восстановить соединение. Вероятны проблемы на стороне сервера или с интернетом.");
                maxDelayMs = Math.Min(maxDelayMs * 2, 300_000);
            }
            else
            {
                _log.Warning("Попытка {Attempt} восстановить соединение не удалась. Повтор через {Delay}с.", i, delayMs / 1000.0);
            }

            await Task.Delay(delayMs, ct);
            delayMs = Backoff(delayMs, maxDelayMs);
        }

        if (!ct.IsCancellationRequested)
            _log.Information("Соединение восстановлено.");
    }
}
