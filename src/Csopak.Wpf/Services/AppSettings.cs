using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Csopak.Wpf.Services;

public static class AppSettings
{
    private const string FileName = "app-settings.json";

    public static string? LoadLastArchiveDirectory(string settingsDirectory)
    {
        string? directory = Read(settingsDirectory).LastArchiveDirectory;
        return !string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory) ? Path.GetFullPath(directory) : null;
    }

    public static string? LoadLastOpenedSourcePath(string settingsDirectory)
    {
        string? path = Read(settingsDirectory).LastOpenedSourcePath;
        return IsExistingSource(path) ? Path.GetFullPath(path!) : null;
    }

    public static string? LoadLastSelectedArchivePath(string settingsDirectory)
    {
        string? path = Read(settingsDirectory).LastSelectedArchivePath;
        return !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? Path.GetFullPath(path) : null;
    }

    public static int? LoadThemeMode(string settingsDirectory)
    {
        int? mode = Read(settingsDirectory).ThemeMode;
        return mode is >= 0 and <= 2 ? mode : null;
    }

    public static void SaveLastArchiveDirectory(string settingsDirectory, string directory)
    {
        string fullDirectory = Path.GetFullPath(directory);
        if (!Directory.Exists(fullDirectory)) return;
        var settings = Read(settingsDirectory);
        settings.LastArchiveDirectory = fullDirectory;
        Write(settingsDirectory, settings);
    }

    public static void SaveLastOpenedSourcePath(string settingsDirectory, string path)
    {
        string fullPath = Path.GetFullPath(path);
        if (!IsExistingSource(fullPath)) return;
        var settings = Read(settingsDirectory);
        settings.LastOpenedSourcePath = fullPath;
        Write(settingsDirectory, settings);
    }

    public static void SaveLastSelectedArchivePath(string settingsDirectory, string path)
    {
        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath)) return;
        var settings = Read(settingsDirectory);
        settings.LastSelectedArchivePath = fullPath;
        Write(settingsDirectory, settings);
    }

    public static void SaveArchiveSession(string settingsDirectory, string sourcePath, string selectedArchivePath)
    {
        string source = Path.GetFullPath(sourcePath);
        string archive = Path.GetFullPath(selectedArchivePath);
        if (!IsExistingSource(source) || !File.Exists(archive)) return;
        var settings = Read(settingsDirectory);
        settings.LastOpenedSourcePath = source;
        settings.LastSelectedArchivePath = archive;
        settings.LastArchiveDirectory = Directory.Exists(source) ? source : Path.GetDirectoryName(source);
        Write(settingsDirectory, settings);
    }

    public static void SaveThemeMode(string settingsDirectory, int mode)
    {
        if (mode is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(mode));
        var settings = Read(settingsDirectory);
        settings.ThemeMode = mode;
        Write(settingsDirectory, settings);
    }

    public static ModelProcessingSettings LoadModelProcessing(string directory)
    {
        var options = Read(directory).ModelProcessing ?? new ModelProcessingSettings();
        if (!Enum.IsDefined(options.TemporaryTextureCleanup)) options.TemporaryTextureCleanup = TextureCleanupMode.Ask;
        return options;
    }

    public static MapProcessingSettings LoadMapProcessing(string directory) => Read(directory).MapProcessing ?? new();
    public static SkyboxResizeSettings LoadSkyboxResize(string directory) => Read(directory).SkyboxResize ?? new();

    public static void SavePreferences(string directory, int themeMode, ModelProcessingSettings options,
        MapProcessingSettings? mapOptions = null, SkyboxResizeSettings? skyboxOptions = null)
    {
        if (themeMode is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(themeMode));
        var settings = Read(directory);
        settings.ThemeMode = themeMode;
        settings.ModelProcessing = options;
        if (mapOptions is not null) settings.MapProcessing = mapOptions;
        if (skyboxOptions is not null) settings.SkyboxResize = skyboxOptions;
        Write(directory, settings);
    }

    private static SettingsData Read(string directory)
    {
        string path = Path.Combine(directory, FileName);
        if (!File.Exists(path)) return new SettingsData();
        try { return JsonSerializer.Deserialize<SettingsData>(File.ReadAllText(path)) ?? new SettingsData(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        { return new SettingsData(); }
    }

    private static void Write(string directory, SettingsData settings)
    {
        string target = Path.Combine(directory, FileName);
        string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, target, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static bool IsExistingSource(string? path) => !string.IsNullOrWhiteSpace(path) && (Directory.Exists(path) || File.Exists(path));

    private sealed class SettingsData
    {
        [JsonPropertyName("skyboxResize")]
        public SkyboxResizeSettings? SkyboxResize { get; set; }
        [JsonPropertyName("mapProcessing")]
        public MapProcessingSettings? MapProcessing { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? AdditionalSettings { get; set; }

        [JsonPropertyName("modelProcessing")]
        public ModelProcessingSettings? ModelProcessing { get; set; }

        [JsonPropertyName("lastArchiveDirectory")]
        public string? LastArchiveDirectory { get; set; }

        [JsonPropertyName("themeMode")]
        public int? ThemeMode { get; set; }

        [JsonPropertyName("lastOpenedSourcePath")]
        public string? LastOpenedSourcePath { get; set; }

        [JsonPropertyName("lastSelectedArchivePath")]
        public string? LastSelectedArchivePath { get; set; }
    }
}
