using TwitchStreamRecorder.Core.Recording;
using Mode = TwitchStreamRecorder.Core.Recording.TranscoderService.TranscodeMode;

namespace TwitchStreamRecorder.Tests;

public class TranscoderArgsTests
{
    private static TranscoderService Make(string encoder, int segmentMinutes = 60, string encoder720 = "libx264",
                                          Dictionary<string, string>? presets = null, Dictionary<string, string>? presets720 = null) =>
        new(TestLog.Silent, new StreamState(), NullActivitySink.Instance,
            new TranscoderOptions(encoder, segmentMinutes, false, false, Encoder720p: encoder720, Presets: presets, Presets720p: presets720));

    private static string Args(string encoder, Mode mode = Mode.Original, int segmentMinutes = 60, string encoder720 = "libx264",
                               Dictionary<string, string>? presets = null, Dictionary<string, string>? presets720 = null) =>
        string.Join(' ', Make(encoder, segmentMinutes, encoder720, presets, presets720).BuildArgs("IN", "OUT", mode));

    // The quality presets are those of the original recorder; only the live container changed from MP4 to
    // Matroska (readable after a crash; remuxed to MP4 by the faststart pass).
    [Fact]
    public void Quick_sync_preset_is_unchanged_from_v1()
    {
        Assert.Equal(
            "-y -hwaccel qsv -hwaccel_output_format qsv -extra_hw_frames 64 -i IN -c:v hevc_qsv -preset 1 -global_quality 20 " +
            "-c:a copy -f segment -segment_time 3600 -reset_timestamps 1 -segment_format matroska -strftime 1 OUT",
            Args("hevc_qsv"));
    }

    [Fact]
    public void Cpu_preset_is_unchanged_from_v1()
    {
        Assert.Equal(
            "-y -i IN -c:v libx264 -preset faster -crf 23 " +
            "-c:a copy -f segment -segment_time 3600 -reset_timestamps 1 -segment_format matroska -strftime 1 OUT",
            Args("libx264"));
    }

    [Fact]
    public void P720_and_faststart_presets_are_unchanged_from_v1()
    {
        Assert.Equal(
            "-y -i IN -vf scale=-2:720 -c:v libx264 -preset fast -crf 23 " +
            "-c:a copy -f segment -segment_time 3600 -reset_timestamps 1 -segment_format mp4 -strftime 1 -movflags +faststart OUT",
            Args("hevc_qsv", Mode.P720));

        Assert.Equal("-y -i IN -map 0 -c copy -movflags +faststart OUT", Args("hevc_qsv", Mode.FastStart));
    }

    [Theory]
    [InlineData("hevc_nvenc", "-hwaccel cuda -hwaccel_output_format cuda -i IN -c:v hevc_nvenc -preset p5 -rc vbr -cq 23")]
    [InlineData("h264_nvenc", "-hwaccel cuda -hwaccel_output_format cuda -i IN -c:v h264_nvenc -preset p5 -rc vbr -cq 23")]
    [InlineData("hevc_amf", "-i IN -c:v hevc_amf -quality quality -rc cqp -qp_i 22 -qp_p 24")]
    [InlineData("h264_amf", "-i IN -c:v h264_amf -quality quality -rc cqp -qp_i 22 -qp_p 24")]
    [InlineData("h264_qsv", "-hwaccel qsv -hwaccel_output_format qsv -extra_hw_frames 64 -i IN -c:v h264_qsv -preset 1 -global_quality 20")]
    [InlineData("hevc_vaapi", "-i IN -vf format=nv12,hwupload -c:v hevc_vaapi -qp 22")]
    [InlineData("h264_vaapi", "-i IN -vf format=nv12,hwupload -c:v h264_vaapi -qp 22")]
    [InlineData("libx265", "-i IN -c:v libx265 -preset fast -crf 26")]
    [InlineData("copy", "-i IN -c:v copy -c:a")]
    public void Encoders_get_their_input_options_and_preset(string encoder, string expected) =>
        Assert.Contains(expected, Args(encoder));

    [Fact]
    public void Custom_preset_replaces_the_default()
    {
        var args = Args("libx264", presets: new() { ["libx264"] = "-preset veryfast -crf 28 -tune zerolatency", ["hevc_qsv"] = "-x" });
        Assert.Contains("-c:v libx264 -preset veryfast -crf 28 -tune zerolatency -c:a copy", args);
    }

    [Fact]
    public void P720_on_the_gpu()
    {
        Assert.Contains("-i IN -vf scale=-2:720 -c:v h264_nvenc -preset p5 -rc vbr -cq 23 -c:a copy",
            Args("hevc_nvenc", Mode.P720, encoder720: "h264_nvenc"));
        Assert.Contains("-i IN -vf scale=-2:720,format=nv12,hwupload -c:v h264_vaapi -qp 23",
            Args("hevc_vaapi", Mode.P720, encoder720: "h264_vaapi"));
        Assert.Contains("-c:v libx264 -preset medium -crf 21",
            Args("hevc_qsv", Mode.P720, presets720: new() { ["libx264"] = "-preset medium -crf 21" }));
    }

    [Fact]
    public void Auto_without_detection_falls_back_to_cpu() =>
        Assert.Equal("libx264", Make("auto").Encoder);

    [Fact]
    public void Segment_length_is_configurable() =>
        Assert.Contains("-segment_time 1800 ", Args("libx264", segmentMinutes: 30));
}
