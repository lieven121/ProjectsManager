using System.Text.Json;
using System.Text.Json.Serialization;
using ProjectsManager.Core.Models;

namespace ProjectsManager.Core;

/// <summary>Loads and saves <see cref="AppSettings"/> as JSON.</summary>
public sealed class SettingsStore(string filePath)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>%APPDATA%\ProjectsManager\settings.json, or the file named by PROJECTSMANAGER_SETTINGS (for test runs).</summary>
    public static string DefaultPath =>
        Environment.GetEnvironmentVariable("PROJECTSMANAGER_SETTINGS") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ProjectsManager", "settings.json");

    public string FilePath { get; } = filePath;

    public AppSettings Load()
    {
        if (!File.Exists(FilePath)) return AppSettings.CreateDefault();
        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Options) ?? AppSettings.CreateDefault();
            // Keep the dictionary case-insensitive after deserializing.
            settings.Projects = new Dictionary<string, ProjectOverride>(settings.Projects, StringComparer.OrdinalIgnoreCase);
            return settings;
        }
        catch (JsonException)
        {
            // Keep the broken file for inspection and start from defaults.
            File.Copy(FilePath, FilePath + ".broken", overwrite: true);
            return AppSettings.CreateDefault();
        }
    }

    public void Save(AppSettings settings)
    {
        FileUtil.WriteAllTextAtomic(FilePath, JsonSerializer.Serialize(settings, Options));
    }
}
