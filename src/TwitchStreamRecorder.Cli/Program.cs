using TwitchStreamRecorder.Core;
using TwitchStreamRecorder.Core.Configuration;

// Headless recorder for servers (Windows / Linux). Same behaviour as the original console program:
// recorder.json next to the executable (or --config <path>), logs and data next to the config, Ctrl+C to stop.

string? configPath = null;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "-c" or "--config" when i + 1 < args.Length:
            configPath = args[++i];
            break;
        case "-h" or "--help":
            Console.WriteLine("""
                Twitch Stream Recorder (headless)

                Usage: twitch-stream-recorder [--config <path>]

                  -c, --config <path>   Settings file (default: recorder.json next to the executable)
                  -h, --help            Show this help

                See recorder.example.json for the settings format.
                """);
            return 0;
        default:
            Console.Error.WriteLine($"Unknown argument: {args[i]} (see --help)");
            return 2;
    }
}

var paths = HostPaths.ForConsole(configPath);
if (!File.Exists(paths.ConfigFile))
{
    Console.Error.WriteLine($"Config file not found: {paths.ConfigFile}");
    Console.Error.WriteLine("Copy recorder.example.json to recorder.json and fill it in.");
    return 1;
}

Console.WriteLine("Twitch auto‑recorder starting...\n");

await using var host = new RecorderHost(paths, new RecorderHostOptions { ConsoleLogging = true });

var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
RecorderState lastState = RecorderState.Stopped;

host.StatusChanged += s =>
{
    if (s.State != lastState)
    {
        lastState = s.State;
        if (s.State == RecorderState.Faulted)
            Console.Error.WriteLine($"[recorder] stopped with error:\n{s.Error}");
    }

    if (s.State is RecorderState.Stopped or RecorderState.Faulted)
        stopped.TrySetResult();
};

// Ctrl+C: stop recording and finish processing what was recorded; second Ctrl+C: abort right away.
// SIGTERM (systemd stop) aborts; unfinished recordings can be processed on the next start (RecoverUnfinishedSessions).
int interrupts = 0;
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    if (Interlocked.Increment(ref interrupts) == 1)
    {
        Console.WriteLine("Stopping: finishing processing of the recording... (press Ctrl+C again to abort)");
        _ = host.FinishAndStopAsync();
    }
    else
    {
        Console.WriteLine("Aborting...");
        _ = host.StopAsync();
    }
};

AppDomain.CurrentDomain.ProcessExit += (_, _) => host.StopAsync().Wait(TimeSpan.FromSeconds(20));

await host.StartAsync();
await stopped.Task;
await host.StopAsync();

return host.Status.State == RecorderState.Faulted ? 1 : 0;
