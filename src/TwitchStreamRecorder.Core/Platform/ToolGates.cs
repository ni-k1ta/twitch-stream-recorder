namespace TwitchStreamRecorder.Core.Platform;

/// <summary>
/// A "barrier" for an external tool: recording/transcoding hold it while they run,
/// the updater holds it while upgrading the tool, so the two never overlap.
/// </summary>
public sealed class ToolGate : IDisposable
{
    private readonly SemaphoreSlim _sem = new(1, 1);

    public async Task<IAsyncDisposable> AcquireAsync(CancellationToken ct)
    {
        await _sem.WaitAsync(ct).ConfigureAwait(false);
        return new Releaser(_sem);
    }

    private sealed class Releaser(SemaphoreSlim s) : IAsyncDisposable
    {
        private int _released;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                s.Release();
            return ValueTask.CompletedTask;
        }
    }

    public void Dispose() => _sem.Dispose();
}

public static class ToolGates
{
    public static readonly ToolGate Ffmpeg = new();
    public static readonly ToolGate Streamlink = new();
}
