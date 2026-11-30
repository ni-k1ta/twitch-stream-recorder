using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using TwitchStreamRecorder.App.Services;
using TwitchStreamRecorder.Core;
using TwitchStreamRecorder.Core.Configuration;
using TwitchStreamRecorder.Core.Platform;
using TwitchStreamRecorder.Core.Recording;
using TwitchStreamRecorder.Core.Telegram;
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
        var hardware = EncoderPresets.All.Select(p => p.Encoder).Where(e => EncoderPresets.IsHardware(e) && AvailableOnThisOs(e)).ToList();
        var editable = hardware.Concat(["libx264", "libx265"]).ToList();

        var options = new List<EncoderOption>
        {
            new("auto", detected is null ? "Автоматически (по видеокарте)" : $"Автоматически — сейчас: {detected}")
        };
        options.AddRange(editable.Select(e => new EncoderOption(e, EncoderDetector.Describe(e))));
        options.Add(new("copy", "Без перекодирования (копия потока)"));
        EncoderOptions = options;

        var options720 = new List<EncoderOption> { new("auto", "Автоматически (H.264 на видеокарте, иначе процессор)") };
        options720.AddRange(EncoderPresets.Encoders720p.Where(AvailableOnThisOs).Select(e => new EncoderOption(e, EncoderDetector.Describe(e))));
        Encoder720Options = options720;

        // The preset editor starts at the encoder in use: the configured one, or the detected one for "auto".
        var detectedName = editable.FirstOrDefault(e => EncoderDetector.Describe(e) == detected);
        var mainInitial = s.VideoEncoder is "auto" or "" or "copy" ? detectedName ?? EncoderDetector.CpuEncoder : s.VideoEncoder;
        MainPreset = new PresetEditorViewModel(editable, s.EncoderArgs, mainInitial, p720: false);

        var initial720 = s.Encoder720p is "auto" or "" ? EncoderPresets.H264Twin(mainInitial) : s.Encoder720p;
        Preset720 = new PresetEditorViewModel(EncoderPresets.Encoders720p.Where(AvailableOnThisOs), s.EncoderArgs720p, initial720, p720: true);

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
        _selectedEncoder720 = Encoder720Options.FirstOrDefault(o => o.Value == s.Encoder720p) ?? Encoder720Options[0];
        _segmentMinutes = s.SegmentMinutes;
        _limitRecording = s.MaxRecordingMinutes > 0;
        _maxRecordingMinutes = s.MaxRecordingMinutes > 0 ? s.MaxRecordingMinutes : 240;
        _recoverUnfinished = s.RecoverUnfinishedSessions;

        // Telegram templates
        _templateTexts = new Dictionary<string, string>
        {
            ["live"] = Or(s.TelegramTemplates.Live, HeadlineTemplates.DefaultLive),
            ["ended"] = Or(s.TelegramTemplates.Ended, HeadlineTemplates.DefaultEnded),
            ["uploaded"] = Or(s.TelegramTemplates.Uploaded, HeadlineTemplates.DefaultUploaded),
            ["final"] = Or(s.TelegramTemplates.Final, HeadlineTemplates.DefaultFinal),
        };
        _selectedTemplate = TemplateStages[0];
        _templateText = _templateTexts["live"];
        SocialLinks.CollectionChanged += (_, e) =>
        {
            foreach (var l in e.NewItems?.OfType<SocialLinkViewModel>() ?? []) l.PropertyChanged += (_, _) => UpdatePreview();
            UpdatePreview();
        };
        foreach (var l in SocialLinks) l.PropertyChanged += (_, _) => UpdatePreview();
        UpdatePreview();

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

    // ---- Telegram: headline post templates ----------------------------------------------------

    public sealed record TemplateStage(string Key, string Name);

    public IReadOnlyList<TemplateStage> TemplateStages { get; } =
    [
        new("live", "Стрим идёт"),
        new("ended", "Стрим закончился, запись обрабатывается"),
        new("uploaded", "Запись загружена, 720p в процессе"),
        new("final", "Всё загружено"),
    ];

    public string PlaceholdersHelp { get; } = string.Join("\n", HeadlineTemplates.Placeholders.Select(p => $"{p.Name} – {p.Description}"));

    public string MarkdownHelp { get; } =
        "**жирный**   *курсив*   <u>подчёркнутый</u>   ~~зачёркнутый~~   ||спойлер||   `код`   [текст](https://ссылка)\n" +
        "> строка цитаты   <blockquote expandable>сворачиваемая цитата</blockquote>   \\* – символ без разметки";

    private readonly Dictionary<string, string> _templateTexts;

    [ObservableProperty] private TemplateStage _selectedTemplate;
    [ObservableProperty] private string _templateText;
    [ObservableProperty] private FormattedText _templatePreview = new("", []);
    [ObservableProperty] private string _templateLength = "";
    [ObservableProperty] private bool _templateTooLong;

    partial void OnSelectedTemplateChanged(TemplateStage value) => TemplateText = _templateTexts[value.Key];

    partial void OnTemplateTextChanged(string value)
    {
        _templateTexts[SelectedTemplate.Key] = value;
        UpdatePreview();
    }

    partial void OnChannelLoginChanged(string value) => UpdatePreview();

    [RelayCommand]
    private void ResetTemplate() => TemplateText = DefaultTemplate(SelectedTemplate.Key);

    private static string DefaultTemplate(string key) => key switch
    {
        "live" => HeadlineTemplates.DefaultLive,
        "ended" => HeadlineTemplates.DefaultEnded,
        "uploaded" => HeadlineTemplates.DefaultUploaded,
        _ => HeadlineTemplates.DefaultFinal
    };

    private void UpdatePreview()
    {
        if (_templateTexts == null || SelectedTemplate == null) return;   // during construction

        var links = SocialLinks
            .Where(l => !string.IsNullOrWhiteSpace(l.Name) && !string.IsNullOrWhiteSpace(l.Url))
            .GroupBy(l => l.Name.Trim())
            .ToDictionary(g => g.Key, g => g.First().Url.Trim());

        var preview = HeadlineTemplates.Render(TemplateText ?? "", HeadlineTemplates.Sample(links, (ChannelLogin ?? "").Trim()));
        TemplatePreview = preview;

        // Posts with a preview picture/video are captions (1024 characters), text posts allow 4096.
        TemplateTooLong = preview.Text.Length > 1024;
        TemplateLength = $"{preview.Text.Length} / 1024 символов (подпись под превью; без превью – до 4096)";
    }

    private static string Or(string? custom, string fallback) => string.IsNullOrWhiteSpace(custom) ? fallback : custom;

    private static string? CustomOrNull(string text, string @default) =>
        Normalize(text) == Normalize(@default) ? null : text;

    private static string Normalize(string s) => s.Replace("\r\n", "\n").Trim();

    // ---- Recording ---------------------------------------------------------------------------

    [ObservableProperty] private string _outputDirectory;
    [ObservableProperty] private string _streamQuality;
    [ObservableProperty] private EncoderOption _selectedEncoder;
    [ObservableProperty] private decimal _segmentMinutes;
    [ObservableProperty] private bool _limitRecording;
    [ObservableProperty] private decimal _maxRecordingMinutes;
    [ObservableProperty] private bool _recoverUnfinished;
    [ObservableProperty] private string _detectionResult = "";
    [ObservableProperty] private bool _isDetecting;
    [ObservableProperty] private EncoderOption _selectedEncoder720;

    public IReadOnlyList<EncoderOption> Encoder720Options { get; }
    public PresetEditorViewModel MainPreset { get; }
    public PresetEditorViewModel Preset720 { get; }

    // Choosing a specific encoder opens its preset in the editor.
    partial void OnSelectedEncoderChanged(EncoderOption value)
    {
        if (MainPreset?.Encoders.FirstOrDefault(o => o.Value == value.Value) is { } option)
            MainPreset.SelectedEncoder = option;
    }

    partial void OnSelectedEncoder720Changed(EncoderOption value)
    {
        if (Preset720?.Encoders.FirstOrDefault(o => o.Value == value.Value) is { } option)
            Preset720.SelectedEncoder = option;
    }

    private static bool AvailableOnThisOs(string encoder) =>
        encoder.EndsWith("_amf", StringComparison.Ordinal) ? OperatingSystem.IsWindows()
        : encoder.EndsWith("_vaapi", StringComparison.Ordinal) ? OperatingSystem.IsLinux()
        : true;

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
        s.Encoder720p = SelectedEncoder720.Value;
        s.EncoderArgs = MainPreset.ToSettings();
        s.EncoderArgs720p = Preset720.ToSettings();
        s.SegmentMinutes = (int)SegmentMinutes;
        s.MaxRecordingMinutes = LimitRecording ? Math.Max(1, (int)MaxRecordingMinutes) : 0;
        s.RecoverUnfinishedSessions = RecoverUnfinished;

        s.TelegramTemplates = new TelegramPostTemplates
        {
            Live = CustomOrNull(_templateTexts["live"], HeadlineTemplates.DefaultLive),
            Ended = CustomOrNull(_templateTexts["ended"], HeadlineTemplates.DefaultEnded),
            Uploaded = CustomOrNull(_templateTexts["uploaded"], HeadlineTemplates.DefaultUploaded),
            Final = CustomOrNull(_templateTexts["final"], HeadlineTemplates.DefaultFinal),
        };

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
