using Avalonia.Media;
using TwitchStreamRecorder.Core;

namespace TwitchStreamRecorder.App.ViewModels;

/// <summary>Presentation of <see cref="RecorderStatus"/>: texts and colours.</summary>
public static class StatusText
{
    public static string Title(RecorderStatus s) => s.State switch
    {
        RecorderState.Stopped => "Остановлено",
        RecorderState.Starting => "Запуск…",
        RecorderState.Waiting => "Ожидание стрима",
        RecorderState.Recording => "Идёт запись",
        RecorderState.Stopping => "Остановка…",
        RecorderState.Faulted => "Ошибка",
        _ => s.State.ToString()
    };

    public static string Short(RecorderStatus s)
    {
        var text = Title(s);
        if (s.State == RecorderState.Recording && !string.IsNullOrEmpty(s.Channel))
            text += $": {s.Channel}";
        if (s.Activities.Count > 0)
            text += " • " + s.Activities[^1].Text;
        return text;
    }

    public static IBrush Color(RecorderState state) => state switch
    {
        RecorderState.Recording => new SolidColorBrush(Avalonia.Media.Color.Parse("#FF4052")),
        RecorderState.Waiting => new SolidColorBrush(Avalonia.Media.Color.Parse("#3DDC84")),
        RecorderState.Starting or RecorderState.Stopping => new SolidColorBrush(Avalonia.Media.Color.Parse("#F5C451")),
        RecorderState.Faulted => new SolidColorBrush(Avalonia.Media.Color.Parse("#FF6B6B")),
        _ => new SolidColorBrush(Avalonia.Media.Color.Parse("#8A8499"))
    };

    public static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";

    public static string Size(long bytes)
    {
        string[] units = ["Б", "КБ", "МБ", "ГБ", "ТБ"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} {units[0]}" : $"{value:0.#} {units[unit]}";
    }
}
