using System.IO;
using System.Text.Json;

namespace FT991A.Ctrl;

public sealed class AppSettings
{
    public string? Port { get; set; }
    public int Baud { get; set; } = 38400;
    public bool RtsCts { get; set; } = true;   // default Hamlib per FT-991: handshake hardware

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FT991A-CTRL", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
