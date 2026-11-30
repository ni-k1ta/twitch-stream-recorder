using Serilog;

namespace TwitchStreamRecorder.Core.Cleanup;

/// <summary>Deletes log files older than the retention period, once a day.</summary>
internal sealed class LogCleaner(string directory, string pattern, TimeSpan retention, ILogger logger)
{
    private static readonly TimeSpan Period = TimeSpan.FromHours(24) + TimeSpan.FromMinutes(5);
    private readonly ILogger _log = logger.ForContext("Source", "LogCleaner");

    public Task RunAsync(CancellationToken ct) => Task.Run(() => LoopAsync(ct), ct);

    private async Task LoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Period);
        _log.Debug("Запуск мониторинга устаревших лог файлов (периодичность: {Period}; срок хранения: {Retention}).", Period, retention);

        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try { CleanOnce(ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { _log.Warning(ex, "Неожиданное исключение при попытке удалить устаревшие лог файлы. Ошибка:"); }
            }
        }
        catch (OperationCanceledException) { }
    }

    internal void CleanOnce(CancellationToken ct)
    {
        int removed = 0;

        foreach (var file in Directory.EnumerateFiles(directory, pattern, SearchOption.TopDirectoryOnly))
        {
            ct.ThrowIfCancellationRequested();

            var info = new FileInfo(file);
            if (DateTime.UtcNow - info.LastWriteTimeUtc < retention) continue;

            try
            {
                info.Delete();
                removed++;
                _log.Information("Удалён старый лог файл {File}", info.Name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Warning(ex, "Не удалось удалить лог файл {File}", info.Name);
            }
        }

        _log.Information("Сканирование лог файлов завершено. Удалено файлов: {Removed}.", removed);
    }
}
