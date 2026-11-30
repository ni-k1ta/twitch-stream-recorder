using Serilog;
using TwitchStreamRecorder.Core;
using TwitchStreamRecorder.Core.Configuration;
using TwitchStreamRecorder.Core.Logging;

namespace TwitchStreamRecorder.Tests;

public class HostTests
{
    [Fact]
    public async Task Invalid_settings_fault_and_stay_faulted_after_stop()
    {
        using var dir = new TempDir();
        var paths = HostPaths.ForConsole(dir.Combine("recorder.json"));
        new SettingsStore(paths.ConfigFile).Save(new RecorderSettings { ChannelLogin = "x" });

        await using var host = new RecorderHost(paths);
        var states = new List<RecorderState>();
        host.StatusChanged += s => { lock (states) states.Add(s.State); };

        await host.StartAsync();
        await host.Completion;
        await host.StopAsync();

        Assert.Equal(RecorderState.Faulted, host.Status.State);
        Assert.Contains("Client ID", host.Status.Error);
        Assert.False(host.IsRunning);
        lock (states) Assert.DoesNotContain(RecorderState.Stopping, states);
    }

    [Fact]
    public void Log_buffer_renders_strings_without_quotes()
    {
        var buffer = new LogBuffer(capacity: 2);
        using var log = new LoggerConfiguration().WriteTo.Sink(buffer).CreateLogger();

        log.ForContext("Source", "Test").Information("{Tool} найдена: {Path}", "ffmpeg", @"C:\bin\ffmpeg.exe");
        log.Information("second");
        log.Information("third");

        var entries = buffer.Snapshot();
        Assert.Equal(2, entries.Count);                      // ring buffer capacity
        Assert.Equal("second", entries[0].Message);

        buffer.Clear();
        log.ForContext("Source", "Test").Information("{Tool} найдена: {Path}", "ffmpeg", @"C:\bin\ffmpeg.exe");
        var e = Assert.Single(buffer.Snapshot());
        Assert.Equal(@"ffmpeg найдена: C:\bin\ffmpeg.exe", e.Message);
        Assert.Equal("Test", e.Source);
    }
}
