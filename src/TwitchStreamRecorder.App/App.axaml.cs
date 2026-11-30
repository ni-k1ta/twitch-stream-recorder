using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using TwitchStreamRecorder.App.Services;
using TwitchStreamRecorder.App.ViewModels;
using TwitchStreamRecorder.App.Views;
using TwitchStreamRecorder.Core;
using TwitchStreamRecorder.Core.Configuration;
using TwitchStreamRecorder.Core.Logging;

namespace TwitchStreamRecorder.App;

public partial class App : Application
{
    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private MainWindow? _mainWindow;
    private SettingsWindow? _settingsWindow;
    private bool _exiting;

    public HostPaths Paths { get; private set; } = null!;
    public RecorderHost Host { get; private set; } = null!;
    public LogBuffer LogBuffer { get; } = new();
    public AppPreferences Preferences { get; private set; } = null!;
    public MainViewModel MainViewModel { get; private set; } = null!;

    /// <summary>Settings were saved while recording; restart the recorder when it becomes idle.</summary>
    public bool RestartPending { get; set; }

    public static new App Current => (App)Application.Current!;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;

            Paths = HostPaths.ForDesktop();
            Directory.CreateDirectory(Paths.DataDirectory);
            MigrateLegacyConfig();

            Preferences = AppPreferences.Load(Paths.DataDirectory);
            Host = new RecorderHost(Paths, new RecorderHostOptions { LogBuffer = LogBuffer });
            MainViewModel = new MainViewModel(this);

            Host.StatusChanged += s => Dispatcher.UIThread.Post(() =>
            {
                UpdateTrayTooltip(s);

                // Settings saved during a stream are applied once the stream and its post-processing are done.
                if (RestartPending && s.State == RecorderState.Waiting && !s.IsLive && s.Activities.Count == 0)
                {
                    RestartPending = false;
                    _ = Host.RestartAsync();
                }
            });

            _mainWindow = new MainWindow { DataContext = MainViewModel };
            _mainWindow.Closing += OnMainWindowClosing;

            if (Program.Instance != null)
                Program.Instance.ActivationRequested += () => Dispatcher.UIThread.Post(ShowMainWindow);

            var settingsProblems = SafeValidate();
            if (!Program.StartMinimized || settingsProblems.Count > 0)
                _mainWindow.Show();

            if (settingsProblems.Count > 0)
            {
                // First run (or broken config): go straight to the settings.
                Dispatcher.UIThread.Post(() => ShowSettings(firstRun: !Host.Store.Exists), DispatcherPriority.Background);
            }
            else if (Preferences.StartRecorderOnLaunch)
            {
                _ = Host.StartAsync();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private IReadOnlyList<string> SafeValidate()
    {
        try { return Host.Store.Load().Validate(); }
        catch (Exception ex) { return [ex.Message]; }
    }

    /// <summary>Imports recorder.json from next to the executable (console version) on first start.</summary>
    private void MigrateLegacyConfig()
    {
        try
        {
            var legacy = Path.Combine(AppContext.BaseDirectory, "recorder.json");
            if (File.Exists(Paths.ConfigFile) || !File.Exists(legacy)) return;

            var settings = new SettingsStore(legacy).Load();
            new SettingsStore(Paths.ConfigFile).Save(settings);
        }
        catch { /* the user will configure manually */ }
    }

    // ---- windows --------------------------------------------------------------------------------

    public void ShowMainWindow()
    {
        if (_mainWindow == null) return;

        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
    }

    public void ShowSettings(bool firstRun = false)
    {
        if (_settingsWindow != null)
        {
            _settingsWindow.Activate();
            return;
        }

        ShowMainWindow();

        var vm = new SettingsViewModel(this, firstRun);
        _settingsWindow = new SettingsWindow { DataContext = vm };
        vm.CloseRequested += () => _settingsWindow?.Close();
        _settingsWindow.Closed += (_, _) =>
        {
            vm.Dispose();
            _settingsWindow = null;
        };

        if (_mainWindow is { IsVisible: true })
            _settingsWindow.Show(_mainWindow);
        else
            _settingsWindow.Show();
    }

    private void OnMainWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_exiting || !Preferences.CloseToTray)
        {
            if (!_exiting)
            {
                e.Cancel = true;
                _ = ExitAsync();
            }
            return;
        }

        e.Cancel = true;
        _mainWindow?.Hide();
    }

    public async Task ExitAsync()
    {
        if (_exiting) return;

        bool finish = false;
        if (Host.IsRunning && MainViewModel.IsBusy(Host.Status))
        {
            ShowMainWindow();
            var choice = await Dialogs.AskStopModeAsync(Host.Status.State == RecorderState.Recording, "Выйти из приложения?");
            if (choice == null) return;
            finish = choice.Value;
        }

        if (_exiting) return;
        _exiting = true;

        if (finish)
        {
            // Can take long (transcoding, uploads); the overlay has an "abort" button.
            MainViewModel.CanAbortExit = true;
            MainViewModel.ShowExitingOverlay("Завершение обработки записанного… Приложение закроется само.");
            try { await Host.FinishAndStopAsync(); }
            catch { /* exit anyway */ }
        }
        else
        {
            MainViewModel.ShowExitingOverlay("Завершение работы…");
            try { await Host.StopAsync().WaitAsync(TimeSpan.FromSeconds(45)); }
            catch { /* exit anyway */ }
        }

        _settingsWindow?.Close();
        _mainWindow?.Close();
        _desktop?.Shutdown();
    }

    // ---- tray -----------------------------------------------------------------------------------

    private void UpdateTrayTooltip(RecorderStatus s)
    {
        var icons = TrayIcon.GetIcons(this);
        if (icons == null || icons.Count == 0) return;

        var text = "Twitch Stream Recorder — " + StatusText.Short(s);
        icons[0].ToolTipText = text.Length > 120 ? text[..120] : text;
    }

    private void OnTrayClicked(object? sender, EventArgs e) => ShowMainWindow();
    private void OnTrayOpen(object? sender, EventArgs e) => ShowMainWindow();
    private void OnTrayToggle(object? sender, EventArgs e) => MainViewModel.ToggleRecorderCommand.Execute(null);
    private void OnTrayOpenFolder(object? sender, EventArgs e) => MainViewModel.OpenOutputFolderCommand.Execute(null);
    private void OnTraySettings(object? sender, EventArgs e) => ShowSettings();
    private void OnTrayExit(object? sender, EventArgs e) => _ = ExitAsync();
}
