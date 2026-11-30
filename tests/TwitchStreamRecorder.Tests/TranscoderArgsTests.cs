using TwitchStreamRecorder.Core.Recording;
using Mode = TwitchStreamRecorder.Core.Recording.TranscoderService.TranscodeMode;

namespace TwitchStreamRecorder.Tests;

public class TranscoderArgsTests
{
    private static TranscoderService Make(string encoder, int segmentMinutes = 60) =>
        new(TestLog.Silent, new StreamState(), NullActivitySink.Instance, new TranscoderOptions(encoder, segmentMinutes, false, false));

    private static string Args(string encoder, Mode mode = Mode.Original, int segmentMinutes = 60) =>
        string.Join(' ', Make(encoder, segmentMinutes).BuildArgs("IN", "OUT", mode));

    [Fact]
    public void Quick_sync_preset_is_unchanged_from_v1()
    {
        Assert.Equal(
            "-y -hwaccel qsv -hwaccel_output_format qsv -extra_hw_frames 64 -i IN -c:v hevc_qsv -preset 1 -global_quality 20 " +
            "-c:a copy -f segment -segment_time 3600 -reset_timestamps 1 -segment_format mp4 -strftime 1 OUT",
            Args("hevc_qsv"));
    }

    [Fact]
    public void Cpu_preset_is_unchanged_from_v1()
    {
        Assert.Equal(
            "-y -i IN -c:v libx264 -preset faster -crf 23 " +
            "-c:a copy -f segment -segment_time 3600 -reset_timestamps 1 -segment_format mp4 -strftime 1 OUT",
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
    [InlineData("hevc_nvenc", "-c:v hevc_nvenc")]
    [InlineData("hevc_amf", "-c:v hevc_amf")]
    [InlineData("hevc_vaapi", "-c:v hevc_vaapi")]
    [InlineData("libx265", "-c:v libx265")]
    [InlineData("copy", "-c:v copy")]
    public void Other_encoders_are_selected(string encoder, string expected) =>
        Assert.Contains(expected, Args(encoder));

    [Fact]
    public void Auto_without_detection_falls_back_to_cpu() =>
        Assert.Equal("libx264", Make("auto").Encoder);

    [Fact]
    public void Segment_length_is_configurable() =>
        Assert.Contains("-segment_time 1800 ", Args("libx264", segmentMinutes: 30));
}
