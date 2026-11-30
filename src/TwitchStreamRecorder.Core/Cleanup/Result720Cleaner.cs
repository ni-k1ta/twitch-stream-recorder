using Serilog;
using TwitchStreamRecorder.Core.Recording;

namespace TwitchStreamRecorder.Core.Cleanup;

/// <summary>
/// Removes leftover 720p directories (they are normally deleted right after upload; this catches
/// failed uploads). Started after each 720p pass for a limited number of cycles.
/// </summary>
internal sealed class Result720Cleaner(string root, TimeSpan retention, ILogger logger) : IAsyncDisposable
{
    private static readonly TimeSpan Period = TimeSpan.FromHours(5);

    private readonly ILogger _log = logger.ForContext("Source", "Result720Cleaner");
    private readonly object _sync = new();
    private CancellationTokenSource? _loopCts;
    private Task? _worker;

    public bool IsRunning
    {
        get { lock (_sync) return _worker is { IsCompleted: false }; }
    }

    /// <summary>Starts the loop for <paramref name="cycles"/> iterations (null = until stopped). No-op when already running.</summary>
    public Task StartAsync(int? cycles = null)
    {
        lock (_sync)
        {
            if (IsRunning) return _worker!;

            _loopCts = new CancellationTokenSource();
            var token = _loopCts.Token;
            _worker = Task.Run(() => LoopAsync(cycles, token));
            return _worker;
        }
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        Task? worker;
        lock (_sync)
        {
            (cts, worker) = (_loopCts, _worker);
            (_loopCts, _worker) = (null, null);
        }

        if (cts is null) return;

        cts.Cancel();
        try { if (worker != null) await worker.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        finally { cts.Dispose(); }
    }

    private async Task LoopAsync(int? maxCycles, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Period);
        _log.Information("Запуск мониторинга директорий 720p (периодичность: {Period}; срок хранения: {Retention}; циклов: {Cycles}).",
                         Period, retention, maxCycles?.ToString() ?? "∞");

        int done = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try { CleanOnce(ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { _log.Warning(ex, "Неожиданное исключение при попытке удалить директории 720p. Ошибка:"); }

                if (maxCycles is not null && ++done >= maxCycles)
                {
                    _log.Information("Достигнут лимит {Done}/{Max} циклов – мониторинг 720p остановлен.", done, maxCycles);
                    break;
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    internal void CleanOnce(CancellationToken ct)
    {
        int removed = 0;

        foreach (var session in DirectoriesManager.EnumerateSessions(root))
        foreach (var result in session.EnumerateDirectories("result_*", SearchOption.TopDirectoryOnly))
        foreach (var info in result.EnumerateDirectories("720*", SearchOption.TopDirectoryOnly))
        {
            ct.ThrowIfCancellationRequested();
            if (DateTime.UtcNow - info.LastWriteTimeUtc < retention) continue;

            try
            {
                info.Delete(recursive: true);
                removed++;
                _log.Information("Удалена директория 720p {Dir} по причине истечения срока хранения.", info.FullName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Warning(ex, "Исключение при попытке удалить директорию 720p {Dir}. Ошибка:", info.FullName);
            }
        }

        _log.Information("Сканирование директорий 720p завершено. Удалено: {Removed}.", removed);
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}
