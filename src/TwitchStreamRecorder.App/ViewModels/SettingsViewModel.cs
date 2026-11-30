using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using TwitchStreamRecorder.App.Services;
using TwitchStreamRecorder.Core;
using TwitchStreamRecorder.Core.Configuration;
using TwitchStreamRecorder.Core.Platform;
using TwitchStreamRecorder.Core.Twitch;

namespace TwitchStreamRecorder.App.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly App _app;
    private readonly HttpClient _http = new();
    private CancellationTokenSource? _signInCts;
    private bool _tokensChanged;

    public event Action? CloseRequested;

    public bool IsFirstRun { get; }
    public string DefaultOutputFolder => _app.Paths.DefaultOutputDirectory;
    public string ConfigFilePath => _app.Paths.ConfigFile;
    public bool AutostartSupported => Autostart.IsSupported;

    public IReadOnlyList<EncoderOption> EncoderOptions { get; }

    public SettingsViewModel(App app, bool firstRun)
    {
        _app = app;
        IsFirstRun = firstRun;

        RecorderSettings s;
        try { s = app.Host.Store.Load(); }
        catch (Exception ex)
        {
            s = new RecorderSettings();
            ErrorText = $"Не удалось прочитать текущие настройки ({ex.Message}). Показаны значения по умолчанию.";
        }

        var detected = app.Host.Status.Encoder;
        var options = new List<EncoderOption>
        {
            new("auto", detected is null ? "Автоматически (по видеокарте)" : $"Автоматически — сейчас: {detected}"),
            new("hevc_nvenc", EncoderDetector.Describe("hevc_nvenc"))
        };
        if (OperatingSystem.IsWindows()) options.Add(new("hevc_amf", EncoderDetector.Describe("hevc_amf")));
        if (OperatingSystem.IsLinux()) options.Add(new("hevc_vaapi", EncoderDetector.Describe("hevc_vaapi")));
        options.AddRange(
        [
            new("hevc_qsv", EncoderDetector.Describe("hevc_qsv")),
            new("libx264", EncoderDetector.Describe("libx264")),
            new("libx265", EncoderDetector.Describe("libx265")),
            new("copy", "Без перекодирования (копия потока)")
        ]);
        EncoderOptions = options;

        // Twitch
        _clientId = s.ClientId;
        _clientSecret = s.ClientSecret;
        _channelLogin = s.ChannelLogin;
        _userToken = s.UserToken;
        _refreshToken = s.RefreshToken;

        // Telegram
        _telegramEnabled = s.IsTelegramEnabled;
        _telegramBotToken = s.TelegramBotToken;
        _telegramApiId = s.TelegramApiId == 0 ? "" : s.TelegramApiId.ToString();
        _telegramApiHash = s.TelegramApiHash;
        _telegramChannelId = s.TelegramChannelId;
        _telegramChannelChatId = s.TelegramChannelChatId;
        _telegramLogChatId = s.TelegramLogChatId == 0 ? "" : s.TelegramLogChatId.ToString();
        _telegramPreviewVideo = s.TelegramPreviewVideo;
        _upload720p = s.Upload720p;
        foreach (var (name, url) in s.SocialLinks)
            SocialLinks.Add(new SocialLinkViewModel(name, url));

        // Recording
        _outputDirectory = s.OutputDirectory;
        _streamQuality = s.StreamQuality;
        _selectedEncoder = EncoderOptions.FirstOrDefault(o => o.Value == s.VideoEncoder) ?? EncoderOptions[0];
        _segmentMinutes = s.SegmentMinutes;

        // Storage
        _bufferRetentionDays = (decimal)s.BufferRetentionDays;
        _resultRetentionDays = (decimal)s.ResultRetentionDays;
        _result720RetentionHours = (decimal)s.Result720RetentionHours;
        _logRetentionDays = (decimal)s.LogRetentionDays;
        _minFreeSpaceGb = (decimal)s.MinFreeSpaceGb;

        // Tools & app
        _ffmpegPath = s.FfmpegPath;
        _streamlinkPath = s.StreamlinkPath;
        _autoInstallTools = s.AutoInstallTools;
        _autoUpdateTools = s.AutoUpdateTools;
        _startOnLaunch = app.Preferences.StartRecorderOnLaunch;
        _closeToTray = app.Preferences.CloseToTray;
        _runAtLogin = Autostart.IsEnabled();

        UpdateAuthStatus();
    }

    // ---- Twitch -------------------------------------------------------------------------------

    [ObservableProperty] private string _clientId;
    [ObservableProperty] private string _clientSecret;
    [ObservableProperty] private string _channelLogin;
    [ObservableProperty] private string _userToken;
    [ObservableProperty] private string _refreshToken;
    [ObservableProperty] private string _authStatus = "";
    [ObservableProperty] private bool _isSigningIn;
    [ObservableProperty] private string _signInCode = "";
    [ObservableProperty] private string _signInUrl = "";
    [ObservableProperty] private string _signInMessage = "";

    partial void OnUserTokenChanged(string value) { _tokensChanged = true; UpdateAuthStatus(); }
    partial void OnRefreshTokenChanged(string value) { _tokensChanged = true; UpdateAuthStatus(); }

    private void UpdateAuthStatus() =>
        AuthStatus = string.IsNullOrWhiteSpace(UserToken) && string.IsNullOrWhiteSpace(RefreshToken)
            ? "Не выполнен вход в Twitch"
            : string.IsNullOrWhiteSpace(RefreshToken)
                ? "Есть только user токен – без refresh токена потребуется входить заново, когда он истечёт"
                : "Вход выполнен, токены обновляются автоматически";

    [RelayCommand]
    private async Task SignInWithTwitch()
    {
        if (string.IsNullOrWhiteSpace(ClientId))
        {
            SignInMessage = "Сначала укажите Client ID приложения Twitch.";
            return;
        }

        _signInCts?.Cancel();
        _signInCts = new CancellationTokenSource();
        var ct = _signInCts.Token;

        IsSigningIn = true;
        SignInMessage = "Запрос кода…";

        try
        {
            var auth = new TwitchDeviceAuth(_http);
            var code = await auth.StartAsync(ClientId.Trim(), ct);

            SignInCode = code.UserCode;
            SignInUrl = code.VerificationUri.ToString();
            SignInMessage = "Откройте страницу Twitch, проверьте код и подтвердите вход. Окно обновится само.";
            PlatformShell.Open(SignInUrl);

            var tokens = await auth.WaitForTokensAsync(ClientId.Trim(), code, ct);

            UserToken = tokens.AccessToken;
            RefreshToken = tokens.RefreshToken;
            SignInMessage = "Готово! Вход в Twitch выполнен. Не забудьте сохранить настройки.";
        }
        catch (OperationCanceledException)
        {
            SignInMessage = "Вход отменён.";
        }
        catch (Exception ex)
        {
            SignInMessage = ex.Message;
        }
        finally
        {
            IsSigningIn = false;
            SignInCode = "";
        }
    }

    [RelayCommand]
    private void CancelSignIn() => _signInCts?.Cancel();

    [RelayCommand]
    private void OpenSignInUrl()
    {
        if (!string.IsNullOrEmpty(SignInUrl)) PlatformShell.Open(SignInUrl);
    }

    [RelayCommand]
    private void OpenTwitchConsole() => PlatformShell.Open("https://dev.twitch.tv/console/apps");

    // ---- Telegram ----------------------------------------------------------------------------

    [ObservableProperty] private bool _telegramEnabled;
    [ObservableProperty] private string _telegramBotToken;
    [ObservableProperty] private string _telegramApiId;
    [ObservableProperty] private string _telegramApiHash;
    [ObservableProperty] private string _telegramChannelId;
    [ObservableProperty] private string _telegramChannelChatId;
    [ObservableProperty] private string _telegramLogChatId;
    [ObservableProperty] private string _telegramPreviewVideo;
    [ObservableProperty] private bool _upload720p;

    public ObservableCollection<SocialLinkViewModel> SocialLinks { get; } = [];

    [RelayCommand]
    private void AddSocialLink() => SocialLinks.Add(new SocialLinkViewModel("", "https://"));

    [RelayCommand]
    private void RemoveSocialLink(SocialLinkViewModel link) => SocialLinks.Remove(link);

    [RelayCommand]
    private void OpenTelegramApps() => PlatformShell.Open("https://my.telegram.org/apps");

    // ---- Recording ---------------------------------------------------------------------------

    [ObservableProperty] private string _outputDirectory;
    [ObservableProperty] private string _streamQuality;
    [ObservableProperty] private EncoderOption _selectedEncoder;
    [ObservableProperty] private decimal _segmentMinutes;
    [ObservableProperty] private string _detectionResult = "";
    [ObservableProperty] private bool _isDetecting;

    [RelayCommand]
    private async Task DetectEncoder()
    {
        IsDetecting = true;
        DetectionResult = "Проверка видеокарт и кодировщиков…";
        try
        {
            ToolLocator.Configure(FfmpegPath, StreamlinkPath);
            if (ToolLocator.Find(Tool.Ffmpeg) == null)
            {
                DetectionResult = "ffmpeg не найден. Он будет установлен автоматически при запуске записи (если это разрешено ниже).";
                return;
            }

            var result = await EncoderDetector.DetectAsync(Serilog.Core.Logger.None, CancellationToken.None);
            var gpus = result.Gpus.Count > 0 ? string.Join(", ", result.Gpus) : "не определены";
            var working = result.Working.Count > 0 ? string.Join(", ", result.Working.Select(EncoderDetector.Describe)) : "нет";
            DetectionResult = $"Видеокарты: {gpus}\nРаботающие аппаратные кодировщики: {working}\nБудет использован: {result.Description}";
        }
        catch (Exception ex)
        {
            DetectionResult = "Не удалось выполнить проверку: " + ex.Message;
        }
        finally
        {
            IsDetecting = false;
        }
    }

    // ---- Storage -----------------------------------------------------------------------------

    [ObservableProperty] private decimal _bufferRetentionDays;
    [ObservableProperty] private decimal _resultRetentionDays;
    [ObservableProperty] private decimal _result720RetentionHours;
    [ObservableProperty] private decimal _logRetentionDays;
    [ObservableProperty] private decimal _minFreeSpaceGb;

    // ---- Application & tools -----------------------------------------------------------------

    [ObservableProperty] private string _ffmpegPath;
    [ObservableProperty] private string _streamlinkPath;
    [ObservableProperty] private bool _autoInstallTools;
    [ObservableProperty] private bool _autoUpdateTools;
    [ObservableProperty] private bool _startOnLaunch;
    [ObservableProperty] private bool _closeToTray;
    [ObservableProperty] private bool _runAtLogin;

    [RelayCommand]
    private void OpenDataFolder() => PlatformShell.OpenFolder(_app.Paths.DataDirectory);

    // ---- Save ---------------------------------------------------------------------------------

    [ObservableProperty] private string _errorText = "";

    [RelayCommand]
    private void Cancel()
    {
        _signInCts?.Cancel();
        CloseRequested?.Invoke();
    }

    [RelayCommand]
    private async Task Save()
    {
        if (!int.TryParse(string.IsNullOrWhiteSpace(TelegramApiId) ? "0" : TelegramApiId.Trim(), out var apiId) || apiId < 0)
        {
            ErrorText = "Telegram API ID должен быть числом.";
            return;
        }

        if (!long.TryParse(string.IsNullOrWhiteSpace(TelegramLogChatId) ? "0" : TelegramLogChatId.Trim(), out var logChat))
        {
            ErrorText = "ID чата для логов должен быть числом (для групп обычно начинается с -100).";
            return;
        }

        // Start from what is on disk so tokens refreshed by the running recorder are kept.
        RecorderSettings s;
        try { s = _app.Host.Store.Load(); }
        catch { s = new RecorderSettings(); }

        s.ClientId = ClientId.Trim();
        s.ClientSecret = ClientSecret.Trim();
        s.ChannelLogin = ChannelLogin.Trim().TrimStart('@');
        if (_tokensChanged)
        {
            s.UserToken = UserToken.Trim();
            s.RefreshToken = RefreshToken.Trim();
        }

        s.TelegramEnabled = TelegramEnabled;
        s.TelegramBotToken = TelegramBotToken.Trim();
        s.TelegramApiId = apiId;
        s.TelegramApiHash = TelegramApiHash.Trim();
        s.TelegramChannelId = TelegramChannelId.Trim();
        s.TelegramChannelChatId = TelegramChannelChatId.Trim();
        s.TelegramLogChatId = logChat;
        s.TelegramPreviewVideo = TelegramPreviewVideo.Trim();
        s.Upload720p = Upload720p;
        s.SocialLinks = SocialLinks
            .Where(l => !string.IsNullOrWhiteSpace(l.Name) && !string.IsNullOrWhiteSpace(l.Url) && l.Url.Trim() != "https://")
            .GroupBy(l => l.Name.Trim())
            .ToDictionary(g => g.Key, g => g.First().Url.Trim());

        s.OutputDirectory = OutputDirectory.Trim();
        s.StreamQuality = string.IsNullOrWhiteSpace(StreamQuality) ? "1080p,best,720p" : StreamQuality.Trim();
        s.VideoEncoder = SelectedEncoder.Value;
        s.SegmentMinutes = (int)SegmentMinutes;

        s.BufferRetentionDays = (double)BufferRetentionDays;
        s.ResultRetentionDays = (double)ResultRetentionDays;
        s.Result720RetentionHours = (double)Result720RetentionHours;
        s.LogRetentionDays = (double)LogRetentionDays;
        s.MinFreeSpaceGb = (double)MinFreeSpaceGb;

        s.FfmpegPath = FfmpegPath.Trim();
        s.StreamlinkPath = StreamlinkPath.Trim();
        s.AutoInstallTools = AutoInstallTools;
        s.AutoUpdateTools = AutoUpdateTools;

        try
        {
            _app.Host.Store.Save(s);
        }
        catch (Exception ex)
        {
            ErrorText = "Не удалось сохранить настройки: " + ex.Message;
            return;
        }

        _app.Preferences.StartRecorderOnLaunch = StartOnLaunch;
        _app.Preferences.CloseToTray = CloseToTray;
        _app.Preferences.Save(_app.Paths.DataDirectory);

        try
        {
            if (Autostart.IsSupported && RunAtLogin != Autostart.IsEnabled())
                Autostart.Set(RunAtLogin);
        }
        catch (Exception ex)
        {
            ErrorText = "Настройки сохранены, но не удалось изменить автозапуск: " + ex.Message;
            return;
        }

        var problems = s.Validate();
        if (problems.Count > 0)
        {
            ErrorText = "Настройки сохранены, но для запуска записи не хватает:\n• " + string.Join("\n• ", problems);
            return;
        }

        CloseRequested?.Invoke();
        await ApplyAsync();
    }

    private async Task ApplyAsync()
    {
        var host = _app.Host;
        var status = host.Status;

        if (status.IsLive || status.Activities.Count > 0)
        {
            _app.RestartPending = true;
            await Dialogs.MessageAsync("Настройки сохранены",
                "Сейчас идёт запись или обработка стрима. Новые настройки будут применены автоматически, когда она завершится.");
            return;
        }

        if (host.IsRunning || status.State == RecorderState.Faulted || IsFirstRun || StartOnLaunch)
            await host.RestartAsync();
    }

    public void Dispose()
    {
        _signInCts?.Cancel();
        _http.Dispose();
    }
}
