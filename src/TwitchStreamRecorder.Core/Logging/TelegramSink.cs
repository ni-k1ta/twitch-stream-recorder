using Serilog.Core;
using Serilog.Events;
using Telegram.Bot;
using Telegram.Bot.Types.Enums;

namespace TwitchStreamRecorder.Core.Logging;

/// <summary>Forwards error log events to a Telegram chat.</summary>
internal sealed class TelegramSink(TelegramBotClient bot, long chatId) : ILogEventSink
{
    public void Emit(LogEvent le)
    {
        var msg = LogBuffer.Render(le);
        if (le.Exception != null)
            msg += "\n```" + le.Exception + "```";

        if (msg.Length > 4000) msg = msg[..4000] + "…```";

        _ = bot.SendMessage(chatId, "🔥 " + msg, ParseMode.Markdown)
               .ContinueWith(_ => { }, TaskContinuationOptions.OnlyOnFaulted);
    }
}
