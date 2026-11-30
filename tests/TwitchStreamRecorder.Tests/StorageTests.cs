using TwitchStreamRecorder.Core.Cleanup;
using TwitchStreamRecorder.Core.Recording;

namespace TwitchStreamRecorder.Tests;

public class StorageTests
{
    private static DirectoryInfo MakeOld(string path, int daysAgo)
    {
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "f.ts"), "x");
        var info = new DirectoryInfo(path);
        info.LastWriteTimeUtc = DateTime.UtcNow.AddDays(-daysAgo);
        info.CreationTime = DateTime.Now.AddDays(-daysAgo);
        return info;
    }

    [Fact]
    public void Only_session_folders_are_enumerated()
    {
        using var root = new TempDir();
        Directory.CreateDirectory(root.Combine("channel_2025-06-14"));
        Directory.CreateDirectory(root.Combine("my_holiday_videos"));
        Directory.CreateDirectory(root.Combine("Some Folder"));

        var names = DirectoriesManager.EnumerateSessions(root.Path).Select(d => d.Name).ToList();

        Assert.Equal(["channel_2025-06-14"], names);
    }

    [Fact]
    public void Session_directory_uses_login_and_date()
    {
        using var root = new TempDir();
        var dir = DirectoriesManager.CreateSessionDirectory(root.Path, "a/b");
        Assert.Matches(@"a_b_\d{4}-\d{2}-\d{2}$", Path.GetFileName(dir));
        Assert.Single(DirectoriesManager.EnumerateSessions(root.Path));
    }

    [Fact]
    public void Buffer_cleaner_never_touches_foreign_folders()
    {
        using var root = new TempDir();
        var oldSessionBuffer = MakeOld(root.Combine("chan_2025-01-01", "buffer_10_00"), 30);
        var freshSessionBuffer = MakeOld(root.Combine("chan_2025-01-02", "buffer_10_00"), 1);
        var foreign = MakeOld(root.Combine("my_stuff", "buffer_backup"), 30);

        new BufferCleaner(root.Path, TimeSpan.FromDays(5), TestLog.Silent).CleanOnce();

        Assert.False(oldSessionBuffer.Exists && Directory.Exists(oldSessionBuffer.FullName));
        Assert.True(Directory.Exists(freshSessionBuffer.FullName));
        Assert.True(Directory.Exists(foreign.FullName));
    }

    [Fact]
    public void Result_cleaner_removes_expired_results_only()
    {
        using var root = new TempDir();
        var old = MakeOld(root.Combine("chan_2025-01-01", "result_10_00_FINISHED"), 20);
        var fresh = MakeOld(root.Combine("chan_2025-01-01", "result_12_00_FINISHED"), 2);
        var buffer = MakeOld(root.Combine("chan_2025-01-01", "buffer_10_00"), 20);

        new ResultCleaner(root.Path, TimeSpan.FromDays(10), TestLog.Silent).CleanOnce();

        Assert.False(Directory.Exists(old.FullName));
        Assert.True(Directory.Exists(fresh.FullName));
        Assert.True(Directory.Exists(buffer.FullName)); // buffers are handled by their own cleaner
    }

    [Fact]
    public void Log_cleaner_removes_old_logs()
    {
        using var dir = new TempDir();
        var oldLog = dir.Combine("chan_20250101.log");
        var newLog = dir.Combine("chan_20250601.log");
        var other = dir.Combine("settings.json");
        File.WriteAllText(oldLog, "");
        File.WriteAllText(newLog, "");
        File.WriteAllText(other, "");
        File.SetLastWriteTimeUtc(oldLog, DateTime.UtcNow.AddDays(-30));
        File.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddDays(-30));

        new LogCleaner(dir.Path, "*.log", TimeSpan.FromDays(10), TestLog.Silent).CleanOnce(CancellationToken.None);

        Assert.False(File.Exists(oldLog));
        Assert.True(File.Exists(newLog));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void Disk_guard_deletes_oldest_session_buffers_when_space_is_low()
    {
        using var root = new TempDir();
        var old = MakeOld(root.Combine("chan_2025-01-01", "buffer_10_00"), 10);
        var recent = MakeOld(root.Combine("chan_2025-01-09", "buffer_10_00"), 1);
        var foreign = MakeOld(root.Combine("archive_2024", "buffer_x"), 100);

        // Impossible minimum => always "low on space".
        new DiskSpaceGuard(root.Path, long.MaxValue, TestLog.Silent).CheckOnce();

        Assert.False(Directory.Exists(old.FullName));
        Assert.True(Directory.Exists(recent.FullName));   // newer than 3 days is kept
        Assert.True(Directory.Exists(foreign.FullName));  // not a session folder
    }
}
