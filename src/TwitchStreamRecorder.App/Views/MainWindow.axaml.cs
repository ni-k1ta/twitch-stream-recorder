using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TwitchStreamRecorder.App.ViewModels;

namespace TwitchStreamRecorder.App.Views;

public partial class MainWindow : Window
{
    private MainViewModel? _vm;

    public MainWindow()
    {
        InitializeComponent();
        Opened += (_, _) => WindowFit.FitToScreen(this);
        DataContextChanged += (_, _) =>
        {
            if (_vm != null) _vm.LogsAppended -= ScrollLogToEnd;
            _vm = DataContext as MainViewModel;
            if (_vm != null) _vm.LogsAppended += ScrollLogToEnd;
        };
    }

    private void ScrollLogToEnd()
    {
        if (_vm is not { AutoScroll: true } || _vm.Logs.Count == 0) return;
        LogList.ScrollIntoView(_vm.Logs.Count - 1);
    }

    private void OnLogKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            CopySelectedLog();
            e.Handled = true;
        }
    }

    private void OnCopyLog(object? sender, RoutedEventArgs e) => CopySelectedLog();

    private async void CopySelectedLog()
    {
        var lines = LogList.SelectedItems?.OfType<LogEntryViewModel>().Select(l => l.FullText).ToList();
        if (lines is not { Count: > 0 } || Clipboard is null) return;
        await Clipboard.SetTextAsync(string.Join(Environment.NewLine, lines));
    }
}
