using System.Text.Json;

namespace ScreenboxTrim;

/// <summary>Small saved preferences: %LOCALAPPDATA%\Screenbox Trim\settings.json</summary>
public sealed class Settings
{
    public int Volume { get; set; } = 100;
    public bool Muted { get; set; }
    public int CompressQuality { get; set; } = 50;
    public int WindowWidth { get; set; } = 1100;
    public int WindowHeight { get; set; } = 700;
    public int WindowX { get; set; } = int.MinValue;
    public int WindowY { get; set; } = int.MinValue;

    private static string FilePath => Path.Combine(App.DataDir, "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch { }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(App.DataDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
