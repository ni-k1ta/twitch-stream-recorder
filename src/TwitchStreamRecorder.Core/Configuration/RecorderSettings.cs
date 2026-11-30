using System.Text.Json.Serialization;

namespace TwitchStreamRecorder.Core.Configuration;

/// <summary>
/// All recorder settings. Stored as a flat JSON object; the property names of the
/// original <c>recorder.json</c> are kept, so old configs load without changes.
/// </summary>
public sealed class RecorderSettings
{
    // ---- Twitch ---------------------------------------------------------------
    public string ClientId { get; set; } = string.Empty;
    /// <summary>Optional for public clients (device code sign-in); required for confidential ones.</summary>
    public string ClientSecret { get; set; } = string.Empty;
    public string UserToken { get; set; } = string.Empty;
    public string RefreshToken { get; set; } = string.Empty;
    public string ChannelLogin { get; set; } = string.Empty;

    // ---- Telegram -------------------------------------------------------------
    /// <summary>Publish to Telegram. <c>null</c> (old configs) = enabled when a bot token is set.</summary>
    public bool? TelegramEnabled { get; set; }
    public string TelegramBotToken { get; set; } = string.Empty;
    /// <summary>Telegram MTProto application credentials (https://my.telegram.org/apps), used to upload videos up to 2 GB.</summary>
    public int TelegramApiId { get; set; }
    public string TelegramApiHash { get; set; } = string.Empty;
    public string TelegramChannelId { get; set; } = string.Empty;
    /// <summary>Discussion group linked to the channel (720p uploads go there as comments).</summary>
    public string TelegramChannelChatId { get; set; } = string.Empty;
    /// <summary>Chat that receives error logs from the bot; 0 = disabled.</summary>
    public long TelegramLogChatId { get; set; }
    /// <summary>Links appended to channel posts, in display order. The "Twitch" entry is also used for the "live" headline link.</summary>
    public Dictionary<string, string> SocialLinks { get; set; } = [];
    /// <summary>Optional video attached to the "stream started" post. Empty = Twitch stream thumbnail.</summary>
    public string TelegramPreviewVideo { get; set; } = string.Empty;
    /// <summary>Also encode a 720p copy and post it to the discussion group.</summary>
    public bool Upload720p { get; set; } = true;

    // ---- Recording ------------------------------------------------------------
    /// <summary>Where sessions are stored. Empty = default for the host (next to the executable for the CLI).</summary>
    public string OutputDirectory { get; set; } = string.Empty;
    /// <summary>Streamlink stream selector, in order of preference.</summary>
    public string StreamQuality { get; set; } = "1080p,best,720p";
    /// <summary>auto | hevc_qsv | hevc_nvenc | hevc_amf | libx265 | libx264 | copy. auto = hevc_qsv on Windows, libx264 elsewhere.</summary>
    public string VideoEncoder { get; set; } = "auto";
    public int SegmentMinutes { get; set; } = 60;

    // ---- Storage --------------------------------------------------------------
    public double BufferRetentionDays { get; set; } = 5;
    /// <summary>0 = keep recordings forever.</summary>
    public double ResultRetentionDays { get; set; } = 10;
    public double Result720RetentionHours { get; set; } = 10;
    public double LogRetentionDays { get; set; } = 10;
    public double MinFreeSpaceGb { get; set; } = 5;

    // ---- Tools ----------------------------------------------------------------
    /// <summary>Optional explicit paths; otherwise found in PATH / default install locations.</summary>
    public string FfmpegPath { get; set; } = string.Empty;
    public string StreamlinkPath { get; set; } = string.Empty;
    public bool AutoInstallTools { get; set; } = true;
    public bool AutoUpdateTools { get; set; } = true;

    [JsonIgnore]
    public bool IsTelegramEnabled => TelegramEnabled ?? !string.IsNullOrWhiteSpace(TelegramBotToken);

    [JsonIgnore]
    public bool HasTwitchAuth => !string.IsNullOrWhiteSpace(RefreshToken) || !string.IsNullOrWhiteSpace(UserToken);

    /// <summary>Returns human-readable problems; empty when the recorder can start.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        static bool Empty(string s) => string.IsNullOrWhiteSpace(s);

        if (Empty(ClientId)) errors.Add("Twitch Client ID is not set.");
        if (Empty(ChannelLogin)) errors.Add("Twitch channel login is not set.");
        if (!HasTwitchAuth) errors.Add("Twitch is not signed in (no user token).");

        if (IsTelegramEnabled)
        {
            if (Empty(TelegramBotToken)) errors.Add("Telegram bot token is not set.");
            if (TelegramApiId <= 0) errors.Add("Telegram API ID is not set.");
            if (Empty(TelegramApiHash)) errors.Add("Telegram API hash is not set.");
            if (Empty(TelegramChannelId)) errors.Add("Telegram channel is not set.");
            if (Upload720p && Empty(TelegramChannelChatId)) errors.Add("Telegram discussion group is not set (needed for 720p uploads).");
        }

        if (SegmentMinutes is < 1 or > 24 * 60) errors.Add("Segment length must be between 1 and 1440 minutes.");
        if (Empty(StreamQuality)) errors.Add("Stream quality is not set.");

        return errors;
    }

    public RecorderSettings Clone()
    {
        var copy = (RecorderSettings)MemberwiseClone();
        copy.SocialLinks = new Dictionary<string, string>(SocialLinks);
        return copy;
    }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(RecorderSettings))]
internal partial class SettingsJsonContext : JsonSerializerContext;
