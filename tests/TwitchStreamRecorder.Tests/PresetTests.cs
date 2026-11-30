using TwitchStreamRecorder.Core.Platform;
using TwitchStreamRecorder.Core.Recording;

namespace TwitchStreamRecorder.Tests;

public class PresetTests
{
    public static TheoryData<string> Encoders()
    {
        var d = new TheoryData<string>();
        foreach (var p in EncoderPresets.All) d.Add(p.Encoder);
        return d;
    }

    [Theory]
    [MemberData(nameof(Encoders))]
    public void Default_presets_survive_split_and_compose(string encoder)
    {
        foreach (var args in new[] { EncoderPresets.Resolve(encoder, null, false), EncoderPresets.Resolve(encoder, null, true) })
        {
            var parts = EncoderPresets.Split(encoder, args);
            Assert.Equal(args, EncoderPresets.Compose(encoder, parts));
        }
    }

    [Fact]
    public void Split_extracts_fields()
    {
        var p = EncoderPresets.Split("hevc_nvenc", "-preset p7 -rc vbr -cq 19 -b_ref_mode middle");
        Assert.Equal(new PresetParts("p7", "19", "-rc vbr -b_ref_mode middle"), p);
        Assert.Equal("-preset p7 -rc vbr -cq 19 -b_ref_mode middle", EncoderPresets.Compose("hevc_nvenc", p));
    }

    [Fact]
    public void Fields_generate_the_string()
    {
        Assert.Equal("-preset slow -crf 20 -tune film",
            EncoderPresets.Compose("libx264", new PresetParts("slow", "20", "-tune film")));
        Assert.Equal("-crf 20", EncoderPresets.Compose("libx264", new PresetParts("", "20", "")));
    }

    [Fact]
    public void Pasted_command_names_the_encoder_and_is_stripped()
    {
        const string pasted = "-c:v hevc_qsv -preset 4 -global_quality 24";
        Assert.Equal("hevc_qsv", EncoderPresets.DetectEncoder(pasted));
        Assert.Equal(new PresetParts("4", "24", ""), EncoderPresets.Split("hevc_qsv", pasted));
    }

    [Fact]
    public void Quoted_values_keep_spaces()
    {
        Assert.Equal(["-x265-params", "a=1 b=2", "-crf", "20"], EncoderPresets.Tokenize("-x265-params \"a=1 b=2\" -crf 20"));
        Assert.Equal("-preset fast -crf 20 -x265-params \"a=1 b=2\"",
            EncoderPresets.Compose("libx265", EncoderPresets.Split("libx265", "-x265-params \"a=1 b=2\" -preset fast -crf 20")));
    }

    [Theory]
    [InlineData("hevc_nvenc", "h264_nvenc")]
    [InlineData("hevc_amf", "h264_amf")]
    [InlineData("h264_qsv", "h264_qsv")]
    [InlineData("libx265", "libx264")]
    [InlineData("copy", "libx264")]
    public void H264_twin(string encoder, string twin) => Assert.Equal(twin, EncoderPresets.H264Twin(encoder));

    [Fact]
    public void Picks_720p_encoder_from_working_ones()
    {
        Assert.Equal("h264_nvenc", EncoderDetector.Pick720pEncoder("hevc_nvenc", ["hevc_nvenc", "h264_nvenc"]));
        Assert.Equal("h264_amf", EncoderDetector.Pick720pEncoder("libx264", ["h264_amf"]));      // e.g. AMD R7 200: H.264 only
        Assert.Equal("libx264", EncoderDetector.Pick720pEncoder("hevc_qsv", ["hevc_qsv"]));
    }

    [Fact]
    public void Hardware_hevc_is_tried_before_hardware_h264()
    {
        var c = EncoderDetector.Candidates().ToList();
        Assert.Equal("hevc_nvenc", c[0]);
        Assert.True(c.IndexOf("hevc_qsv") < c.IndexOf("h264_nvenc"));
        Assert.Contains("h264_qsv", c);
    }
}
