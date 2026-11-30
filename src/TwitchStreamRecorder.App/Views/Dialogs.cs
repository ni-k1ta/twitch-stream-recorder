using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;

namespace TwitchStreamRecorder.App.ViewModels;

/// <summary>Minimal message / confirmation dialogs (Avalonia has no built-in MessageBox).</summary>
public static class Dialogs
{
    private static Window? Owner =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows
            .LastOrDefault(w => w.IsActive) ??
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows
            .LastOrDefault(w => w.IsVisible);

    public static Task MessageAsync(string title, string text) => ChooseAsync(title, text, "OK");

    public static async Task<bool> ConfirmAsync(string title, string text, string yes, string no) =>
        await ChooseAsync(title, text, yes, no) == 0;

    /// <summary>
    /// Shows a dialog with buttons; the first is the accent (default) one, the last one cancels.
    /// Returns the index of the pressed button, or -1 when the window was closed.
    /// </summary>
    public static async Task<int> ChooseAsync(string title, string text, params string[] choices)
    {
        var result = -1;

        var window = new Window
        {
            Title = title,
            Width = 480,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Application.Current?.FindResource("WindowBackground") as IBrush
        };

        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        for (int i = choices.Length - 1; i >= 0; i--)
        {
            int index = i;
            var button = new Button
            {
                Content = choices[i],
                MinWidth = 96,
                Margin = new Thickness(8, 0, 0, 0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                IsDefault = i == 0,
                IsCancel = i == choices.Length - 1 && choices.Length > 1
            };
            if (i == 0) button.Classes.Add("accent");
            button.Click += (_, _) => { result = index; window.Close(); };
            buttons.Children.Add(button);
        }

        window.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 16,
            Children =
            {
                new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
                buttons
            }
        };

        if (Owner is { } owner)
            await window.ShowDialog(owner);
        else
        {
            var closed = new TaskCompletionSource();
            window.Closed += (_, _) => closed.TrySetResult();
            window.Show();
            await closed.Task;
        }

        return result;
    }

    /// <summary>
    /// Asks how to stop while a stream is being recorded or processed.
    /// Returns true = finish processing first, false = abort, null = don't stop.
    /// </summary>
    public static async Task<bool?> AskStopModeAsync(bool recording, string action)
    {
        var text = recording
            ? "Сейчас идёт запись стрима.\n\n«Обработать записанное» – запись остановится, уже записанное будет перекодировано и сохранено на диск (без публикации в Telegram). Это может занять время.\n\n«Прервать» – всё остановится сразу; необработанная запись останется в буфер-файлах."
            : "Сейчас идёт обработка или загрузка записи.\n\n«Дождаться окончания» – обработка и публикация завершатся как обычно.\n\n«Прервать» – всё остановится сразу; необработанная запись останется в буфер-файлах.";

        var choice = await ChooseAsync(action, text, recording ? "Обработать записанное" : "Дождаться окончания", "Прервать", "Отмена");
        return choice switch { 0 => true, 1 => false, _ => null };
    }
}
