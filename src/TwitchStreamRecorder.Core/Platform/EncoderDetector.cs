using System.Text.RegularExpressions;
using Serilog;
using TwitchStreamRecorder.Core.Recording;

namespace TwitchStreamRecorder.Core.Platform;

/// <param name="Encoder">FFmpeg encoder that will be used, e.g. hevc_nvenc or libx264.</param>
/// <param name="Description">Human-readable choice, e.g. "NVIDIA NVENC (HEVC)".</param>
/// <param name="Gpus">Video adapters found in the system (may be empty when they can't be listed).</param>
/// <param name="Working">Hardware encoders that passed the test encode.</param>
public sealed record EncoderDetection(string Encoder, string Description, IReadOnlyList<string> Gpus, IReadOnlyList<string> Working);

/// <summary>
/// Picks the best video encoder for this machine. Every hardware encoder candidate is verified with a
/// short test encode through the installed FFmpeg, so the choice reflects what actually works
/// (GPU present + driver + FFmpeg build), not just which GPU is installed.
/// Preference: HEVC on the GPU (NVIDIA NVENC → AMD AMF on Windows / VAAPI on Linux → Intel Quick Sync), then
/// H.264 on the GPU in the same order (older GPUs, e.g. AMD GCN 1.0, only encode H.264), then the CPU (x264).
/// </summary>
public static partial class EncoderDetector
{
    public const string CpuEncoder = "libx264";

    private static readonly SemaphoreSlim Lock = new(1, 1);
    private static (string Ffmpeg, EncoderDetection Result)? _cache;

    public static string Describe(string encoder) => encoder switch
    {
        "hevc_nvenc" => "NVIDIA NVENC (HEVC)",
        "hevc_amf" => "AMD AMF (HEVC)",
        "hevc_vaapi" => "VAAPI (HEVC)",
        "hevc_qsv" => "Intel Quick Sync (HEVC)",
        "h264_nvenc" => "NVIDIA NVENC (H.264)",
        "h264_amf" => "AMD AMF (H.264)",
        "h264_vaapi" => "VAAPI (H.264)",
        "h264_qsv" => "Intel Quick Sync (H.264)",
        "libx265" => "CPU x265 (HEVC)",
        "copy" => "Без перекодирования",
        _ => "CPU x264 (H.264)"
    };

    /// <summary>Hardware encoders worth testing on this OS, in order of preference.</summary>
    public static IEnumerable<string> Candidates()
    {
        foreach (var codec in new[] { "hevc", "h264" })
        {
            yield return codec + "_nvenc";
            if (OperatingSystem.IsWindows()) yield return codec + "_amf";
            if (OperatingSystem.IsLinux() && VaapiDevice() != null) yield return codec + "_vaapi";
            yield return codec + "_qsv";
        }
    }

    /// <summary>Encoder for the 720p copy: the H.264 encoder of the detected GPU when it works, otherwise x264.</summary>
    public static string Pick720pEncoder(string mainEncoder, IReadOnlyList<string> working)
    {
        var twin = EncoderPresets.H264Twin(mainEncoder);
        if (twin != CpuEncoder && working.Contains(twin)) return twin;
        return working.FirstOrDefault(w => w.StartsWith("h264_", StringComparison.Ordinal)) ?? CpuEncoder;
    }

    /// <summary>First DRM render node, needed by VAAPI on Linux.</summary>
    public static string? VaapiDevice()
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists("/dev/dri")) return null;
        try { return Directory.EnumerateFiles("/dev/dri", "renderD*").Order(StringComparer.Ordinal).FirstOrDefault(); }
        catch { return null; }
    }

    public static async Task<EncoderDetection> DetectAsync(ILogger log, CancellationToken ct)
    {
        var ffmpeg = ToolLocator.Resolve(Tool.Ffmpeg);

        await Lock.WaitAsync(ct);
        try
        {
            if (_cache is { } c && c.Ffmpeg == ffmpeg)
                return c.Result;

            var gpus = await ListGpusAsync(ct);
            if (gpus.Count > 0)
                log.Information("Видеоадаптеры: {Gpus}", string.Join("; ", gpus));
            else
                log.Information("Видеоадаптеры не определены.");

            var working = new List<string>();
            foreach (var enc in Candidates())
            {
                if (await TestEncoderAsync(ffmpeg, enc, ct))
                    working.Add(enc);
            }

            var chosen = working.FirstOrDefault() ?? CpuEncoder;
            var result = new EncoderDetection(chosen, Describe(chosen), gpus, working);

            log.Information("Аппаратные кодировщики, прошедшие проверку: {Working}. Выбран: {Encoder}.",
                            working.Count > 0 ? string.Join(", ", working) : "нет", result.Description);

            _cache = (ffmpeg, result);
            return result;
        }
        finally
        {
            Lock.Release();
        }
    }

    /// <summary>Encodes a fraction of a second of a synthetic source; success means the encoder is usable.</summary>
    private static async Task<bool> TestEncoderAsync(string ffmpeg, string encoder, CancellationToken ct)
    {
        var args = new List<string> { "-hide_banner", "-loglevel", "error" };

        bool vaapi = encoder.EndsWith("_vaapi", StringComparison.Ordinal);
        if (vaapi)
            args.AddRange(["-vaapi_device", VaapiDevice()!]);

        args.AddRange(["-f", "lavfi", "-i", "testsrc2=size=640x360:rate=30:duration=0.5"]);

        if (vaapi)
            args.AddRange(["-vf", "format=nv12,hwupload"]);
        else
            args.AddRange(["-pix_fmt", "yuv420p"]);

        args.AddRange(["-c:v", encoder, "-f", "null", "-"]);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var result = await ProcessRunner.RunAsync(ffmpeg, args, timeout.Token);
            return result.Success;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false; // hung driver / encoder
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"(VGA compatible controller|3D controller|Display controller):\s*(?<name>.+)$", RegexOptions.Multiline)]
    private static partial Regex LspciRegex();

    /// <summary>Names of video adapters: WMI via PowerShell on Windows, lspci on Linux.</summary>
    public static async Task<IReadOnlyList<string>> ListGpusAsync(CancellationToken ct)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var r = await ProcessRunner.RunAsync("powershell",
                    ["-NoProfile", "-NonInteractive", "-Command", "(Get-CimInstance Win32_VideoController).Name"], ct);
                return r.Success ? Lines(r.StdOut) : [];
            }

            if (OperatingSystem.IsLinux())
            {
                var r = await ProcessRunner.RunAsync("lspci", [], ct);
                if (!r.Success) return [];
                return LspciRegex().Matches(r.StdOut).Select(m => m.Groups["name"].Value.Trim()).Distinct().ToList();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* tool not available */ }

        return [];
    }

    private static List<string> Lines(string s) =>
        s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList();
}
