using System.Text.Json;

namespace TwitchStreamRecorder.Core.Configuration;

/// <summary>Loads and atomically saves <see cref="RecorderSettings"/> to a JSON file.</summary>
public sealed class SettingsStore(string path)
{
    private readonly object _lock = new();

    public string FilePath { get; } = Path.GetFullPath(path);

    public bool Exists => File.Exists(FilePath);

    /// <summary>Loads the settings; returns defaults when the file does not exist.</summary>
    public RecorderSettings Load()
    {
        lock (_lock)
        {
            if (!File.Exists(FilePath))
                return new RecorderSettings();

            try
            {
                var json = File.ReadAllText(FilePath);
                if (string.IsNullOrWhiteSpace(json))
                    return new RecorderSettings();

                return JsonSerializer.Deserialize(json, SettingsJsonContext.Default.RecorderSettings)
                       ?? throw new InvalidDataException("The settings file is empty or malformed.");
            }
            catch (JsonException je)
            {
                throw new InvalidDataException($"Cannot parse {FilePath}: {je.Message}", je);
            }
        }
    }

    public void Save(RecorderSettings settings)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);

            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, SettingsJsonContext.Default.RecorderSettings));

            if (File.Exists(FilePath))
                File.Replace(tmp, FilePath, null);
            else
                File.Move(tmp, FilePath);
        }
    }
}
