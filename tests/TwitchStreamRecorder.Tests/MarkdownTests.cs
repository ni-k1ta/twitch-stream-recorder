using Telegram.Bot.Types;
using TwitchStreamRecorder.Core.Configuration;
using TwitchStreamRecorder.Core.Telegram;
using Stage = TwitchStreamRecorder.Core.Telegram.HeadlineTelegramMessageBuilder.SessionStage;

namespace TwitchStreamRecorder.Tests;

public class MarkdownTests
{
    private static string Slice(FormattedText f, SpanKind kind) =>
        f.Spans.Where(s => s.Kind == kind).Select(s => f.Text.Substring(s.Offset, s.Length)).Single();

    [Fact]
    public void Basic_inline_markup()
    {
        var f = TelegramMarkdown.Render("**bold** *it* _it2_ __b2__ ~~del~~ ||sp|| `c*o*de` <u>und</u>");

        Assert.Equal("bold it it2 b2 del sp c*o*de und", f.Text);
        Assert.Equal(["bold", "b2"], f.Spans.Where(s => s.Kind == SpanKind.Bold).Select(s => f.Text.Substring(s.Offset, s.Length)));
        Assert.Equal("del", Slice(f, SpanKind.Strikethrough));
        Assert.Equal("sp", Slice(f, SpanKind.Spoiler));
        Assert.Equal("c*o*de", Slice(f, SpanKind.Code));
        Assert.Equal("und", Slice(f, SpanKind.Underline));
        Assert.Equal(2, f.Spans.Count(s => s.Kind == SpanKind.Italic));
    }

    [Fact]
    public void Nested_link_with_bold_italic()
    {
        var f = TelegramMarkdown.Render("go **_[here](https://x.y/a_b?c=1)_** now");

        Assert.Equal("go here now", f.Text);
        var link = Assert.Single(f.Spans, s => s.Kind == SpanKind.Link);
        Assert.Equal("https://x.y/a_b?c=1", link.Value);
        Assert.All(f.Spans, s => Assert.Equal((3, 4), (s.Offset, s.Length)));
        Assert.Equal(3, f.Spans.Count);
    }

    [Fact]
    public void Quotes_and_expandable_quotes()
    {
        var f = TelegramMarkdown.Render("text\n> line 1\n> line 2\nafter\n<blockquote expandable>long\nstory</blockquote>");

        Assert.Equal("text\nline 1\nline 2\nafter\nlong\nstory", f.Text);
        Assert.Equal("line 1\nline 2", Slice(f, SpanKind.Blockquote));
        Assert.Equal("long\nstory", Slice(f, SpanKind.ExpandableBlockquote));
    }

    [Theory]
    [InlineData("a * b * c")]           // spaced asterisks are not markup
    [InlineData("snake_case_name")]     // intraword underscores are not italic
    [InlineData("5 ||| 6")]             // unpaired pipes
    [InlineData("<-- arrow -->")]       // not a tag
    [InlineData("[no link]")]
    [InlineData("**unclosed")]
    public void Text_without_markup_is_kept(string text)
    {
        var f = TelegramMarkdown.Render(text);
        Assert.Equal(text, f.Text);
        Assert.Empty(f.Spans);
    }

    [Fact]
    public void Escaped_values_are_literal()
    {
        const string nasty = "*Title* with [brackets](x) _under_ > quote `code` ||x|| <b>tag</b> \\ back";
        var f = TelegramMarkdown.Render("> " + TelegramMarkdown.Escape(nasty));

        Assert.Equal(nasty, f.Text);
        var quote = Assert.Single(f.Spans);
        Assert.Equal(SpanKind.Blockquote, quote.Kind);
    }

    [Fact]
    public void Custom_emoji()
    {
        var f = TelegramMarkdown.Render("hi ![👍](tg://emoji?id=5368324170671202286)");
        var e = Assert.Single(f.Spans);
        Assert.Equal(SpanKind.CustomEmoji, e.Kind);
        Assert.Equal("5368324170671202286", e.Value);
        Assert.Equal("👍", f.Text.Substring(e.Offset, e.Length));
    }

