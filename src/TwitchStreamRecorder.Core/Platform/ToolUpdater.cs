using System.Diagnostics;
using Serilog;

namespace TwitchStreamRecorder.Core.Platform;

/// <summary>
/// Background updater for FFmpeg / Streamlink. Checks periodically and upgrades only when the tool is
/// not running; while upgrading it holds the tool's <see cref="ToolGate"/>, so new recordings/transcodes wait.
/// Linux: apt (or pip for Streamlink). Windows: winget, falling back to Chocolatey.
/// </summary>
public sealed class ToolUpdater(Tool tool, ToolGate gate, TimeSpan checkEvery, TimeSpan retryDelay, ILogger log, bool usePip = false)
{
    // winget exit code: "No applicable update found" / "No installed package found matching input criteria".
    private const int WingetNoUpdate = unchecked((int)0x8A15002B);
    private const int WingetNotInstalled = unchecked((int)0x8A150014);

    private readonly ILogger _log = log.ForContext("Source", $"{ToolLocator.FileName(tool)}Updater");
    private readonly string _name = ToolLocator.FileName(tool);

    private (string Winget, string Apt, string Choco) Package => tool switch
    {
        Tool.Ffmpeg => ("Gyan.FFmpeg", "ffmpeg", "ffmpeg"),
        _ => ("Streamlink.Streamlink", "streamlink", "streamlink")
    };

    public Task RunAsync(CancellationToken ct) => Task.Run(() => LoopAsync(ct), ct);

    private async Task LoopAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
        {
            _log.Warning("Автообновление {Tool} не поддерживается на этой ОС.", _name);
            return;
        }

        using var timer = new PeriodicTimer(checkEvery);
        _log.Information("Запуск мониторинга обновлений для {Tool} (периодичность: {Period}).", _name, checkEvery);

        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    if (!await CheckAndUpdateAsync(ct).ConfigureAwait(false))
                        return; // tool is not managed by a package manager we can use
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    _log.Error(ex, "Неожиданная ошибка в цикле обновления {Tool}. Ошибка:", _name);
                }
            }
        }
        catch (OperationCanceledException) { /* app stopping */ }
    }

    /// <returns><c>false</c> when updates can't be managed and the loop should stop.</returns>
    private async Task<bool> CheckAndUpdateAsync(CancellationToken ct)
    {
        _log.Information("Проверка наличия обновлений для {Tool}...", _name);

        if (OperatingSystem.IsLinux())
        {
            var check = usePip
                ? await ProcessRunner.RunShellAsync("python3 -m pip list --outdated 2>/dev/null | grep '^streamlink' || true", ct).ConfigureAwait(false)
                : await ProcessRunner.RunShellAsync($"apt list --upgradeable 2>/dev/null | grep -E '^{Package.Apt}/' || true", ct).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(check.StdOut))
            {
                _log.Information("Нет новых версий для {Tool}.", _name);
                return true;
            }

            _log.Information("Обнаружено обновление для {Tool}.", _name);
            await WaitUntilIdleAsync(ct).ConfigureAwait(false);

            await using var _ = await gate.AcquireAsync(ct).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);

            var cmd = usePip
                ? "python3 -m pip install --upgrade streamlink"
                : $"sudo apt-get update && sudo apt-get install -y {Package.Apt}";

            var result = await ProcessRunner.RunShellAsync(cmd, ct).ConfigureAwait(false);
            LogResult(result);
            ToolLocator.Invalidate();
            return true;
        }

        // Windows
        if (await ProcessRunner.CommandExistsAsync("winget", ct).ConfigureAwait(false))
        {
            await WaitUntilIdleAsync(ct).ConfigureAwait(false);
            await using var _ = await gate.AcquireAsync(ct).ConfigureAwait(false);

            var result = await ProcessRunner.RunAsync("winget",
                ["upgrade", "--id", Package.Winget, "-e", "--silent", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"],
                ct).ConfigureAwait(false);

            switch (result.ExitCode)
            {
                case WingetNoUpdate:
                    _log.Information("Нет новых версий для {Tool}.", _name);
                    return true;
                case WingetNotInstalled:
                    _log.Information("{Tool} установлена не через winget – автообновление отключено.", _name);
                    return false;
                default:
                    LogResult(result);
                    ToolLocator.Invalidate();
                    return true;
            }
        }

        if (await ProcessRunner.CommandExistsAsync("choco", ct).ConfigureAwait(false))
        {
            await WaitUntilIdleAsync(ct).ConfigureAwait(false);
            await using var _ = await gate.AcquireAsync(ct).ConfigureAwait(false);

            var result = await ProcessRunner.RunAsync("choco", ["upgrade", Package.Choco, "-y"], ct).ConfigureAwait(false);
            LogResult(result);
            ToolLocator.Invalidate();
            return true;
        }

        _log.Information("Ни winget, ни choco не найдены – автообновление {Tool} отключено.", _name);
        return false;
    }

    private async Task WaitUntilIdleAsync(CancellationToken ct)
    {
        while (Process.GetProcessesByName(_name).Length > 0)
        {
            _log.Warning("Найден запущенный процесс {Tool} – откладываем обновление на {Delay}.", _name, retryDelay);
            await Task.Delay(retryDelay, ct).ConfigureAwait(false);
        }
    }

    private void LogResult(ProcessResult result)
    {
        if (result.Success)
            _log.Information("{Tool} обновлена успешно.", _name);
        else
            _log.Warning("Обновление {Tool} завершилось с кодом {Code}: {Err}", _name, result.ExitCode,
                         string.IsNullOrEmpty(result.StdErr) ? result.StdOut : result.StdErr);
    }
}
