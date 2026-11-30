using System.Text.Json;

namespace TwitchStreamRecorder.Core.Twitch;

public sealed record DeviceCode(string Code, string UserCode, Uri VerificationUri, TimeSpan ExpiresIn, TimeSpan Interval);

public sealed record TwitchTokens(string AccessToken, string RefreshToken, TimeSpan ExpiresIn);

/// <summary>
/// Twitch "Device Code Grant Flow": the user opens a Twitch page, confirms a short code, and the app
/// receives user + refresh tokens. Works for public clients (no secret) as well as confidential ones.
/// The application must have the "Device" grant enabled in the Twitch developer console.
/// </summary>
public sealed class TwitchDeviceAuth(HttpClient http)
{
    private const string DeviceUrl = "https://id.twitch.tv/oauth2/device";
    private const string TokenUrl = "https://id.twitch.tv/oauth2/token";

    /// <summary>No scopes are needed: EventSub stream.online/offline/channel.update and playback work with a plain user token.</summary>
    public const string Scopes = "";

    public async Task<DeviceCode> StartAsync(string clientId, CancellationToken ct)
    {
        using var resp = await http.PostAsync(DeviceUrl, new FormUrlEncodedContent(
        [
            new("client_id", clientId),
            new("scopes", Scopes)
        ]), ct);

        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Twitch отклонил запрос ({(int)resp.StatusCode}): {ErrorMessage(body)}");

        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        return new DeviceCode(
            root.GetProperty("device_code").GetString()!,
            root.GetProperty("user_code").GetString()!,
            new Uri(root.GetProperty("verification_uri").GetString()!),
            TimeSpan.FromSeconds(root.GetProperty("expires_in").GetInt32()),
            TimeSpan.FromSeconds(Math.Max(1, root.GetProperty("interval").GetInt32())));
    }

    /// <summary>Polls until the user confirms the code (or it expires / <paramref name="ct"/> is cancelled).</summary>
    public async Task<TwitchTokens> WaitForTokensAsync(string clientId, DeviceCode code, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + code.ExpiresIn;
        var interval = code.Interval;

        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(interval, ct);

            using var resp = await http.PostAsync(TokenUrl, new FormUrlEncodedContent(
            [
                new("client_id", clientId),
                new("scopes", Scopes),
                new("device_code", code.Code),
                new("grant_type", "urn:ietf:params:oauth:grant-type:device_code")
            ]), ct);

            var body = await resp.Content.ReadAsStringAsync(ct);

            if (resp.IsSuccessStatusCode)
            {
                using var json = JsonDocument.Parse(body);
                var root = json.RootElement;
                return new TwitchTokens(
                    root.GetProperty("access_token").GetString()!,
                    root.TryGetProperty("refresh_token", out var r) ? r.GetString() ?? "" : "",
                    TimeSpan.FromSeconds(root.GetProperty("expires_in").GetInt32()));
            }

            var message = ErrorMessage(body);
            if (message.Contains("authorization_pending", StringComparison.OrdinalIgnoreCase))
                continue;
            if (message.Contains("slow_down", StringComparison.OrdinalIgnoreCase))
            {
                interval += TimeSpan.FromSeconds(5);
                continue;
            }

            throw new InvalidOperationException($"Вход в Twitch не выполнен: {message}");
        }

        throw new TimeoutException("Код подтверждения Twitch истёк. Попробуйте ещё раз.");
    }

    private static string ErrorMessage(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.TryGetProperty("message", out var m)) return m.GetString() ?? body;
        }
        catch (JsonException) { }
        return body;
    }
}
