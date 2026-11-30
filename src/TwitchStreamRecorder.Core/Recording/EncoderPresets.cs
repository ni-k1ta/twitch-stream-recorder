using System.Text;

namespace TwitchStreamRecorder.Core.Recording;

/// <summary>
/// Describes how the quality of one FFmpeg encoder is tuned: which option sets the speed/quality trade-off,
/// which one sets the quality level, and the default parameters.
/// </summary>
/// <param name="SpeedOption">Option of the speed preset, e.g. <c>-preset</c>; null when the encoder has none.</param>
/// <param name="QualityOption">Option of the quality level, e.g. <c>-crf</c>; null when the encoder has none.</param>
/// <param name="QualityHint">What the quality number means, for the UI.</param>
public sealed record EncoderPreset(
    string Encoder,
    string? SpeedOption,
    IReadOnlyList<string> SpeedValues,
    string? QualityOption,
    string QualityHint,
    string DefaultArgs,
    string Default720pArgs);

/// <summary>The three parts of a preset string the settings UI edits separately.</summary>
public sealed record PresetParts(string Speed, string Quality, string Extra);

/// <summary>
/// Quality presets of the supported encoders. A preset is the part of the FFmpeg command after
/// <c>-c:v &lt;encoder&gt;</c> (e.g. <c>-preset faster -crf 23</c>); input, hardware decoding, audio and
/// segmenting options are added by the transcoder and are not part of it.
/// The defaults are the presets of the original recorder.
/// </summary>
public static class EncoderPresets
{
    private static readonly string[] X26xSpeeds =
        ["ultrafast", "superfast", "veryfast", "faster", "fast", "medium", "slow", "slower", "veryslow"];

    private static readonly string[] NvencSpeeds = ["p1", "p2", "p3", "p4", "p5", "p6", "p7"];
    private static readonly string[] QsvSpeeds = ["1", "2", "3", "4", "5", "6", "7"];
    private static readonly string[] AmfSpeeds = ["speed", "balanced", "quality"];

    private const string CrfHint = "CRF: меньше — лучше качество и больше файл (обычно 18–28)";
    private const string CqHint = "CQ: меньше — лучше качество и больше файл (обычно 19–28)";
    private const string QpHint = "QP: меньше — лучше качество и больше файл (обычно 18–28)";
    private const string QsvHint = "ICQ: меньше — лучше качество и больше файл (обычно 18–28)";

    public static IReadOnlyList<EncoderPreset> All { get; } =
    [
        new("hevc_nvenc", "-preset", NvencSpeeds, "-cq", CqHint, "-preset p5 -rc vbr -cq 23", "-preset p5 -rc vbr -cq 23"),
        new("hevc_amf", "-quality", AmfSpeeds, "-qp_i", QpHint, "-quality quality -rc cqp -qp_i 22 -qp_p 24", "-quality quality -rc cqp -qp_i 22 -qp_p 24"),
        new("hevc_vaapi", null, [], "-qp", QpHint, "-qp 22", "-qp 23"),
        new("hevc_qsv", "-preset", QsvSpeeds, "-global_quality", QsvHint, "-preset 1 -global_quality 20", "-preset 1 -global_quality 23"),
        new("h264_nvenc", "-preset", NvencSpeeds, "-cq", CqHint, "-preset p5 -rc vbr -cq 23", "-preset p5 -rc vbr -cq 23"),
        new("h264_amf", "-quality", AmfSpeeds, "-qp_i", QpHint, "-quality quality -rc cqp -qp_i 22 -qp_p 24", "-quality quality -rc cqp -qp_i 22 -qp_p 24"),
        new("h264_vaapi", null, [], "-qp", QpHint, "-qp 22", "-qp 23"),
        new("h264_qsv", "-preset", QsvSpeeds, "-global_quality", QsvHint, "-preset 1 -global_quality 20", "-preset 1 -global_quality 23"),
        new("libx264", "-preset", X26xSpeeds, "-crf", CrfHint, "-preset faster -crf 23", "-preset fast -crf 23"),
        new("libx265", "-preset", X26xSpeeds, "-crf", CrfHint, "-preset fast -crf 26", "-preset fast -crf 26"),
    ];

    /// <summary>Encoders that can produce the 720p copy (H.264, which every Telegram client plays).</summary>
    public static IReadOnlyList<string> Encoders720p { get; } = ["h264_nvenc", "h264_amf", "h264_vaapi", "h264_qsv", "libx264"];

    public static EncoderPreset? Find(string encoder) => All.FirstOrDefault(p => p.Encoder == encoder);

