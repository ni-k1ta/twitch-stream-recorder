using Serilog;
using TwitchStreamRecorder.Core.Recording;

namespace TwitchStreamRecorder.Core.Cleanup;

/// <summary>Deletes transcoded results (<c>result_*</c>) older than the retention period, once a day.</summary>
internal sealed class ResultCleaner(string root, TimeSpan retention, ILogger logger)
{
    private static readonly TimeSpan Period = TimeSpan.FromHours(24) + TimeSpan.FromSeconds(10);
    private readonly ILogger _log = logger.ForContext("Source", "ResultCleaner");

    public Task RunAsync(CancellationToken stop) => Task.Run(() => LoopAsync(stop), stop);

    private async Task LoopAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(Period);
        _log.Debug("Запуск мониторинга директорий с результатами (периодичность: {Period}; срок хранения: {Retention}).", Period, retention);

        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                try { CleanOnce(); }
                catch (Exception ex) { _log.Warning(ex, "Неожиданное исключение при попытке удалить директории с результатами. Ошибка:"); }
            }
        }
        catch (OperationCanceledException) { }
    }

    internal void CleanOnce()
    {
        int removed = 0;
        _log.Information("Начало сканирования директорий с результатами...");

        foreach (var session in DirectoriesManager.EnumerateSessions(root))
        {
            foreach (var info in session.EnumerateDirectories("result_*", SearchOption.TopDirectoryOnly))
            {
                if (DateTime.UtcNow - info.LastWriteTimeUtc < retention) continue;

                try
                {
                    info.Delete(recursive: true);
                    removed++;
                    _log.Information("Удалена директория с результатами {Dir} по причине истечения срока хранения.", info.FullName);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _log.Warning(ex, "Исключение при попытке удалить директорию с результатами {Dir}. Ошибка:", info.FullName);
                }
            }
        }

        _log.Information("Сканирование директорий с результатами завершено. Удалено директорий: {Removed}. Следующее сканирование в {Next}.",
                         removed, DateTime.Now.Add(Period));
    }
}
