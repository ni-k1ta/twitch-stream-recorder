using System.Text;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace TwitchStreamRecorder.Core.Telegram;

/// <summary>Builds the channel's headline post for each stage of a stream session.</summary>
internal sealed class HeadlineTelegramMessageBuilder(IReadOnlyDictionary<string, string> socialLinks, string liveUrl)
{
    public sealed class StreamInfo
    {
        public List<string> Titles { get; } = [];
        public List<string> Categories { get; } = [];
        public DateTime Date { get; set; }
    }

    public enum SessionStage
    {
        Live,
        LiveEnded,
        Vod1080Uploaded,
        Final
    }

    private readonly IReadOnlyDictionary<string, string> _socialLinks = new Dictionary<string, string>(socialLinks);

    public (string Text, MessageEntity[] Entities) Build(StreamInfo info, SessionStage stage)
    {
        ArgumentNullException.ThrowIfNull(info);

        var sb = new StringBuilder();

        switch (stage)
        {
            case SessionStage.Live:
                sb.AppendLine("✨ТЫК --> New stream is live now <-- ТЫК✨");
                break;
            case SessionStage.LiveEnded:
                sb.AppendLine("✨New stream✨ (Запись 1080p будет в течение +- пары часов, 720p - чуть позже в комментах)");
                break;
            case SessionStage.Vod1080Uploaded or SessionStage.Final:
                sb.AppendLine("✨New stream✨");
                break;
        }

        sb.AppendLine();
        sb.AppendLine("💬 Тайтлы");
        foreach (var t in info.Titles) sb.AppendLine($"• {t}");
        sb.AppendLine();
        sb.AppendLine("🎮 Категории");
        foreach (var c in info.Categories) sb.AppendLine($"• {c}");
        sb.AppendLine();

        if (stage is SessionStage.LiveEnded or SessionStage.Vod1080Uploaded or SessionStage.Final)
        {
            sb.AppendLine("👉 Начало - will be updated ✍");
            sb.AppendLine();
        }

        switch (stage)
        {
            case SessionStage.Vod1080Uploaded:
                sb.AppendLine($"({info.Date:dd.MM.yyyy}) ||| 720p скоро будет в комментах");
                break;
            case SessionStage.Final:
                sb.AppendLine($"({info.Date:dd.MM.yyyy}) ||| 720p в комментах");
                break;
            default:
                sb.AppendLine($"({info.Date:dd.MM.yyyy})");
                break;
        }

        if (_socialLinks.Count > 0)
            sb.AppendLine(string.Join(" ⬩ ", _socialLinks.Keys));

        var text = sb.ToString();

        // --- Entities ---------------------------------------------------
        var entities = new List<MessageEntity>();
        void Add(MessageEntityType type, string token, string? url = null)
        {
            var idx = text.IndexOf(token, StringComparison.Ordinal);
            if (idx < 0) return;
            entities.Add(new MessageEntity { Type = type, Offset = idx, Length = token.Length, Url = url });
        }

        Add(MessageEntityType.Bold, "Тайтлы");
        Add(MessageEntityType.Bold, "Категории");
        Add(MessageEntityType.Italic, $"({info.Date:dd.MM.yyyy})");

        if (stage is SessionStage.Live)
        {
            Add(MessageEntityType.Bold, "New stream is live now");
            Add(MessageEntityType.Italic, "New stream is live now");
            if (!string.IsNullOrWhiteSpace(liveUrl))
                Add(MessageEntityType.TextLink, "New stream is live now", liveUrl);

            Add(MessageEntityType.Blockquote, $"({info.Date:dd.MM.yyyy})");
        }
        else
        {
            Add(MessageEntityType.Bold, "New stream");
            Add(MessageEntityType.Italic, "New stream");

            if (stage is SessionStage.LiveEnded)
                Add(MessageEntityType.Blockquote, $"({info.Date:dd.MM.yyyy})");

            if (stage is SessionStage.Vod1080Uploaded)
            {
                Add(MessageEntityType.Italic, "720p скоро будет в комментах");
                Add(MessageEntityType.Blockquote, $"({info.Date:dd.MM.yyyy}) ||| 720p скоро будет в комментах");
            }

            if (stage is SessionStage.Final)
            {
                Add(MessageEntityType.Italic, "720p в комментах");
                Add(MessageEntityType.Blockquote, $"({info.Date:dd.MM.yyyy}) ||| 720p в комментах");
            }
        }

        // Links to social networks, matched by their (last) occurrence in the footer line.
        foreach (var kv in _socialLinks)
        {
            var idx = text.LastIndexOf(kv.Key, StringComparison.Ordinal);
            if (idx >= 0)
                entities.Add(new MessageEntity { Type = MessageEntityType.TextLink, Offset = idx, Length = kv.Key.Length, Url = kv.Value });
        }

        entities.Sort((a, b) => a.Offset.CompareTo(b.Offset));

        return (text, entities.ToArray());
    }
}
