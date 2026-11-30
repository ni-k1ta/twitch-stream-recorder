using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace TwitchStreamRecorder.Core.Logging;

public sealed record LogEntry(DateTimeOffset Time, LogEventLevel Level, string Source, string Message, string? Exception);

/// <summary>In-memory ring buffer of recent log entries for the desktop UI.</summary>
public sealed class LogBuffer(int capacity = 2000) : ILogEventSink
{
    // ":lj" = strings without quotes, objects as JSON (same as the file/console output).
    private static readonly MessageTemplateTextFormatter Formatter = new("{Message:lj}");

    internal static string Render(LogEvent e)
    {
        using var w = new StringWriter();
        Formatter.Format(e, w);
        return w.ToString();
    }

    private readonly Queue<LogEntry> _items = new();
    private readonly object _lock = new();

    /// <summary>Raised on the logging thread for every new entry.</summary>
    public event Action<LogEntry>? EntryAdded;

    public void Emit(LogEvent e)
    {
        var source = e.Properties.TryGetValue("Source", out var s) && s is ScalarValue { Value: string str } ? str : "Main";
        var entry = new LogEntry(e.Timestamp, e.Level, source, Render(e), e.Exception?.ToString());

        lock (_lock)
        {
            _items.Enqueue(entry);
            while (_items.Count > capacity) _items.Dequeue();
        }

        EntryAdded?.Invoke(entry);
    }

    public IReadOnlyList<LogEntry> Snapshot()
    {
        lock (_lock) return _items.ToList();
    }

    public void Clear()
    {
        lock (_lock) _items.Clear();
    }
}
