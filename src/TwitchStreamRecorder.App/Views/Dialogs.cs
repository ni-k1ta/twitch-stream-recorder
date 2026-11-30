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

    public static Task MessageAsync(string title, string text) => ShowAsync(title, text, "OK", null);

    public static async Task<bool> ConfirmAsync(string title, string text, string yes, string no) =>
        await ShowAsync(title, text, yes, no);

    private static async Task<bool> ShowAsync(string title, string text, string primary, string? secondary)
    {
        var result = false;

        var window = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Application.Current?.FindResource("WindowBackground") as IBrush
        };

        var primaryButton = new Button { Content = primary, MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = true };
        primaryButton.Classes.Add("accent");
        primaryButton.Click += (_, _) => { result = true; window.Close(); };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        if (secondary != null)
        {
            var secondaryButton = new Button { Content = secondary, MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center, IsCancel = true };
            secondaryButton.Click += (_, _) => window.Close();
            buttons.Children.Add(secondaryButton);
        }
        buttons.Children.Add(primaryButton);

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
}
