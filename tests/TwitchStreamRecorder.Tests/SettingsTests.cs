using TwitchStreamRecorder.Core.Configuration;

namespace TwitchStreamRecorder.Tests;

public class SettingsTests
{
    [Fact]
    public void Loads_legacy_recorder_json_with_comments()
    {
        using var dir = new TempDir();
        var path = dir.Combine("recorder.json");
        // Format of the original console recorder (v1): only these fields, comments allowed.
        File.WriteAllText(path, """
            {
              "ClientId": "cid",
              "ClientSecret": "secret",
              "UserToken": "user",       // access token
              "RefreshToken": "refresh",
              "ChannelLogin": "somechannel",
              "TelegramChannelId": "@chan",
              "TelegramChannelChatId": "@chan_chat",
              "TelegramBotToken": "1:abc",
              "TelegramApiId": 123,
              "TelegramApiHash": "hash",
            }
            """);

        var s = new SettingsStore(path).Load();

        Assert.Equal("cid", s.ClientId);
        Assert.Equal("somechannel", s.ChannelLogin);
        Assert.Null(s.TelegramEnabled);
        Assert.True(s.IsTelegramEnabled);          // inferred from the bot token
        Assert.Equal("auto", s.VideoEncoder);      // new settings get defaults
        Assert.Equal(60, s.SegmentMinutes);
        Assert.Equal("1080p,best,720p", s.StreamQuality);
        Assert.Empty(s.Validate());
    }

    [Fact]
    public void Telegram_disabled_without_bot_token()
    {
        var s = new RecorderSettings { ClientId = "c", ChannelLogin = "x", UserToken = "t" };
        Assert.False(s.IsTelegramEnabled);
        Assert.Empty(s.Validate());
    }

    [Fact]
    public void Validate_reports_missing_values()
    {
        var problems = new RecorderSettings { TelegramEnabled = true }.Validate();

        Assert.Contains(problems, p => p.Contains("Client ID"));
        Assert.Contains(problems, p => p.Contains("channel login"));
        Assert.Contains(problems, p => p.Contains("signed in"));
        Assert.Contains(problems, p => p.Contains("bot token"));
        Assert.Contains(problems, p => p.Contains("API ID"));
    }

    [Fact]
    public void Save_and_load_roundtrip_keeps_order_of_social_links()
    {
        using var dir = new TempDir();
        var store = new SettingsStore(dir.Combine("sub", "settings.json"));
        var s = new RecorderSettings
        {
            ClientId = "c",
            SocialLinks = new() { ["Twitch"] = "https://t", ["TG"] = "https://g", ["DA"] = "https://d" },
            ResultRetentionDays = 0
        };

        store.Save(s);
        store.Save(s); // second save goes through File.Replace
        var loaded = store.Load();

        Assert.Equal(["Twitch", "TG", "DA"], loaded.SocialLinks.Keys);
        Assert.Equal(0, loaded.ResultRetentionDays);
        Assert.False(File.Exists(store.FilePath + ".tmp"));
    }

    [Fact]
    public void Missing_file_gives_defaults()
    {
        using var dir = new TempDir();
        var s = new SettingsStore(dir.Combine("none.json")).Load();
        Assert.Equal(string.Empty, s.ClientId);
    }

    [Fact]
    public void Console_paths_live_next_to_config()
    {
        using var dir = new TempDir();
        var cfg = dir.Combine("recorder.json");
        var paths = HostPaths.ForConsole(cfg);

        Assert.Equal(dir.Path, paths.DataDirectory);
        Assert.Equal(dir.Path, paths.LogDirectory);
        Assert.Equal(dir.Path, paths.ResolveOutputDirectory(new RecorderSettings()));
        Assert.Equal(dir.Combine("rec"), paths.ResolveOutputDirectory(new RecorderSettings { OutputDirectory = dir.Combine("rec") }));
    }
}

public class ExampleConfigTests
{
    [Fact]
    public void Example_config_in_repository_is_valid_json_with_defaults()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "recorder.example.json")))
            dir = dir.Parent;
        Assert.NotNull(dir);

        var s = new SettingsStore(Path.Combine(dir!.FullName, "recorder.example.json")).Load();

        Assert.Equal("auto", s.VideoEncoder);
        Assert.Equal(60, s.SegmentMinutes);
        Assert.True(s.IsTelegramEnabled);
        Assert.Equal(["Twitch", "TG"], s.SocialLinks.Keys);
    }
}
