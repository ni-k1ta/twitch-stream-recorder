using TwitchStreamRecorder.Core.Platform;

namespace TwitchStreamRecorder.Tests;

[Collection("pipeline")]
public class ToolInstallerTests
{
    /// <summary>Installs FFmpeg/Streamlink through the package manager. Opt-in: set TSR_ALLOW_INSTALL=1.</summary>
    [InstallFact]
    public async Task Installs_missing_tools()
    {
        ToolLocator.Configure(null, null);
        await new ToolInstaller(TestLog.Silent).EnsureToolsInstalledAsync(autoInstall: true, CancellationToken.None);

        Assert.NotNull(ToolLocator.Find(Tool.Ffmpeg));
        Assert.NotNull(ToolLocator.Find(Tool.Ffprobe));
        Assert.NotNull(ToolLocator.Find(Tool.Streamlink));
    }

    [Fact]
    public async Task Reports_missing_tool_when_install_is_not_allowed()
    {
        ToolLocator.Configure(Path.Combine(Path.GetTempPath(), "no-such-dir", "ffmpeg.exe"), null);
        try
        {
            var ex = await Assert.ThrowsAsync<ToolMissingException>(() =>
                new ToolInstaller(TestLog.Silent).EnsureToolsInstalledAsync(autoInstall: false, CancellationToken.None));
            Assert.Equal(Tool.Ffmpeg, ex.Tool);
        }
        finally
        {
            ToolLocator.Configure(null, null);
        }
    }
}
