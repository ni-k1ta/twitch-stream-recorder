namespace TwitchStreamRecorder.Core.Cleanup;

/// <summary>Removes empty directories inside session folders once a month. Never touches the output root itself.</summary>
internal sealed class EmptyDirectoryCleaner(string root)
{
    public Task RunAsync(CancellationToken ct) => Task.Run(() => LoopAsync(ct), ct);

    private async Task LoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromDays(30));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                foreach (var session in Recording.DirectoriesManager.EnumerateSessions(root))
                    CleanDir(session.FullName);
            }
        }
        catch (OperationCanceledException) { }
    }

    private static void CleanDir(string dir)
    {
        try
        {
            foreach (var sub in Directory.EnumerateDirectories(dir))
                CleanDir(sub);

            if (!Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir, recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* in use; next time */ }
    }
}
