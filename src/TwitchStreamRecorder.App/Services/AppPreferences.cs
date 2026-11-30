using System.Text.Json;
using System.Text.Json.Serialization;

namespace TwitchStreamRecorder.App.Services;

/// <summary>Desktop-only preferences (separate from the recorder settings shared with the CLI).</summary>
public sealed class AppPreferences
{
    /// <summary>Start recording as soon as the app starts.</summary>
    public bool StartRecorderOnLaunch { get; set; } = true;

    /// <summary>The window's close button hides to the tray instead of quitting.</summary>
    public bool CloseToTray { get; set; } = true;

    /// <summary>Show raw debug entries in the log view.</summary>
    public bool VerboseLog { get; set; }

    private static string FilePath(string dataDir) => Path.Combine(dataDir, "app.json");

    public static AppPreferences Load(string dataDir)
    {
        try
        {
            var path = FilePath(dataDir);
            if (File.Exists(path))
                return JsonSerializer.Deserialize(File.ReadAllText(path), PrefsJsonContext.Default.AppPreferences) ?? new();
        }
        catch { /* fall back to defaults */ }

        return new AppPreferences();
    }

    public void Save(string dataDir)
    {
        try
        {
            Directory.CreateDirectory(dataDir);
            File.WriteAllText(FilePath(dataDir), JsonSerializer.Serialize(this, PrefsJsonContext.Default.AppPreferences));
        }
        catch { /* non-critical */ }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppPreferences))]
internal partial class PrefsJsonContext : JsonSerializerContext;
