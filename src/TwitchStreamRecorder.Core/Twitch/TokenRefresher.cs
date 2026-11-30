using System.Text.Json;
using Serilog;
using TwitchLib.Api;
using TwitchStreamRecorder.Core.Configuration;

namespace TwitchStreamRecorder.Core.Twitch;

/// <summary>
/// Keeps the Twitch user access token fresh: refreshes it shortly before expiry and persists the
/// new tokens through <paramref name="persistTokens"/>. The client secret is only sent when set
/// (public clients that signed in with the device code flow don't have one).
/// </summary>
internal sealed class TokenRefresher(RecorderSettings cfg, TwitchAPI api, HttpClient http, Action persistTokens, ILogger logger)
{
    private const string TokenUrl = "https://id.twitch.tv/oauth2/token";
    private const string ValidateUrl = "https://id.twitch.tv/oauth2/validate";

    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly ILogger _log = logger.ForContext("Source", "TokenRefresher");

    public DateTime ExpiresUtc { get; private set; } = DateTime.UtcNow;

    public event Action<DateTime>? TokenUpdated;

    public async Task RefreshAccessTokenAsync(CancellationToken ct = default)
    {
        await _refreshLock.WaitAsync(ct);

        try
        {
            if (string.IsNullOrWhiteSpace(cfg.RefreshToken))
            {
                await ValidateCurrentTokenAsync(ct);
                return;
            }

            _log.Information("Обновление user токена...");

            var values = new List<KeyValuePair<string, string>>
            {
                new("client_id", cfg.ClientId),
                new("grant_type", "refresh_token"),
                new("refresh_token", cfg.RefreshToken)
            };
            if (!string.IsNullOrWhiteSpace(cfg.ClientSecret))
                values.Add(new("client_secret", cfg.ClientSecret));

            using var resp = await http.PostAsync(TokenUrl, new FormUrlEncodedContent(values), ct);
            var body = await resp.Content.ReadAsStringAsync(ct);

            if (!resp.IsSuccessStatusCode)
                throw new HttpRequestException($"{(int)resp.StatusCode} {resp.ReasonPhrase}: {body}", null, resp.StatusCode);

            using var json = JsonDocument.Parse(body);
            cfg.UserToken = json.RootElement.GetProperty("access_token").GetString()!;
            if (json.RootElement.TryGetProperty("refresh_token", out var rt) && rt.GetString() is { Length: > 0 } refresh)
                cfg.RefreshToken = refresh;
            ExpiresUtc = DateTime.UtcNow.AddSeconds(json.RootElement.GetProperty("expires_in").GetInt32());

            api.Settings.AccessToken = cfg.UserToken;

            _log.Information("Токен обновлён -> действителен до {Expires}", ExpiresUtc.ToLocalTime());

            persistTokens();
            TokenUpdated?.Invoke(ExpiresUtc);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _log.Warning(ex, "Не удалось обновить токен. Повтор через 3м. Ошибка:");
            ExpiresUtc = DateTime.UtcNow.AddMinutes(3);
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <summary>Without a refresh token the access token is used as is; ask Twitch how long it stays valid.</summary>
    private async Task ValidateCurrentTokenAsync(CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, ValidateUrl);
        req.Headers.Authorization = new("OAuth", cfg.UserToken);

        using var resp = await http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            _log.Error("User токен недействителен, а refresh токена нет. Войдите в Twitch заново в настройках.");
            ExpiresUtc = DateTime.UtcNow.AddMinutes(30);
            return;
        }

        using var json = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        ExpiresUtc = DateTime.UtcNow.AddSeconds(json.RootElement.GetProperty("expires_in").GetInt32());
        api.Settings.AccessToken = cfg.UserToken;

        _log.Warning("Refresh токен не задан: user токен будет действителен до {Expires}, затем потребуется войти заново.", ExpiresUtc.ToLocalTime());
        TokenUpdated?.Invoke(ExpiresUtc);
    }

    public async Task RefreshLoopAsync(CancellationToken ct)
    {
        _log.Debug("Token refresh loop started.");

        while (!ct.IsCancellationRequested)
        {
            var delay = ExpiresUtc - DateTime.UtcNow - TimeSpan.FromMinutes(2);
            if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;

            try
            {
                await Task.Delay(delay, ct);
                await RefreshAccessTokenAsync(ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _log.Warning(ex, "Refresh loop error. Retrying in 1m. Ошибка:");
                try { await Task.Delay(TimeSpan.FromMinutes(1), ct); } catch (OperationCanceledException) { break; }
            }
        }

        _log.Debug("Token refresh loop stopped.");
    }
}
