using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TwitchStreamRecorder.App.ViewModels;

namespace TwitchStreamRecorder.App.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
        Opened += (_, _) => WindowFit.FitToScreen(this);
    }

    private SettingsViewModel? Vm => DataContext as SettingsViewModel;

    private async void OnBrowseOutputFolder(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Папка для записей" });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path && Vm != null)
            Vm.OutputDirectory = path;
    }

    private async void OnBrowsePreviewVideo(object? sender, RoutedEventArgs e)
    {
        var path = await PickFileAsync("Видео для поста о начале стрима",
            new FilePickerFileType("Видео") { Patterns = ["*.mp4", "*.mov", "*.mkv", "*.webm"] });
        if (path != null && Vm != null) Vm.TelegramPreviewVideo = path;
    }

    private async void OnBrowseFfmpeg(object? sender, RoutedEventArgs e)
    {
        var path = await PickFileAsync("Исполняемый файл ffmpeg", Executables());
        if (path != null && Vm != null) Vm.FfmpegPath = path;
    }

    private async void OnBrowseStreamlink(object? sender, RoutedEventArgs e)
    {
        var path = await PickFileAsync("Исполняемый файл Streamlink", Executables());
        if (path != null && Vm != null) Vm.StreamlinkPath = path;
    }

    private static FilePickerFileType Executables() =>
        OperatingSystem.IsWindows()
            ? new FilePickerFileType("Программы") { Patterns = ["*.exe"] }
            : new FilePickerFileType("Все файлы") { Patterns = ["*"] };

    private async Task<string?> PickFileAsync(string title, FilePickerFileType type)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [type]
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }
}
