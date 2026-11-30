using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog.Events;
using TwitchStreamRecorder.App.Services;
using TwitchStreamRecorder.Core;
using TwitchStreamRecorder.Core.Logging;
using TwitchStreamRecorder.Core.Recording;

namespace TwitchStreamRecorder.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private const int MaxLogLines = 1500;

    private readonly App _app;
    private readonly ConcurrentQueue<LogEntry> _pendingLogs = new();
    private readonly DispatcherTimer _timer;
    private RecorderStatus _status = RecorderStatus.Stopped;
    private int _tick;

    public MainViewModel(App app)
    {
        _app = app;
        _verboseLog = app.Preferences.VerboseLog;

        foreach (var entry in app.LogBuffer.Snapshot())
            _pendingLogs.Enqueue(entry);
        app.LogBuffer.EntryAdded += _pendingLogs.Enqueue;

        app.Host.StatusChanged += s => Dispatcher.UIThread.Post(() => Apply(s));

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => OnTick());
        _timer.Start();

        Apply(app.Host.Status);
        RefreshStorage();
        RefreshSessions();
    }

    // ---- status -------------------------------------------------------------------------------

    [ObservableProperty] private string _stateText = "Остановлено";
    [ObservableProperty] private IBrush _stateBrush = StatusText.Color(RecorderState.Stopped);
    [ObservableProperty] private string _channelText = "";
    [ObservableProperty] private string _headline = "Запись не запущена";
    [ObservableProperty] private string _subline = "";
    [ObservableProperty] private string _streamTitle = "";
    [ObservableProperty] private string _streamCategory = "";
    [ObservableProperty] private bool _hasStreamInfo;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _toggleText = "Запустить";
    [ObservableProperty] private string _errorText = "";
    [ObservableProperty] private bool _hasError;
    [ObservableProperty] private string _encoderText = "определяется при запуске";
    [ObservableProperty] private string _gpusText = "—";
    [ObservableProperty] private string _tokenText = "—";
    [ObservableProperty] private string _outputFolder = "";
    [ObservableProperty] private string _freeSpaceText = "";
    [ObservableProperty] private bool _hasActivities;
    [ObservableProperty] private bool _isExiting;

    public ObservableCollection<ActivityViewModel> Activities { get; } = [];

    private void Apply(RecorderStatus s)
    {
        var previousState = _status.State;
        _status = s;

        StateText = StatusText.Title(s);
        StateBrush = StatusText.Color(s.State);
        IsRunning = s.State is RecorderState.Starting or RecorderState.Waiting or RecorderState.Recording;
        ToggleText = s.State == RecorderState.Stopping ? "Прервать" : IsRunning ? "Остановить" : "Запустить";
        ChannelText = string.IsNullOrEmpty(s.Channel) ? "" : $"twitch.tv/{s.Channel}";

        HasError = s.State == RecorderState.Faulted && !string.IsNullOrEmpty(s.Error);
        ErrorText = s.Error ?? "";

        HasStreamInfo = s.IsLive && (!string.IsNullOrEmpty(s.StreamTitle) || !string.IsNullOrEmpty(s.StreamCategory));
        StreamTitle = s.StreamTitle ?? "";
        StreamCategory = s.StreamCategory ?? "";

        if (s.Encoder != null) EncoderText = s.Encoder;
        if (s.Gpus.Count > 0) GpusText = string.Join("\n", s.Gpus);
        TokenText = s.TokenExpires is { } exp ? $"действителен до {exp.ToLocalTime():dd.MM HH:mm} (обновляется автоматически)" : "—";

        Activities.Clear();
        foreach (var a in s.Activities) Activities.Add(new ActivityViewModel(a));
        HasActivities = Activities.Count > 0;

        UpdateHeadline();

        if (previousState != s.State)
        {
            RefreshStorage();
            if (s.State is RecorderState.Waiting or RecorderState.Recording or RecorderState.Stopped)
                RefreshSessions();
        }
    }

    private void UpdateHeadline()
    {
        var s = _status;
        (Headline, Subline) = s.State switch
        {
            RecorderState.Recording when s.LiveSince is { } since =>
                ($"Идёт запись • {StatusText.Duration(DateTimeOffset.Now - since)}", "Стрим в эфире, запись и перекодирование выполняются в реальном времени"),
            RecorderState.Recording => ("Идёт запись", ""),
            RecorderState.Waiting when s.IsLive => ("Стрим идёт, запись остановлена", "Достигнута максимальная длительность записи. Следующая запись начнётся со следующим эфиром"),
            RecorderState.Waiting => ("Ожидание стрима", "Запись начнётся автоматически, как только канал выйдет в эфир"),
            RecorderState.Starting => ("Запуск…", "Проверка программ, вход в Twitch и подключение к событиям канала"),
            RecorderState.Stopping => ("Остановка…", "Завершение обработки записанного. «Прервать» – остановить сразу"),
            RecorderState.Faulted => ("Запись остановлена из-за ошибки", "Исправьте проблему и запустите снова"),
            _ => ("Запись не запущена", "Нажмите «Запустить», чтобы ждать эфир и записывать его")
        };
    }

    private void OnTick()
    {
        FlushLogs();

        if (++_tick % 4 == 0 && _status.State == RecorderState.Recording)
            UpdateHeadline();

        if (_tick % 120 == 0) // every 30 s
            RefreshStorage();
    }

    // ---- storage & sessions -----------------------------------------------------------------

    public ObservableCollection<SessionItemViewModel> Sessions { get; } = [];
    [ObservableProperty] private bool _hasSessions;

    private string ResolveOutputFolder()
    {
        try { return _app.Paths.ResolveOutputDirectory(_app.Host.Store.Load()); }
        catch { return _app.Paths.DefaultOutputDirectory; }
    }

    private void RefreshStorage()
    {
        OutputFolder = ResolveOutputFolder();
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(OutputFolder));
            var drive = new DriveInfo(root!);
            FreeSpaceText = $"свободно {StatusText.Size(drive.AvailableFreeSpace)} из {StatusText.Size(drive.TotalSize)}";
        }
        catch
        {
            FreeSpaceText = "";
        }
    }

    [RelayCommand]
    private void RefreshSessions()
    {
        var folder = ResolveOutputFolder();
        Task.Run(() => DirectoriesManager.EnumerateSessions(folder)
                                         .OrderByDescending(d => d.LastWriteTime)
                                         .Take(200)
                                         .Select(d => new SessionItemViewModel(d))
                                         .ToList())
            .ContinueWith(t =>
            {
                if (t.IsFaulted) return;
                Dispatcher.UIThread.Post(() =>
                {
                    Sessions.Clear();
                    foreach (var s in t.Result) Sessions.Add(s);
                    HasSessions = Sessions.Count > 0;
                });
            });
    }

    // ---- log ----------------------------------------------------------------------------------

    public ObservableCollection<LogEntryViewModel> Logs { get; } = [];

    /// <summary>Raised after new lines were appended (the view scrolls to the end).</summary>
    public event Action? LogsAppended;

    [ObservableProperty] private bool _verboseLog;
    [ObservableProperty] private bool _autoScroll = true;

    partial void OnVerboseLogChanged(bool value)
    {
        _app.Preferences.VerboseLog = value;
        _app.Preferences.Save(_app.Paths.DataDirectory);

        Logs.Clear();
        foreach (var entry in _app.LogBuffer.Snapshot().Where(Visible).TakeLast(MaxLogLines))
            Logs.Add(new LogEntryViewModel(entry));
        LogsAppended?.Invoke();
    }

    private bool Visible(LogEntry e) => VerboseLog || e.Level >= LogEventLevel.Information;

    private void FlushLogs()
    {
        bool added = false;
        while (_pendingLogs.TryDequeue(out var entry))
        {
            if (!Visible(entry)) continue;
            Logs.Add(new LogEntryViewModel(entry));
            added = true;
        }

        if (!added) return;

        while (Logs.Count > MaxLogLines) Logs.RemoveAt(0);
        LogsAppended?.Invoke();
    }

    [RelayCommand]
    private void ClearLog()
    {
        _app.LogBuffer.Clear();
        Logs.Clear();
    }

    [RelayCommand]
    private void OpenLogsFolder() => PlatformShell.OpenFolder(_app.Paths.LogDirectory);

    // ---- commands -----------------------------------------------------------------------------

    [RelayCommand]
    private async Task ToggleRecorder()
    {
        if (_status.State == RecorderState.Stopping)
        {
            await _app.Host.StopAsync();   // "Прервать" while finishing
            return;
        }

        if (_app.Host.IsRunning)
        {
            if (IsBusy(_status))
            {
                var finish = await Dialogs.AskStopModeAsync(_status.State == RecorderState.Recording, "Остановить запись?");
                if (finish == null) return;

                if (finish == true) await _app.Host.FinishAndStopAsync();
                else await _app.Host.StopAsync();
                return;
            }

            await _app.Host.StopAsync();
        }
        else
        {
            var problems = SafeValidate();
            if (problems.Count > 0)
            {
                _app.ShowSettings();
                return;
            }

            await _app.Host.StartAsync();
        }
    }

    private IReadOnlyList<string> SafeValidate()
    {
        try { return _app.Host.Store.Load().Validate(); }
        catch (Exception ex) { return [ex.Message]; }
    }

    [RelayCommand]
    private void OpenSettings() => _app.ShowSettings();

    [RelayCommand]
    private void OpenOutputFolder() => PlatformShell.OpenFolder(ResolveOutputFolder());

    [RelayCommand]
    private void OpenSessionFolder()
    {
        if (_status.CurrentSession is { } dir && Directory.Exists(dir))
            PlatformShell.OpenFolder(dir);
        else
            OpenOutputFolder();
    }

    [RelayCommand]
    private Task Exit() => _app.ExitAsync();

    public void ShowExitingOverlay(string text)
    {
        ExitingText = text;
        IsExiting = true;
    }

    [ObservableProperty] private string _exitingText = "Завершение работы…";
    [ObservableProperty] private bool _canAbortExit;

    [RelayCommand]
    private Task AbortExit() => _app.Host.StopAsync();

    /// <summary>A stream is being recorded, or a recording is being processed / uploaded.</summary>
    public static bool IsBusy(RecorderStatus s) =>
        s.State == RecorderState.Recording || s.Activities.Count > 0;
}
