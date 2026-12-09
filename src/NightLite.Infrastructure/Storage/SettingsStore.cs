using System.Text.Json;
using NightLite.Core.Models;

namespace NightLite.Infrastructure.Storage;

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public string ConfigFilePath { get; }

    public SettingsStore(string? appDataDir = null)
    {
        string baseDir = appDataDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NightLite");

        Directory.CreateDirectory(baseDir);
        ConfigFilePath = Path.Combine(baseDir, "config.json");
    }

    public AppSettings Load()
    {
        if (!File.Exists(ConfigFilePath))
        {
            var defaults = AppSettings.CreateDefaults();
            Save(defaults);
            return defaults;
        }

        try
        {
            string json = File.ReadAllText(ConfigFilePath);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (loaded is null || loaded.Profiles.Count == 0)
            {
                var defaults = AppSettings.CreateDefaults();
                Save(defaults);
                return defaults;
            }
            loaded.ConditionalPause ??= new ConditionalPauseSettings();
            loaded.ConditionalPause.ExcludedApps ??= new List<ExcludedAppRule>();
            loaded.Brightness ??= new BrightnessSettings();
            if (loaded.EnsureBuiltInPresets())
            {
                Save(loaded);
            }
            return loaded;
        }
        catch
        {
            return AppSettings.CreateDefaults();
        }
    }

    public void Save(AppSettings settings)
    {
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        string tmp = ConfigFilePath + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, ConfigFilePath, overwrite: true);
    }

    public void ExportToFile(string filePath, AppSettings settings)
    {
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(filePath, json);
    }

    public AppSettings? ImportFromFile(string filePath)
    {
        string json = File.ReadAllText(filePath);
        var imported = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
        if (imported is null || imported.Profiles.Count == 0)
            return null;
        imported.ConditionalPause ??= new ConditionalPauseSettings();
        imported.ConditionalPause.ExcludedApps ??= new List<ExcludedAppRule>();
        imported.Brightness ??= new BrightnessSettings();
        imported.EnsureBuiltInPresets();
        return imported;
    }
}
