using System.IO;
using System.Text.Json;
using Infinex.Models;

namespace Infinex.Services;

public static class SettingsService
{
    private static readonly string AppDataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "INFINEX");

    public static string SettingsFilePath => Path.Combine(AppDataFolder, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                var json = File.ReadAllText(SettingsFilePath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (settings != null)
                {
                    settings.Sensors ??= new List<SensorItem>();
                    settings.RefreshIntervalMs = Math.Clamp(settings.RefreshIntervalMs, 250, 10000);
                    if (settings.WindowOpacity > 0.90)
                        settings.WindowOpacity = 0.36;
                    settings.WindowOpacity = Math.Clamp(settings.WindowOpacity, 0.05, 0.85);
                    return settings;
                }
            }
        }
        catch
        {
            // Fall back to clean defaults if settings file is corrupted.
        }

        return new AppSettings();
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(AppDataFolder);
            var tempPath = SettingsFilePath + ".tmp";
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, SettingsFilePath, overwrite: true);
        }
        catch
        {
            // Ignore transient IO failures on exit/save.
        }
    }
}
