using Serilog;
using TwitchStreamRecorder.Core.Recording;

namespace TwitchStreamRecorder.Core.Cleanup;

/// <summary>
/// Runs during a recording: when free space drops below the minimum, deletes the oldest raw capture
/// directories (older than 3 days) until there is enough room again.
/// </summary>
internal sealed class DiskSpaceGuard(string root, long minFreeBytes, ILogger log, TimeSpan? period = null) : IDisposable
{
    private readonly TimeSpan _period = period ?? TimeSpan.FromMinutes(15);
    private readonly ILogger _log = log.ForContext("Source", "DiskGuard");
    private readonly CancellationTokenSource _cts = new();

    public Task RunAsync() => Task.Run(LoopAsync);

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }

    private async Task LoopAsync()
    {
        _log.Information("Запуск мониторинга свободного места на диске (минимум = {Min:N0} bytes, периодичность = {Period}).", minFreeBytes, _period);

        try
        {
            while (!_cts.IsCancellationRequested)
            {
                try { CheckOnce(); }
                catch (Exception ex)
                {
                    _log.Error(ex, "Неожиданное исключение при мониторинге свободного места. Вероятно текущая запись будет прервана из-за недостатка места. Требуется ручное вмешательство. Ошибка:");
                }

                await Task.Delay(_period, _cts.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }

        _log.Information("Мониторинг свободного места на диске остановлен.");
    }

    internal void CheckOnce()
    {
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!);
        long free = drive.AvailableFreeSpace;
        if (free >= minFreeBytes) return;

        _log.Warning("Свободного места на диске ({Free:N0} bytes) меньше минимума ({Min:N0} bytes) -> удаление старых буффер-директорий…", free, minFreeBytes);

        var border = DateTime.Today.AddDays(-3);

        var buffers = DirectoriesManager.EnumerateSessions(root)
            .SelectMany(s => s.EnumerateDirectories("buffer_*", SearchOption.TopDirectoryOnly))
            .OrderBy(d => d.LastWriteTimeUtc);

        bool warnedRecent = false;

        foreach (var dir in buffers)
        {
            if (free >= minFreeBytes) break;

            if (dir.CreationTime >= border)
            {
                if (!warnedRecent)
                    _log.Warning("Буффер-директории новее {Border} не удаляются -> на диске может не хватить свободного места.", border);
                warnedRecent = true;
                continue;
            }

            try
            {
                dir.Delete(true);
                _log.Information("Удалена буффер-директория {Dir} по причине недостатка свободного места.", dir.FullName);
                free = new DriveInfo(drive.Name).AvailableFreeSpace;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Error(ex, "Не удалось удалить буффер-директорию {Dir}. Требуется ручное вмешательство. Ошибка:", dir.FullName);
            }
        }

        if (free < minFreeBytes)
            _log.Error("Свободного места всё равно недостаточно ({Free:N0} bytes). Требуется ручная очистка диска.", free);
        else
            _log.Information("Освобождено место на диске, свободно {Free:N0} bytes.", free);
    }
}
