using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using TwitchStreamRecorder.Core.Telegram;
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

        DataContextChanged += (_, _) =>
        {
            if (Vm is not { } vm) return;
            RenderPreview(vm.TemplatePreview);
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SettingsViewModel.TemplatePreview)) RenderPreview(vm.TemplatePreview);
            };
        };
    }

    /// <summary>Shows the rendered post roughly as Telegram does (bold, italic, links, quotes, spoilers...).</summary>
    private void RenderPreview(Core.Telegram.FormattedText formatted)
    {
        var target = this.FindControl<SelectableTextBlock>("TemplatePreviewText");
        if (target == null) return;

        var inlines = new InlineCollection();
        var text = formatted.Text;

        // Cut the text at every span boundary; each piece gets the styles of the spans covering it.
        var cuts = new SortedSet<int> { 0, text.Length };
        foreach (var s in formatted.Spans) { cuts.Add(s.Offset); cuts.Add(Math.Min(text.Length, s.Offset + s.Length)); }
        var points = cuts.ToList();

        var accent = this.FindResource("AccentBrand") as IBrush ?? Brushes.MediumPurple;
        for (int i = 0; i + 1 < points.Count; i++)
        {
            int from = points[i], to = points[i + 1];
            if (to <= from) continue;

            var run = new Run(text[from..to]);
            var decorations = new TextDecorationCollection();

            foreach (var s in formatted.Spans.Where(s => s.Offset <= from && s.Offset + s.Length >= to))
            {
                switch (s.Kind)
                {
                    case SpanKind.Bold: run.FontWeight = FontWeight.Bold; break;
                    case SpanKind.Italic: run.FontStyle = FontStyle.Italic; break;
                    case SpanKind.Underline: decorations.AddRange(TextDecorations.Underline); break;
                    case SpanKind.Strikethrough: decorations.AddRange(TextDecorations.Strikethrough); break;
                    case SpanKind.Spoiler: run.Background = new SolidColorBrush(Color.FromArgb(0x70, 0x80, 0x80, 0x80)); break;
                    case SpanKind.Code: run.FontFamily = new FontFamily("Cascadia Mono,Consolas,DejaVu Sans Mono,monospace"); break;
                    case SpanKind.Link: run.Foreground = accent; decorations.AddRange(TextDecorations.Underline); break;
                    case SpanKind.Blockquote or SpanKind.ExpandableBlockquote:
                        run.Background = new SolidColorBrush(Color.FromArgb(0x30, 0x91, 0x46, 0xFF)); break;
                }
            }

            if (decorations.Count > 0) run.TextDecorations = decorations;
            inlines.Add(run);
        }

        target.Inlines = inlines;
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
