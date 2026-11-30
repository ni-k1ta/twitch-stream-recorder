using Serilog;
using Serilog.Core;
using Serilog.Events;
using Telegram.Bot;

namespace TwitchStreamRecorder.Core.Logging;

public static class LoggingSetup
{
    public const string Template = "{Level:u3}: |{Source}| [{Timestamp:dd-MM-yyyy HH:mm:ss}] ({Channel}) {Message:lj}{NewLine}{Exception}";

    /// <summary>
    /// Builds the recorder logger: daily rolling file per channel, optional console (headless mode),
    /// optional in-app sink (desktop) and optional Telegram chat for errors.
    /// Raw tool output (Streamlink/FFmpeg lines) is logged at Verbose and only reaches the console.
    /// </summary>
    public static Logger Create(string logDirectory, string channel, bool console, ILogEventSink? appSink,
                                TelegramBotClient? telegram, long telegramChatId)
    {
        Directory.CreateDirectory(logDirectory);

        var cfg = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .Enrich.WithProperty("Channel", string.IsNullOrEmpty(channel) ? "-" : channel)
            .Enrich.WithProperty("Source", "Main")
            .Enrich.FromLogContext()
            .WriteTo.File(Path.Combine(logDirectory, $"{SafeName(channel)}_.log"),
                          rollingInterval: RollingInterval.Day,
                          outputTemplate: Template,
                          restrictedToMinimumLevel: LogEventLevel.Debug);

        if (console)
            cfg = cfg.WriteTo.Console(outputTemplate: Template, restrictedToMinimumLevel: LogEventLevel.Verbose);

        if (appSink != null)
            cfg = cfg.WriteTo.Sink(appSink, LogEventLevel.Debug);

        if (telegram != null && telegramChatId != 0)
            cfg = cfg.WriteTo.Sink(new TelegramSink(telegram, telegramChatId), LogEventLevel.Error);

        return cfg.CreateLogger();
    }

    private static string SafeName(string channel)
    {
        if (string.IsNullOrWhiteSpace(channel)) return "recorder";
        return Path.GetInvalidFileNameChars().Aggregate(channel, (s, c) => s.Replace(c, '_'));
    }
}
