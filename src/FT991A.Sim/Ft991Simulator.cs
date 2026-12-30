using System.Globalization;
using System.Text.RegularExpressions;

namespace FT991A.Sim;

/// <summary>
/// Modello software di un FT-991A lato CAT, modellato su simft991.c di Hamlib e sul manuale CAT Yaesu.
/// Riceve un comando completo (es. "FA;" o "FA014074000;") e restituisce la risposta, oppure null
/// se il comando è un'impostazione (la radio vera non risponde alle impostazioni).
/// Comando sconosciuto o parametro non valido → "?;".
/// È un modello: i formati seguono il manuale CAT, ma non sostituisce la prova con la radio.
/// </summary>
public sealed partial class Ft991Simulator
{
    private readonly object _lock = new();

    public long FreqA { get; set; } = 14_074_000;
    public long FreqB { get; set; } = 7_074_000;
    public char ModeA { get; set; } = '2';      // USB
    public char ModeB { get; set; } = '2';
    public int Tx { get; set; }                 // 0 RX, 1 TX da CAT, 2 TX da PTT
    public int SMeter { get; set; } = 130;      // 0-255 (≈ S9)
    public int PoMeter { get; set; } = 100;     // RM5
    public int SwrMeter { get; set; } = 20;     // RM6
    public int AlcMeter { get; set; } = 40;     // RM4
    public int IdMeter { get; set; } = 98;      // RM7 (≈ 9 A)
    public int IdRxMeter { get; set; } = 0;     // RM7 in ricezione: solo i finali, fermi (dai manuali, da verificare)
    public int VddMeter { get; set; } = 192;    // RM8 (≈ 13,8 V)
    public int AfGain { get; set; } = 80;       // AG0, 0-255
    public int RfGain { get; set; } = 255;      // RG0, 0-255
    public int Squelch { get; set; }            // SQ0, 0-100
    public int Power { get; set; } = 50;        // PC, 5-100
    public int MicGain { get; set; } = 50;      // MG, 0-100
    public int Nb { get; set; }                 // NB0
    public int Nr { get; set; }                 // NR0
    public int Att { get; set; }                // RA0
    public int Preamp { get; set; } = 1;        // PA0: 0 IPO, 1 AMP1, 2 AMP2
    public int AutoInfo { get; set; } = 1;      // AI
    public int KeySpeed { get; set; } = 20;     // KS
    public int KeyPitch { get; set; } = 30;     // KP: 00-75 = 300-1050 Hz (30 = 600 Hz)
    public int Width { get; set; } = 10;        // SH0
    public int Narrow { get; set; }             // NA0
    public int PowerOn { get; set; } = 1;       // PS
    public int LastBand { get; private set; } = -1;
    public bool Split { get; set; }             // FT: TX su VFO B
    public int Clarifier { get; set; }          // offset RIT/XIT in Hz

    /// <summary>Menu EX001–153: valore memorizzato come stringa di cifre, larghezza fissa per voce.</summary>
    public Dictionary<int, string> Menu { get; } = CreateDefaultMenu();

    /// <summary>Comandi ricevuti, nell'ordine (utile nei test).</summary>
    public List<string> Received { get; } = new();

    public const string RadioId = "0670";

    public string? Process(string command)
    {
        lock (_lock)
        {
            Received.Add(command);
            if (command.Length < 3 || !command.EndsWith(';')) return "?;";
            var body = command[..^1];
            if (PowerOn == 0 && body != "PS" && body != "PS1") return null; // spenta: non risponde
            return Handle(body);
        }
    }

