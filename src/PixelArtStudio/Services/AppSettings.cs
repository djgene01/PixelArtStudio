using System.IO;
using System.Text.Json;
using PixelArtStudio.Core.IO;

namespace PixelArtStudio.Services;

/// <summary>User preferences stored in %AppData%\PixelArtStudio\settings.json.</summary>
public sealed class AppSettings
{
    private static readonly string StorePath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PixelArtStudio", "settings.json");

    public bool AutosaveEnabled { get; set; } = true;

    /// <summary>Minutes between autosaves, 1 to 60.</summary>
    public int AutosaveMinutes { get; set; } = 2;

    public static AppSettings Load()
    {
        try
        {
            var settings = File.Exists(StorePath) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(StorePath)) : null;
            settings ??= new AppSettings();
            settings.AutosaveMinutes = Math.Clamp(settings.AutosaveMinutes, 1, 60);
            return settings;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            SafeFile.WriteAllText(StorePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not worth interrupting the user over.
        }
    }
}
