using Telegram.Bot.Types.Enums;
using TwitchStreamRecorder.Core.Telegram;
using Stage = TwitchStreamRecorder.Core.Telegram.HeadlineTelegramMessageBuilder.SessionStage;

namespace TwitchStreamRecorder.Tests;

public class HeadlineTests
{
    private static HeadlineTelegramMessageBuilder.StreamInfo Info(params string[] titles)
    {
        var info = new HeadlineTelegramMessageBuilder.StreamInfo { Date = new DateTime(2025, 6, 14) };
        info.Titles.AddRange(titles);
        info.Categories.Add("Just Chatting");
        return info;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Entities_point_inside_text_and_are_sorted(int stageValue)
    {
        var stage = (Stage)stageValue;
        var builder = new HeadlineTelegramMessageBuilder(new Dictionary<string, string> { ["Twitch"] = "https://twitch.tv/x", ["TG"] = "https://t.me/x" }, "https://twitch.tv/x");
        var (text, entities) = builder.Build(Info("Title 1"), stage);

        Assert.NotEmpty(entities);
        Assert.All(entities, e => Assert.InRange(e.Offset + e.Length, 1, text.Length));
        Assert.Equal(entities.Select(e => e.Offset).Order(), entities.Select(e => e.Offset));
        Assert.Contains("14.06.2025", text);
    }

    [Fact]
    public void Social_link_entity_is_on_footer_even_if_title_contains_the_name()
    {
        var builder = new HeadlineTelegramMessageBuilder(new Dictionary<string, string> { ["Twitch"] = "https://twitch.tv/x" }, "https://twitch.tv/x");
        var (text, entities) = builder.Build(Info("Playing Twitch Plays"), Stage.Final);

        var link = Assert.Single(entities, e => e.Type == MessageEntityType.TextLink && e.Url == "https://twitch.tv/x");
        Assert.Equal(text.LastIndexOf("Twitch", StringComparison.Ordinal), link.Offset);
    }

    [Fact]
    public void Live_headline_links_to_live_url()
    {
        var builder = new HeadlineTelegramMessageBuilder(new Dictionary<string, string>(), "https://twitch.tv/chan");
        var (text, entities) = builder.Build(Info("t"), Stage.Live);

        var link = Assert.Single(entities, e => e.Type == MessageEntityType.TextLink);
        Assert.Equal("https://twitch.tv/chan", link.Url);
        Assert.Equal("New stream is live now", text.Substring(link.Offset, link.Length));
        Assert.DoesNotContain(" ⬩ ", text); // no footer without links
    }
}