    public static bool IsHardware(string encoder) =>
        encoder.EndsWith("_nvenc", StringComparison.Ordinal) || encoder.EndsWith("_amf", StringComparison.Ordinal) ||
        encoder.EndsWith("_vaapi", StringComparison.Ordinal) || encoder.EndsWith("_qsv", StringComparison.Ordinal);

    /// <summary>The H.264 encoder of the same hardware family (hevc_nvenc → h264_nvenc); libx264 for CPU encoders.</summary>
    public static string H264Twin(string encoder)
    {
        if (!IsHardware(encoder)) return "libx264";
        var family = encoder[(encoder.IndexOf('_') + 1)..];
        return "h264_" + family;
    }

    /// <summary>The effective preset string: the user's override, or the default.</summary>
    public static string Resolve(string encoder, IReadOnlyDictionary<string, string>? overrides, bool p720)
    {
        if (overrides != null && overrides.TryGetValue(encoder, out var custom) && !string.IsNullOrWhiteSpace(custom))
            return custom.Trim();

        var preset = Find(encoder);
        return preset == null ? "" : p720 ? preset.Default720pArgs : preset.DefaultArgs;
    }

    // ---- string <-> fields --------------------------------------------------------------------

    /// <summary>
    /// Splits a preset string into speed, quality and the remaining options. Also accepts a pasted
    /// command fragment: <c>-c:v</c>/<c>-codec:v</c>/<c>-vcodec</c> with its value is removed (see
    /// <see cref="DetectEncoder"/>).
    /// </summary>
    public static PresetParts Split(string encoder, string args)
    {
        var preset = Find(encoder);
        var tokens = Tokenize(args);
        string speed = "", quality = "";
        var extra = new List<string>();

        for (int i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            bool hasValue = i + 1 < tokens.Count;

            if (t is "-c:v" or "-codec:v" or "-vcodec" && hasValue) { i++; continue; }
            if (preset?.SpeedOption != null && t == preset.SpeedOption && hasValue && speed == "") { speed = tokens[++i]; continue; }
            if (preset?.QualityOption != null && t == preset.QualityOption && hasValue && quality == "") { quality = tokens[++i]; continue; }

            extra.Add(t);
        }

        return new PresetParts(speed, quality, Join(extra));
    }

    /// <summary>Builds the preset string from the fields (speed first, then quality, then the rest).</summary>
    public static string Compose(string encoder, PresetParts parts)
    {
        var preset = Find(encoder);
        var tokens = new List<string>();

        if (preset?.SpeedOption != null && !string.IsNullOrWhiteSpace(parts.Speed))
            tokens.AddRange([preset.SpeedOption, parts.Speed.Trim()]);

        // Extra options keep their place relative to each other; quality goes right before them unless the
        // encoder needs rate-control options first (-rc ... -cq), which live in Extra.
        var extra = Tokenize(parts.Extra);
        var qualityTokens = preset?.QualityOption != null && !string.IsNullOrWhiteSpace(parts.Quality)
            ? new[] { preset.QualityOption, parts.Quality.Trim() }
            : [];

        int rc = extra.IndexOf("-rc");
        if (rc >= 0 && rc + 1 < extra.Count)
        {
            tokens.AddRange(extra.Take(rc + 2));
            tokens.AddRange(qualityTokens);
            tokens.AddRange(extra.Skip(rc + 2));
        }
        else
        {
            tokens.AddRange(qualityTokens);
            tokens.AddRange(extra);
        }

        return Join(tokens);
    }

    /// <summary>The encoder named in a pasted string (<c>-c:v hevc_nvenc</c>), if any.</summary>
    public static string? DetectEncoder(string args)
    {
        var tokens = Tokenize(args);
        for (int i = 0; i + 1 < tokens.Count; i++)
            if (tokens[i] is "-c:v" or "-codec:v" or "-vcodec")
                return tokens[i + 1];
        return null;
    }

    /// <summary>Splits on whitespace; double quotes group a value with spaces (quotes are removed).</summary>
    public static List<string> Tokenize(string? s)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(s)) return result;

        var sb = new StringBuilder();
        bool quoted = false, any = false;

        foreach (var c in s)
        {
            if (c == '"') { quoted = !quoted; any = true; continue; }
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any) result.Add(sb.ToString());
                sb.Clear();
                any = false;
                continue;
            }
            sb.Append(c);
            any = true;
        }

        if (any) result.Add(sb.ToString());
        return result;
    }

    private static string Join(IEnumerable<string> tokens) =>
        string.Join(' ', tokens.Select(t => t.Length == 0 || t.Any(char.IsWhiteSpace) ? $"\"{t}\"" : t));
}
