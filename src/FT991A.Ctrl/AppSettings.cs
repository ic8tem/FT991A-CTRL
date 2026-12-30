using System.IO;
using System.Text.Json;
using FT991A.Ctrl.Cat;
using FT991A.Ctrl.Cw;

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
    // Codice della lingua (Lang.Languages); null = mai scelta: vale quella di Windows
    public string? Language { get; set; }

    // Radio
    public string? Port { get; set; }
    public int Baud { get; set; } = 38400;
    public bool RtsCts { get; set; } = true;   // default Hamlib per FT-991: handshake hardware
    public int PollMs { get; set; } = 150;
    public bool AutoConnect { get; set; }
    public bool AutoReconnect { get; set; } = true;   // riprova ogni 3 s se la porta sparisce (cavo, radio spenta)

    // Log su file in %AppData%\FT991A-CTRL\logs
    public FileLogLevel FileLog { get; set; } = FileLogLevel.Events;
    // Log verboso dei soli errori (errori-aaaammgg.log): contesto, eccezione con stack, ultimi frame CAT
    public bool ErrorLog { get; set; } = true;

    // Server rigctld (WSJT-X, JTDX, MSHV: «Hamlib NET rigctl», 127.0.0.1:4532)
    public bool RigctlEnabled { get; set; } = true;
    public int RigctlPort { get; set; } = 4532;
    public bool RigctlRemote { get; set; }

    // Ponti CAT su coppie com0com
    public List<BridgeSettings> Bridges { get; set; } = new() { new BridgeSettings(), new BridgeSettings() };

    // Audio per il decoder CW: driver e nome del dispositivo (il nome, non l'indice: Windows cambia l'ordine)
    public AudioApi AudioApi { get; set; } = AudioApi.Wasapi;
    public string? AudioDevice { get; set; }

    // Finestra CW
    public CwDecoderMode CwMode { get; set; } = CwDecoderMode.DeepCw;
    public double CwSeconds { get; set; } = 10;      // secondi visibili nella cascata
    public double CwIntensity { get; set; } = 50;
    public double CwWhite { get; set; } = 40;
    public bool CwAutoTrack { get; set; } = true;
    public double? CwLeft { get; set; }
    public double? CwTop { get; set; }
    public double? CwWidth { get; set; }
    public double? CwHeight { get; set; }

    // Strumento a lancetta (facoltativo) ed efficienza del finale
    public bool Needle { get; set; }
    public NeedleTx NeedleTx { get; set; } = NeedleTx.Po;
    public bool EfficiencyAlarm { get; set; } = true;
    public double EfficiencyMinWatts { get; set; } = 20;   // l'avviso vale da questa potenza in su
    public double CircuitAmps { get; set; } = EfficiencyMeter.DefaultCircuitAmps;   // circuiti dell'apparato (corrente in ricezione)
    public double IdqAmps { get; set; } = EfficiencyMeter.DefaultIdqAmps;           // riposo della coppia di finali HF/50 MHz

    // Finestra del multimetro
    public NeedleTx MeterScale { get; set; } = NeedleTx.Po;
    public double? MeterLeft { get; set; }
    public double? MeterTop { get; set; }
    public double? MeterWidth { get; set; }
    public double? MeterHeight { get; set; }

    // Finestra principale
    public double? Left { get; set; }
    public double? Top { get; set; }
    public int Tab { get; set; }

    private static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FT991A-CTRL");
    private static string FilePath => Path.Combine(Folder, "settings.json");
    /// <summary>Storico dell'efficienza del finale, una riga per trasmissione.</summary>
    public static string EfficiencyPath => Path.Combine(Folder, "efficienza-finale.csv");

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
        if (!Enum.IsDefined(s.AudioApi)) s.AudioApi = AudioApi.Wasapi;
        if (!Enum.IsDefined(s.CwMode)) s.CwMode = CwDecoderMode.DeepCw;
        if (!Enum.IsDefined(s.NeedleTx)) s.NeedleTx = NeedleTx.Po;
        s.EfficiencyMinWatts = Math.Clamp(s.EfficiencyMinWatts, 5, 100);
        if (s.NeedleTx > NeedleTx.Alc) s.NeedleTx = NeedleTx.Po;
        if (!Enum.IsDefined(s.MeterScale)) s.MeterScale = NeedleTx.Po;
        s.CircuitAmps = Math.Clamp(s.CircuitAmps, 0, 5);
        s.IdqAmps = Math.Clamp(s.IdqAmps, 0, 10);
        s.CwSeconds = Math.Clamp(s.CwSeconds, 3, 20);
        s.CwIntensity = Math.Clamp(s.CwIntensity, 0, 100);
        s.CwWhite = Math.Clamp(s.CwWhite, 0, 100);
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