    [Fact]
    public void Offsets_are_utf16_code_units()
    {
        var f = TelegramMarkdown.Render("🎮 **Категории**");
        var bold = Assert.Single(f.Spans);
        Assert.Equal(3, bold.Offset);   // the emoji is a surrogate pair (2 units) + space
    }

    // ---- default templates == the hand-built post of the original recorder ----------------------

    public static TheoryData<int, string[], string[], string[]> Cases()
    {
        var data = new TheoryData<int, string[], string[], string[]>();
        string[][] links = [[], ["Twitch"], ["Twitch", "TG", "DA"]];
        foreach (var stage in new[] { 0, 1, 2, 3 })
        foreach (var l in links)
        {
            data.Add(stage, ["Title 1"], ["Just Chatting"], l);
            data.Add(stage, ["Playing Twitch Plays", "2nd *title* [x]", "snake_case"], ["Just Chatting", "Minecraft"], l);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Default_templates_render_exactly_the_original_post(int stageValue, string[] titles, string[] categories, string[] linkNames)
    {
        var stage = (Stage)stageValue;
        var links = linkNames.ToDictionary(n => n, n => $"https://example.com/{n.ToLowerInvariant()}");
        const string liveUrl = "https://www.twitch.tv/some_channel";
        var date = new DateTime(2025, 6, 14);

        var legacyInfo = new LegacyHeadlineBuilder.StreamInfo { Date = date };
        legacyInfo.Titles.AddRange(titles);
        legacyInfo.Categories.AddRange(categories);
        var (oldText, oldEntities) = new LegacyHeadlineBuilder(links, liveUrl).Build(legacyInfo, (LegacyHeadlineBuilder.SessionStage)stageValue);

        var info = new HeadlineTelegramMessageBuilder.StreamInfo { Date = date };
        info.Titles.AddRange(titles);
        info.Categories.AddRange(categories);
        var (newText, newEntities) = new HeadlineTelegramMessageBuilder(links, liveUrl, new TelegramPostTemplates(), "some_channel").Build(info, stage);

        // The old builder used AppendLine, i.e. "\r\n" on Windows; templates always produce "\n".
        Assert.Equal(oldText.Replace("\r\n", "\n").Trim(), newText);
        Assert.Equal(Normalize(oldText, oldEntities), Normalize(newText, newEntities));
    }

    /// <summary>Entities as (type, offset without '\r', covered text, url).</summary>
    private static IEnumerable<string> Normalize(string text, MessageEntity[] entities) =>
        entities.Select(e =>
        {
            int cr = text[..e.Offset].Count(c => c == '\r');
            var covered = text.Substring(e.Offset, e.Length).Replace("\r", "");
            return $"{e.Type}:{e.Offset - cr}:{covered}:{e.Url}";
        }).Order(StringComparer.Ordinal);

    [Fact]
    public void Custom_template_is_used_with_placeholders()
    {
        var templates = new TelegramPostTemplates { Live = "🔴 **{title}** – {category}\n[Смотреть]({link}) • {channel} • {date}\n{links}" };
        var info = new HeadlineTelegramMessageBuilder.StreamInfo { Date = new DateTime(2026, 12, 1) };
        info.Titles.AddRange(["old", "new_title *1*"]);
        info.Categories.Add("Games");

        var (text, entities) = new HeadlineTelegramMessageBuilder(new Dictionary<string, string> { ["TG"] = "https://t.me/x" },
            "https://twitch.tv/ch", templates, "ch").Build(info, Stage.Live);

        Assert.Equal("🔴 new_title *1* – Games\nСмотреть • ch • 01.12.2026\nTG", text);
        Assert.Contains(entities, e => e.Url == "https://twitch.tv/ch" && text.Substring(e.Offset, e.Length) == "Смотреть");
        Assert.Contains(entities, e => e.Url == "https://t.me/x" && text.Substring(e.Offset, e.Length) == "TG");
        Assert.Contains(entities, e => text.Substring(e.Offset, e.Length) == "new_title *1*");

        // other stages still use the defaults
        var (ended, _) = new HeadlineTelegramMessageBuilder(new Dictionary<string, string>(), "u", templates, "ch").Build(info, Stage.LiveEnded);
        Assert.StartsWith("✨New stream✨ (Запись 1080p", ended);
    }
}
