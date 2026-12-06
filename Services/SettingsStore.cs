using System.Text.Json;
using IPTalker.Models;

namespace IPTalker.Services;

/// <summary>
/// Manages application data directory resolution and atomic JSON persistence for settings.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly object _sync = new();

    public string DataDirectory { get; }
    public string SettingsFilePath => Path.Combine(DataDirectory, "settings.json");

    public SettingsStore()
    {
        var baseDir = AppContext.BaseDirectory;
        var portableMarker = Path.Combine(baseDir, "portable.txt");
        if (File.Exists(portableMarker))
        {
            DataDirectory = baseDir;
        }
        else
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            DataDirectory = Path.Combine(appData, "IPTalker");
        }

        Directory.CreateDirectory(DataDirectory);
    }

    public AppSettings Load()
    {
        lock (_sync)
        {
            try
            {
                if (File.Exists(SettingsFilePath))
                {
                    var json = File.ReadAllText(SettingsFilePath);
                    var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                    if (loaded is not null)
                    {
                        if (loaded.DeviceId == Guid.Empty)
                            loaded.DeviceId = Guid.NewGuid();
                        if (string.IsNullOrWhiteSpace(loaded.DisplayName))
                            loaded.DisplayName = Environment.MachineName;
                        return loaded;
                    }
                }
            }
            catch
            {
                // Fallback to defaults if config file is corrupted
            }

            var defaults = new AppSettings();
            SaveInternal(defaults);
            return defaults;
        }
    }

    public void Save(AppSettings settings)
    {
        lock (_sync)
        {
            SaveInternal(settings);
        }
    }

    private void SaveInternal(AppSettings settings)
    {
        Directory.CreateDirectory(DataDirectory);
        var tempPath = SettingsFilePath + ".tmp";
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, SettingsFilePath, overwrite: true);
    }
}
