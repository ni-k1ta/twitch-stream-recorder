using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TwitchStreamRecorder.Core.Platform;
using TwitchStreamRecorder.Core.Recording;

namespace TwitchStreamRecorder.App.ViewModels;

/// <summary>
/// Edits the quality preset of one encoder at a time, either as fields (speed, quality, other options) or as a
/// single FFmpeg options string; the two views are kept in sync. Edits of every encoder are remembered.
/// </summary>
public sealed partial class PresetEditorViewModel : ObservableObject
{
    private readonly bool _p720;
    private readonly Dictionary<string, string> _custom = [];
    private bool _syncing;

    public IReadOnlyList<EncoderOption> Encoders { get; }

    public PresetEditorViewModel(IEnumerable<string> encoders, IReadOnlyDictionary<string, string> saved, string initialEncoder, bool p720)
    {
        _p720 = p720;
        Encoders = encoders.Select(e => new EncoderOption(e, $"{EncoderDetector.Describe(e)}  —  {e}")).ToList();

        foreach (var (enc, args) in saved)
            if (!string.IsNullOrWhiteSpace(args)) _custom[enc] = args.Trim();

        _selectedEncoder = Encoders.FirstOrDefault(o => o.Value == initialEncoder) ?? Encoders[0];
        Load();
    }

    [ObservableProperty] private EncoderOption _selectedEncoder;
    [ObservableProperty] private string _speed = "";
    [ObservableProperty] private string _quality = "";
    [ObservableProperty] private string _extra = "";
    [ObservableProperty] private string _args = "";
    [ObservableProperty] private IReadOnlyList<string> _speedValues = [];
    [ObservableProperty] private string _speedLabel = "";
    [ObservableProperty] private string _qualityLabel = "";
    [ObservableProperty] private string _qualityHint = "";
    [ObservableProperty] private bool _hasSpeed;
    [ObservableProperty] private bool _hasQuality;
    [ObservableProperty] private string _defaultArgs = "";
    [ObservableProperty] private bool _isCustom;

    private EncoderPreset? Preset => EncoderPresets.Find(SelectedEncoder.Value);

    partial void OnSelectedEncoderChanged(EncoderOption value) => Load();

    private void Load()
    {
        var preset = Preset;
        _syncing = true;
        try
        {
            SpeedValues = preset?.SpeedValues ?? [];
            HasSpeed = preset?.SpeedOption != null;
            HasQuality = preset?.QualityOption != null;
            SpeedLabel = preset?.SpeedOption is { } so ? $"Скорость ({so})" : "";
            QualityLabel = preset?.QualityOption is { } qo ? $"Качество ({qo})" : "";
            QualityHint = preset?.QualityHint ?? "";
            DefaultArgs = EncoderPresets.Resolve(SelectedEncoder.Value, null, _p720);
        }
        finally { _syncing = false; }

        var args = _custom.TryGetValue(SelectedEncoder.Value, out var custom) ? custom : DefaultArgs;
        if (Args == args) OnArgsChanged(args);   // same text as the previous encoder: still re-split for this one
        else Args = args;
    }

    // string -> fields
    partial void OnArgsChanged(string value)
    {
        if (_syncing) return;

        // A pasted command naming another encoder switches the editor to it.
        if (EncoderPresets.DetectEncoder(value) is { } named && named != SelectedEncoder.Value
            && Encoders.FirstOrDefault(o => o.Value == named) is { } other)
        {
            _custom[named] = EncoderPresets.Compose(named, EncoderPresets.Split(named, value));
            SelectedEncoder = other;
            return;
        }

        var parts = EncoderPresets.Split(SelectedEncoder.Value, value);
        _syncing = true;
        try
        {
            Speed = parts.Speed;
            Quality = parts.Quality;
            Extra = parts.Extra;
        }
        finally { _syncing = false; }

        // Stored without "-c:v <encoder>" (the transcoder adds it); the text box keeps what was typed.
        Remember(EncoderDetectorSafeCompose(parts, value));
    }

    private string EncoderDetectorSafeCompose(PresetParts parts, string typed) =>
        EncoderPresets.DetectEncoder(typed) == null ? typed : EncoderPresets.Compose(SelectedEncoder.Value, parts);

    // fields -> string
    partial void OnSpeedChanged(string value) => FromFields();
    partial void OnQualityChanged(string value) => FromFields();
    partial void OnExtraChanged(string value) => FromFields();

    private void FromFields()
    {
        if (_syncing) return;

        var composed = EncoderPresets.Compose(SelectedEncoder.Value, new PresetParts(Speed ?? "", Quality ?? "", Extra ?? ""));
        _syncing = true;
        try { Args = composed; }
        finally { _syncing = false; }

        Remember(composed);
    }

    private void Remember(string value)
    {
        var normalized = string.Join(' ', EncoderPresets.Tokenize(value));
        if (normalized == string.Join(' ', EncoderPresets.Tokenize(DefaultArgs)))
            _custom.Remove(SelectedEncoder.Value);
        else
            _custom[SelectedEncoder.Value] = value.Trim();

        IsCustom = _custom.ContainsKey(SelectedEncoder.Value);
    }

    [RelayCommand]
    private void Reset()
    {
        _custom.Remove(SelectedEncoder.Value);
        if (Args == DefaultArgs) OnArgsChanged(DefaultArgs);
        else Args = DefaultArgs;
    }

    /// <summary>Custom presets only (encoders left at the default are not stored).</summary>
    public Dictionary<string, string> ToSettings() => new(_custom);
}
