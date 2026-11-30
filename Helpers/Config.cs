using System.Text.Json.Serialization;

namespace TwitchStreamsRecorder
{
    public class Config
    {
        public string ClientId { get; set; } = string.Empty;
        public string ClientSecret { get; set; } = string.Empty;
        public string UserToken { get; set; } = string.Empty;
        public string RefreshToken { get; set; } = string.Empty;
        public string ChannelLogin { get; set; } = string.Empty;
        public string TelegramChannelId { get; set; } = string.Empty;
        public string TelegramChannelChatId { get; set; } = string.Empty;
        public string TelegramBotToken { get; set; } = string.Empty;

        // Telegram MTProto application credentials (https://my.telegram.org/apps), required for uploading large videos.
        public int TelegramApiId { get; set; }
        public string TelegramApiHash { get; set; } = string.Empty;

        // Chat that receives error logs from the bot; 0 = do not send logs to Telegram.
        public long TelegramLogChatId { get; set; }

        // Links appended to channel posts, in display order: { "Twitch": "https://www.twitch.tv/<login>", ... }.
        // The "Twitch" link is also used for the "stream is live" headline; defaults to twitch.tv/<ChannelLogin>.
        public Dictionary<string, string> SocialLinks { get; set; } = [];

        [JsonIgnore] public string? OutputDir { get; set; }

        public void Validate()
        {
            static string Req(string n) => $"Обязательное поле «{n}» не заполнено.";
            if (string.IsNullOrWhiteSpace(ClientId)) throw new InvalidOperationException(Req(nameof(ClientId)));
            if (string.IsNullOrWhiteSpace(ClientSecret)) throw new InvalidOperationException(Req(nameof(ClientSecret)));
            if (string.IsNullOrWhiteSpace(ChannelLogin)) throw new InvalidOperationException(Req(nameof(ChannelLogin)));
            if (string.IsNullOrWhiteSpace(TelegramBotToken)) throw new InvalidOperationException(Req(nameof(TelegramBotToken)));
            if (TelegramApiId <= 0) throw new InvalidOperationException(Req(nameof(TelegramApiId)));
            if (string.IsNullOrWhiteSpace(TelegramApiHash)) throw new InvalidOperationException(Req(nameof(TelegramApiHash)));
        }
    }

    [JsonSerializable(typeof(Config))]
    internal partial class ConfigJsonContext : JsonSerializerContext { }
}