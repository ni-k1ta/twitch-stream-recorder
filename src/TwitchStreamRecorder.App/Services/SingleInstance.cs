using System.IO.Pipes;

namespace TwitchStreamRecorder.App.Services;

/// <summary>
/// Allows one instance per user. A second launch asks the running one to show its window and exits.
/// Uses a named mutex plus a named pipe (a Unix domain socket on Linux).
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private static readonly string Name = $"TwitchStreamRecorder-{Environment.UserName}";

    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _cts = new();

    public bool IsFirst { get; }

    /// <summary>Raised (on a background thread) when another launch asked to show the window.</summary>
    public event Action? ActivationRequested;

    public SingleInstance()
    {
        _mutex = new Mutex(true, Name, out var createdNew);
        IsFirst = createdNew;

        if (IsFirst)
            _ = ListenAsync(_cts.Token);
    }

    /// <summary>Asks the running instance to show itself.</summary>
    public static void SignalFirstInstance()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", Name, PipeDirection.Out);
            client.Connect(2000);
            client.WriteByte(1);
        }
        catch { /* the other instance is not listening (yet) */ }
    }

    private async Task ListenAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(Name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(ct);
                if (server.ReadByte() == 1)
                    ActivationRequested?.Invoke();
            }
            catch (OperationCanceledException) { break; }
            catch
            {
                try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { break; }
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        if (IsFirst)
        {
            try { _mutex.ReleaseMutex(); } catch { /* not owned */ }
        }
        _mutex.Dispose();
    }
}
