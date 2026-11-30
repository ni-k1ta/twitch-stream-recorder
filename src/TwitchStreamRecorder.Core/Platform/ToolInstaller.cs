using Serilog;

namespace TwitchStreamRecorder.Core.Platform;

/// <summary>
/// Makes sure FFmpeg and Streamlink are available, installing them through the platform's package
/// manager when allowed: apt on Linux, winget (or Chocolatey) on Windows.
/// </summary>
public sealed class ToolInstaller(ILogger log)
{
    private readonly ILogger _log = log.ForContext("Source", "ToolInstaller");

    // winget package IDs / apt package names / choco package names
    private static (string Winget, string Apt, string Choco) PackageOf(Tool tool) => tool switch
    {
        Tool.Ffmpeg => ("Gyan.FFmpeg", "ffmpeg", "ffmpeg"),
        Tool.Streamlink => ("Streamlink.Streamlink", "streamlink", "streamlink"),
        _ => throw new ArgumentOutOfRangeException(nameof(tool))
    };

    /// <summary>Checks both tools; throws <see cref="ToolMissingException"/> when one is unavailable.</summary>
    public async Task EnsureToolsInstalledAsync(bool autoInstall, CancellationToken ct)
    {
        _log.Information("Проверка наличия сторонних программ (ffmpeg и streamlink)...");

        await EnsureAsync(Tool.Ffmpeg, ToolGates.Ffmpeg, autoInstall, ct).ConfigureAwait(false);
        await EnsureAsync(Tool.Streamlink, ToolGates.Streamlink, autoInstall, ct).ConfigureAwait(false);
    }

    private async Task EnsureAsync(Tool tool, ToolGate gate, bool autoInstall, CancellationToken ct)
    {
        var name = ToolLocator.FileName(tool);
        var path = ToolLocator.Find(tool);
        if (path != null)
        {
            _log.Information("{Tool} найдена: {Path}", name, path);
            return;
        }

        if (!autoInstall)
            throw new ToolMissingException(tool, $"{name} не найдена. Установите её или укажите путь в настройках.");

        _log.Warning("{Tool} не найдена – установка...", name);

        await using (await gate.AcquireAsync(ct).ConfigureAwait(false))
            await InstallAsync(tool, ct).ConfigureAwait(false);

        ToolLocator.Invalidate();
        path = ToolLocator.Find(tool);

        if (path == null)
            throw new ToolMissingException(tool, $"{name} установлена, но исполняемый файл не найден. Перезапустите приложение или укажите путь в настройках.");

        _log.Information("{Tool} установлена: {Path}", name, path);
    }

    private async Task InstallAsync(Tool tool, CancellationToken ct)
    {
        var pkg = PackageOf(tool);
        var name = ToolLocator.FileName(tool);

        if (OperatingSystem.IsLinux())
        {
            await RunCheckedAsync(() => ProcessRunner.RunShellAsync($"sudo apt-get update && sudo apt-get install -y {pkg.Apt}", ct),
                                  $"apt-get install {pkg.Apt}").ConfigureAwait(false);
        }
        else if (OperatingSystem.IsWindows())
        {
            if (await ProcessRunner.CommandExistsAsync("winget", ct).ConfigureAwait(false))
            {
                await RunCheckedAsync(() => ProcessRunner.RunAsync("winget",
                    ["install", "--id", pkg.Winget, "-e", "--silent", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"], ct),
                    $"winget install {pkg.Winget}").ConfigureAwait(false);
            }
            else if (await ProcessRunner.CommandExistsAsync("choco", ct).ConfigureAwait(false))
            {
                await RunCheckedAsync(() => ProcessRunner.RunAsync("choco", ["install", pkg.Choco, "-y"], ct),
                                      $"choco install {pkg.Choco}").ConfigureAwait(false);
            }
            else
            {
                throw new ToolMissingException(tool, $"Невозможно установить {name} автоматически – не найдены ни winget, ни choco. Установите вручную.");
            }
        }
        else
        {
            throw new ToolMissingException(tool, $"Автоматическая установка {name} не поддерживается на этой ОС. Установите вручную.");
        }
    }

    private async Task RunCheckedAsync(Func<Task<ProcessResult>> run, string what)
    {
        _log.Information("Выполнение: {Cmd}...", what);
        var result = await run().ConfigureAwait(false);

        if (result.Success)
        {
            _log.Information("Команда \"{Cmd}\" выполнена успешно.", what);
            return;
        }

        _log.Error("{Cmd} FAILED (code {Code})\n{Err}", what, result.ExitCode, string.IsNullOrEmpty(result.StdErr) ? result.StdOut : result.StdErr);
        throw new InvalidOperationException($"{what} завершилась с кодом {result.ExitCode}.");
    }
}

public sealed class ToolMissingException(Tool tool, string message) : Exception(message)
{
    public Tool Tool { get; } = tool;
}
