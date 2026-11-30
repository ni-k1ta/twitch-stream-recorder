using Serilog;
using Serilog.Core;
using Serilog.Events;
using Telegram.Bot;

namespace TwitchStreamsRecorder
{
    internal static class Logging
    {
        public static readonly LoggingLevelSwitch Level = new(LogEventLevel.Debug);
        public const string Template = "{Level:u3}: |{Source}| [{Timestamp:dd-MM-yyyy HH:mm:ss}] ({Channel}) {Message:lj}{NewLine}{Exception}";
        /// <param name="tgChatId">Chat that receives error logs; 0 disables the Telegram sink.</param>
        public static ILogger InitRoot(TelegramBotClient bot, long tgChatId)
        {
            var cfg = new LoggerConfiguration()
                .MinimumLevel.ControlledBy(Level)
                .Enrich.WithProperty("Channel", "-")
                .Enrich.WithProperty("Source", "Main")
                .Enrich.FromLogContext()
                .WriteTo.Console(outputTemplate: Template, restrictedToMinimumLevel: LogEventLevel.Verbose);

            if (tgChatId != 0)
                cfg = cfg.WriteTo.Sink(new TelegramSink(bot, tgChatId),
                                       restrictedToMinimumLevel: LogEventLevel.Error);

            return cfg.CreateLogger();
        }
    }
}