    private string? Handle(string c)
    {
        var name = c[..2];
        var p = c[2..];
        switch (name)
        {
            case "FA": return Freq(p, () => FreqA, v => FreqA = v, "FA");
            case "FB": return Freq(p, () => FreqB, v => FreqB = v, "FB");
            case "MD":
                if (p is "0" or "1") return $"MD{p}{(p == "0" ? ModeA : ModeB)};";
                if (p.Length == 2 && p[0] is '0' or '1' && IsMode(p[1]))
                {
                    if (p[0] == '0') ModeA = p[1]; else ModeB = p[1];
                    return null;
                }
                return "?;";
            case "TX":
                if (p.Length == 0) return $"TX{Tx};";
                if (p is "0" or "1") { Tx = p[0] - '0'; return null; }
                return "?;";
            case "SM":
                return p == "0" ? $"SM0{Clamp255(SMeter):D3};" : "?;";
            case "RM":
                if (p.Length != 1) return "?;";
                return p[0] switch
                {
                    '4' => $"RM4{Clamp255(AlcMeter):D3}000;",
                    '5' => $"RM5{Clamp255(PoMeter):D3}000;",
                    '6' => $"RM6{Clamp255(SwrMeter):D3}000;",
                    '7' => $"RM7{Clamp255(Tx != 0 ? IdMeter : IdRxMeter):D3}000;",
                    '8' => $"RM8{Clamp255(VddMeter):D3}000;",
                    >= '1' and <= '8' => $"RM{p}000000;",
                    _ => "?;",
                };
            case "AG": return Level(p, "AG0", 3, 0, 255, () => AfGain, v => AfGain = v);
            case "RG": return Level(p, "RG0", 3, 0, 255, () => RfGain, v => RfGain = v);
            case "SQ": return Level(p, "SQ0", 3, 0, 100, () => Squelch, v => Squelch = v);
            case "PC": return Level(p, "PC", 3, 5, 100, () => Power, v => Power = v, prefixParam: false);
            case "MG": return Level(p, "MG", 3, 0, 100, () => MicGain, v => MicGain = v, prefixParam: false);
            case "KS": return Level(p, "KS", 3, 4, 60, () => KeySpeed, v => KeySpeed = v, prefixParam: false);
            case "KP": return Level(p, "KP", 2, 0, 75, () => KeyPitch, v => KeyPitch = v, prefixParam: false);
            case "NB": return Level(p, "NB0", 1, 0, 1, () => Nb, v => Nb = v);
            case "NR": return Level(p, "NR0", 1, 0, 1, () => Nr, v => Nr = v);
            case "RA": return Level(p, "RA0", 1, 0, 1, () => Att, v => Att = v);
            case "PA": return Level(p, "PA0", 1, 0, 2, () => Preamp, v => Preamp = v);
            case "NA": return Level(p, "NA0", 1, 0, 1, () => Narrow, v => Narrow = v);
            case "SH": return Level(p, "SH0", 2, 0, 21, () => Width, v => Width = v);
            case "AI": return Level(p, "AI", 1, 0, 1, () => AutoInfo, v => AutoInfo = v, prefixParam: false);
            case "PS": return Level(p, "PS", 1, 0, 1, () => PowerOn, v => PowerOn = v, prefixParam: false);
            case "ID": return p.Length == 0 ? $"ID{RadioId};" : "?;";
            case "IF":
                // IF: memoria(3) freq(9) clarifier(±4) RX-clar(1) TX-clar(1) modo(1) VFO/MEM(1) CTCSS(1) 00 shift(1)
                return p.Length == 0
                    ? $"IF001{FreqA:D9}{(Clarifier < 0 ? '-' : '+')}{Math.Abs(Clarifier):D4}{Generic["RT"]}{Generic["XT"]}{ModeA}00000;"
                    : "?;";
            case "BS":
                // Solo impostazione: la radio non risponde a "BS;".
                if (p.Length == 2 && int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var band)
                    && band is >= 0 and <= 16 && band != 13)
                {
                    LastBand = band;
                    return null;
                }
                return "?;";
            case "EX": return Ex(p);
            case "FT":
                // Lettura FT0/FT1; impostazione FT2 (TX su A) / FT3 (TX su B), come in simft991.c.
                if (p.Length == 0) return $"FT{(Split ? 1 : 0)};";
                if (p is "2" or "3") { Split = p == "3"; return null; }
                return "?;";
            case "AB": if (p.Length != 0) return "?;"; FreqB = FreqA; ModeB = ModeA; return null;
            case "BA": if (p.Length != 0) return "?;"; FreqA = FreqB; ModeA = ModeB; return null;
            case "SV":
                if (p.Length != 0) return "?;";
                (FreqA, FreqB) = (FreqB, FreqA);
                (ModeA, ModeB) = (ModeB, ModeA);
                return null;
            case "ZI": case "VM": case "QI": case "QR": case "RC":
                return p.Length == 0 ? null : "?;";
            case "RU": case "RD":
                if (p.Length != 4 || !int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var step)) return "?;";
                Clarifier = Math.Clamp(Clarifier + (name == "RU" ? step : -step), -9999, 9999);
                return null;
            case "PB":
                return p.Length == 2 && p[0] == '0' && p[1] is >= '1' and <= '5' ? null : "?;";
            default: return HandleGeneric(name, p);
        }
    }

    private static string? Freq(string p, Func<long> get, Action<long> set, string prefix)
    {
        if (p.Length == 0) return $"{prefix}{get():D9};";
        if (p.Length == 9 && long.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var hz) && IsValidFrequency(hz))
        {
            set(hz);
            return null;
        }
        return "?;";
    }

    /// <param name="prefix">prefisso di risposta, es. "AG0" o "PC".</param>
    /// <param name="prefixParam">true se il prefisso contiene un parametro (es. il "0" di AG0) che deve essere presente anche nella lettura.</param>
    private static string? Level(string p, string prefix, int width, int min, int max,
        Func<int> get, Action<int> set, bool prefixParam = true)
    {
        var expectedHead = prefixParam ? prefix[2..] : "";
        if (!p.StartsWith(expectedHead, StringComparison.Ordinal)) return "?;";
        var value = p[expectedHead.Length..];
        if (value.Length == 0) return $"{prefix}{get().ToString("D" + width, CultureInfo.InvariantCulture)};";
        if (value.Length == width && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var v)
            && v >= min && v <= max)
        {
            set(v);
            return null;
        }
        return "?;";
    }

    private string? Ex(string p)
    {
        if (p.Length < 3 || !int.TryParse(p.AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var item)
            || !Menu.TryGetValue(item, out var current))
            return "?;";
        var value = p[3..];
        if (value.Length == 0) return $"EX{item:D3}{current};";
        if (item == 87 || value.Length != current.Length || !DigitsOnly().IsMatch(value)) return "?;";  // 087 RADIO ID: sola lettura
        Menu[item] = value;
        return null;
    }

    /// <summary>
    /// Comandi «semplici» memorizzati come testo: chiave = forma di lettura (es. "GT0", "CO02"),
    /// valore = parametro con larghezza fissa. Lettura → chiave+valore; impostazione → solo se la larghezza coincide.
    /// </summary>
    public Dictionary<string, string> Generic { get; } = new(StringComparer.Ordinal)
    {
        ["GT0"] = "4", ["IS0"] = "+0000", ["NL0"] = "005", ["RL0"] = "08", ["BC0"] = "0",
        ["BP00"] = "000", ["BP01"] = "100", ["CO00"] = "0000", ["CO01"] = "1000", ["CO02"] = "0000", ["CO03"] = "0025",
        ["ML0"] = "000", ["ML1"] = "050", ["PR0"] = "0", ["PR1"] = "0", ["PL"] = "050",
        ["VX"] = "0", ["VG"] = "050", ["VD"] = "0500", ["MX"] = "0", ["BI"] = "0", ["KR"] = "1",
        ["AC"] = "000", ["RT"] = "0", ["XT"] = "0", ["CT0"] = "0", ["LK"] = "0",
    };

    private string? HandleGeneric(string name, string p)
    {
        foreach (var (key, current) in Generic)
        {
            if (!key.StartsWith(name, StringComparison.Ordinal)) continue;
            var selector = key[2..];
            if (!p.StartsWith(selector, StringComparison.Ordinal)) continue;
            var value = p[selector.Length..];
            if (value.Length == 0) return $"{key}{current};";
            if (value.Length != current.Length || !DigitsOnly().IsMatch(value)) return "?;";
            Generic[key] = value;
            if (key == "AC" && value == "002") Generic[key] = "001";   // sintonia avviata: il tuner resta acceso
            return null;
        }
        return "?;";
    }

    private static bool IsMode(char m) => m is >= '1' and <= '9' or >= 'A' and <= 'E';

    private static int Clamp255(int v) => Math.Clamp(v, 0, 255);

    public static bool IsValidFrequency(long hz) =>
        (hz >= 30_000 && hz <= 56_000_000) || (hz >= 118_000_000 && hz <= 164_000_000) || (hz >= 420_000_000 && hz <= 470_000_000);

    private static Dictionary<int, string> CreateDefaultMenu()
    {
        // Larghezze dalla tabella del manuale (Ft991Menu); valori fittizi a zero, salvo alcune voci note.
        var menu = new Dictionary<int, string>();
        foreach (var item in FT991A.Ctrl.Cat.Ft991Menu.Items)
            menu[item.Number] = item.Digits == 0 ? "D00000" : new string('0', item.Digits);
        menu[1] = "0300";    // AGC FAST DELAY 300 ms
        menu[2] = "0700";    // AGC MID DELAY
        menu[3] = "3000";    // AGC SLOW DELAY
        menu[31] = "3";      // CAT RATE: 0=4800 1=9600 2=19200 3=38400 (configurazione dell'utente)
        menu[32] = "1";      // CAT TOT
        menu[33] = "0";      // CAT RTS
        return menu;
    }

    [GeneratedRegex("^[0-9+-]+$")]
    private static partial Regex DigitsOnly();
}
