using System;
using System.IO;
using System.Text.Json;

namespace ScreenFormat;

internal sealed class Settings
{
    public bool SystemAudio { get; set; } = true;
    public bool Microphone { get; set; }
    public string? Folder { get; set; }

    public string LastFormat { get; set; } = "png";

    public bool ReplaceSystemShortcut { get; set; } = true;

    public bool ReplacePrintScreen { get; set; } = true;

    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ScreenFormat", "settings.json");

    public string ResolveFolder() => string.IsNullOrWhiteSpace(Folder) ? DefaultFolder : Folder;

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch { /* Используем настройки по умолчанию. */ }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch { }
    }
}
