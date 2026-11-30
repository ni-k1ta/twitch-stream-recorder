using System.Diagnostics;

namespace TwitchStreamRecorder.Core.Platform;

public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Success => ExitCode == 0;
}

/// <summary>Runs short-lived helper commands (package managers, probes) and captures their output.</summary>
public static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(string fileName, IEnumerable<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Cannot start {fileName}.");
        var stdout = proc.StandardOutput.ReadToEndAsync(ct);
        var stderr = proc.StandardError.ReadToEndAsync(ct);

        try
        {
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* already exited */ }
            throw;
        }

        return new ProcessResult(proc.ExitCode, (await stdout).Trim(), (await stderr).Trim());
    }

    /// <summary>Runs a command line through the system shell: bash on Linux/macOS, cmd on Windows.</summary>
    public static Task<ProcessResult> RunShellAsync(string command, CancellationToken ct) =>
        OperatingSystem.IsWindows()
            ? RunAsync("cmd.exe", ["/c", command], ct)
            : RunAsync("bash", ["-c", command], ct);

    /// <summary>True when the command exists in PATH.</summary>
    public static async Task<bool> CommandExistsAsync(string name, CancellationToken ct)
    {
        try
        {
            var result = OperatingSystem.IsWindows()
                ? await RunAsync("where", [name], ct).ConfigureAwait(false)
                : await RunAsync("which", [name], ct).ConfigureAwait(false);
            return result.Success;
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            return false;
        }
    }
}
