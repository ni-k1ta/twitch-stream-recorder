using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog.Events;
using TwitchStreamRecorder.App.Services;
using TwitchStreamRecorder.Core;
using TwitchStreamRecorder.Core.Logging;

namespace TwitchStreamRecorder.App.ViewModels;

public sealed class ActivityViewModel(ActivityInfo info)
{
    public string Text { get; } = info.Text;
    public bool HasProgress { get; } = info.Progress.HasValue;
    public double Progress { get; } = (info.Progress ?? 0) * 100;
    public string ProgressText { get; } = info.Progress.HasValue
        ? $"{info.Progress.Value * 100:0}%" + (info.Eta is { } eta && eta > TimeSpan.Zero ? $" • осталось {StatusText.Duration(eta)}" : "")
        : "";
}

public sealed class LogEntryViewModel(LogEntry entry)
{
    private static readonly IBrush Error = new SolidColorBrush(Color.Parse("#FF6B6B"));
    private static readonly IBrush Warning = new SolidColorBrush(Color.Parse("#F5C451"));
    private static readonly IBrush Info = new SolidColorBrush(Color.Parse("#D9D4E5"));
    private static readonly IBrush Debug = new SolidColorBrush(Color.Parse("#7F798E"));

    public LogEventLevel Level { get; } = entry.Level;
    public string Time { get; } = entry.Time.LocalDateTime.ToString("HH:mm:ss");
    public string Source { get; } = entry.Source;
    public string Message { get; } = entry.Exception is null ? entry.Message : $"{entry.Message}\n{FirstLine(entry.Exception)}";
    public string FullText { get; } = $"{entry.Time.LocalDateTime:dd.MM.yyyy HH:mm:ss} [{entry.Level}] {entry.Source}: {entry.Message}{(entry.Exception is null ? "" : "\n" + entry.Exception)}";

    public IBrush Brush { get; } = entry.Level switch
    {
        LogEventLevel.Fatal or LogEventLevel.Error => Error,
        LogEventLevel.Warning => Warning,
        LogEventLevel.Information => Info,
        _ => Debug
    };

    public string LevelText { get; } = entry.Level switch
    {
        LogEventLevel.Fatal => "FTL",
        LogEventLevel.Error => "ERR",
        LogEventLevel.Warning => "WRN",
        LogEventLevel.Information => "INF",
        LogEventLevel.Debug => "DBG",
        _ => "VRB"
    };

    private static string FirstLine(string s)
    {
        var i = s.IndexOf('\n');
        return i < 0 ? s : s[..i].TrimEnd();
    }
}

public sealed partial class SessionItemViewModel : ObservableObject
{
    public SessionItemViewModel(DirectoryInfo dir)
    {
        Directory = dir;
        Name = dir.Name;

        long size = 0;
        int videos = 0;
        try
        {
            foreach (var f in dir.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                size += f.Length;
                if (f.Extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase)) videos++;
            }
        }
        catch { /* in use / no access */ }

        Size = StatusText.Size(size);
        Details = videos > 0 ? $"{videos} видео • {Size}" : $"нет готовых видео • {Size}";
        Date = dir.LastWriteTime;
    }

    public DirectoryInfo Directory { get; }
    public string Name { get; }
    public string Size { get; }
    public string Details { get; }
    public DateTime Date { get; }
    public string DateText => Date.ToString("dd.MM.yyyy HH:mm");

    [RelayCommand]
    private void Open() => PlatformShell.OpenFolder(Directory.FullName);
}

public sealed partial class SocialLinkViewModel(string name, string url) : ObservableObject
{
    [ObservableProperty] private string _name = name;
    [ObservableProperty] private string _url = url;
}

public sealed record EncoderOption(string Value, string Title)
{
    public override string ToString() => Title;
}
