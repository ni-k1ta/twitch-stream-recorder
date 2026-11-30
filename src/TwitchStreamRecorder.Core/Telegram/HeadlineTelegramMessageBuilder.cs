using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using TwitchStreamRecorder.Core.Configuration;

namespace TwitchStreamRecorder.Core.Telegram;

/// <summary>
/// Builds the channel's headline post for each stage of a stream session from Markdown templates
/// (see <see cref="TelegramMarkdown"/> and <see cref="HeadlineTemplates"/>).
/// </summary>
internal sealed class HeadlineTelegramMessageBuilder(IReadOnlyDictionary<string, string> socialLinks, string liveUrl,
                                                     TelegramPostTemplates? templates = null, string channel = "")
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
    private readonly TelegramPostTemplates _templates = templates ?? new TelegramPostTemplates();

    public (string Text, MessageEntity[] Entities) Build(StreamInfo info, SessionStage stage)
    {
        ArgumentNullException.ThrowIfNull(info);

        var template = HeadlineTemplates.For(_templates, stage);
        var values = new HeadlineValues(info.Titles, info.Categories, info.Date, liveUrl, _socialLinks, channel);
        return ToTelegram(HeadlineTemplates.Render(template, values));
    }

    internal static (string Text, MessageEntity[] Entities) ToTelegram(FormattedText formatted)
    {
        var entities = formatted.Spans.Select(s => new MessageEntity
        {
            Type = s.Kind switch
            {
                SpanKind.Bold => MessageEntityType.Bold,
                SpanKind.Italic => MessageEntityType.Italic,
                SpanKind.Underline => MessageEntityType.Underline,
                SpanKind.Strikethrough => MessageEntityType.Strikethrough,
                SpanKind.Spoiler => MessageEntityType.Spoiler,
                SpanKind.Code => MessageEntityType.Code,
                SpanKind.Link => MessageEntityType.TextLink,
                SpanKind.Blockquote => MessageEntityType.Blockquote,
                SpanKind.ExpandableBlockquote => MessageEntityType.ExpandableBlockquote,
                SpanKind.CustomEmoji => MessageEntityType.CustomEmoji,
                _ => MessageEntityType.Bold
            },
            Offset = s.Offset,
            Length = s.Length,
            Url = s.Kind == SpanKind.Link ? s.Value : null,
            CustomEmojiId = s.Kind == SpanKind.CustomEmoji ? s.Value : null
        }).ToArray();

        return (formatted.Text, entities);
    }
}

/// <summary>Values available to headline templates.</summary>
public sealed record HeadlineValues(
    IReadOnlyList<string> Titles,
    IReadOnlyList<string> Categories,
    DateTime Date,
    string LiveUrl,
    IReadOnlyDictionary<string, string> SocialLinks,
    string Channel);

/// <summary>Default templates and placeholder substitution of the headline post.</summary>
public static class HeadlineTemplates
{
    /// <summary>Placeholders with descriptions, for the settings UI.</summary>
    public static IReadOnlyList<(string Name, string Description)> Placeholders { get; } =
    [
        ("{titles}", "все названия стрима, по одному в строке с «• »"),
        ("{categories}", "все категории, по одной в строке с «• »"),
        ("{title}", "текущее (последнее) название"),
        ("{category}", "текущая категория"),
        ("{date}", "дата стрима, ДД.ММ.ГГГГ"),
        ("{link}", "ссылка на стрим (ссылка «Twitch» из списка или twitch.tv/канал)"),
        ("{links}", "ссылки под постом через « ⬩ »"),
        ("{channel}", "логин канала"),
    ];

    // The texts of the original recorder; rendered output is identical to its hand-built messages.
    public const string DefaultLive = """
        ✨ТЫК --> **_[New stream is live now]({link})_** <-- ТЫК✨

        💬 **Тайтлы**
        {titles}

        🎮 **Категории**
        {categories}

        > _({date})_
        {links}
        """;

    public const string DefaultEnded = """
        ✨**_New stream_**✨ (Запись 1080p будет в течение +- пары часов, 720p - чуть позже в комментах)

        💬 **Тайтлы**
        {titles}

        🎮 **Категории**
        {categories}

        👉 Начало - will be updated ✍

        > _({date})_
        {links}
        """;

    public const string DefaultUploaded = """
        ✨**_New stream_**✨

        💬 **Тайтлы**
        {titles}

        🎮 **Категории**
        {categories}

        👉 Начало - will be updated ✍

        > _({date})_ ||| _720p скоро будет в комментах_
        {links}
        """;

    public const string DefaultFinal = """
        ✨**_New stream_**✨

        💬 **Тайтлы**
        {titles}

        🎮 **Категории**
        {categories}

        👉 Начало - will be updated ✍

        > _({date})_ ||| _720p в комментах_
        {links}
        """;

    internal static string For(TelegramPostTemplates t, HeadlineTelegramMessageBuilder.SessionStage stage) => stage switch
    {
        HeadlineTelegramMessageBuilder.SessionStage.Live => Or(t.Live, DefaultLive),
        HeadlineTelegramMessageBuilder.SessionStage.LiveEnded => Or(t.Ended, DefaultEnded),
        HeadlineTelegramMessageBuilder.SessionStage.Vod1080Uploaded => Or(t.Uploaded, DefaultUploaded),
        _ => Or(t.Final, DefaultFinal)
    };

    private static string Or(string? custom, string fallback) => string.IsNullOrWhiteSpace(custom) ? fallback : custom;

    /// <summary>Substitutes the placeholders (values are escaped, so they are shown literally) and renders the Markdown.</summary>
    public static FormattedText Render(string template, HeadlineValues v)
    {
        static string List(IEnumerable<string> items) => string.Join("\n", items.Select(x => "• " + TelegramMarkdown.Escape(x)));

        var links = string.Join(" ⬩ ", v.SocialLinks.Select(kv => $"[{TelegramMarkdown.Escape(kv.Key)}]({TelegramMarkdown.Escape(kv.Value)})"));

        var text = template.Replace("\r\n", "\n")
            .Replace("{titles}", List(v.Titles))
            .Replace("{categories}", List(v.Categories))
            .Replace("{title}", TelegramMarkdown.Escape(v.Titles.LastOrDefault()))
            .Replace("{category}", TelegramMarkdown.Escape(v.Categories.LastOrDefault()))
            .Replace("{date}", TelegramMarkdown.Escape(v.Date.ToString("dd.MM.yyyy")))
            .Replace("{link}", TelegramMarkdown.Escape(v.LiveUrl))
            .Replace("{links}", links)
            .Replace("{channel}", TelegramMarkdown.Escape(v.Channel));

        return TelegramMarkdown.Render(text);
    }

    /// <summary>Sample values for previews.</summary>
    public static HeadlineValues Sample(IReadOnlyDictionary<string, string> links, string channel) => new(
        ["Первое название стрима", "Второе название"], ["Just Chatting", "Minecraft"], DateTime.Today,
        links.TryGetValue("Twitch", out var tw) ? tw : $"https://www.twitch.tv/{(channel.Length > 0 ? channel : "channel")}",
        links, channel);
}
