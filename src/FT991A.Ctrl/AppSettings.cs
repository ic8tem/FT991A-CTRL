using System.IO;
using System.Text.Json;
using FT991A.Ctrl.Cat;

namespace FT991A.Ctrl;

/// <summary>Un ponte CAT verso un programma esterno: lato «radio» di una coppia com0com.</summary>
public sealed class BridgeSettings
{
    public bool Enabled { get; set; }
    public string? Port { get; set; }
    public BridgePttLine PttLine { get; set; } = BridgePttLine.None;
}

public sealed class AppSettings
{
    // Radio
    public string? Port { get; set; }
    public int Baud { get; set; } = 38400;
    public bool RtsCts { get; set; } = true;   // default Hamlib per FT-991: handshake hardware
    public int PollMs { get; set; } = 150;
    public bool AutoConnect { get; set; }
    public bool AutoReconnect { get; set; } = true;   // riprova ogni 3 s se la porta sparisce (cavo, radio spenta)

    // Log su file in %AppData%FT991A-CTRLogs
    public FileLogLevel FileLog { get; set; } = FileLogLevel.Events;

    // Server rigctld (WSJT-X, JTDX, MSHV: «Hamlib NET rigctl», 127.0.0.1:4532)
    public bool RigctlEnabled { get; set; } = true;
    public int RigctlPort { get; set; } = 4532;
    public bool RigctlRemote { get; set; }

    // Ponti CAT su coppie com0com
    public List<BridgeSettings> Bridges { get; set; } = new() { new BridgeSettings(), new BridgeSettings() };

    // Finestra principale
    public double? Left { get; set; }
    public double? Top { get; set; }
    public int Tab { get; set; }

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FT991A-CTRL", "settings.json");

    public static AppSettings Load()
    {
        AppSettings s;
        try
        {
            s = File.Exists(FilePath)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings()
                : new AppSettings();
        }
        catch { s = new AppSettings(); }
        while (s.Bridges.Count < 2) s.Bridges.Add(new BridgeSettings());
        if (s.PollMs is < 50 or > 2000) s.PollMs = 150;
        if (s.RigctlPort is < 1 or > 65535) s.RigctlPort = 4532;
        if (!Enum.IsDefined(s.FileLog)) s.FileLog = FileLogLevel.Events;
        return s;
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
