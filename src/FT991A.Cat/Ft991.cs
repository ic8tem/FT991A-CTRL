using System.Globalization;

namespace FT991A.Ctrl.Cat;

/// <summary>Tabelle e conversioni specifiche del FT-991A (CAT manual Yaesu + driver Hamlib ft991).</summary>
public static class Ft991
{
    // MD0x — codici modo (Hamlib ft991.h / CAT manual)
    public static readonly IReadOnlyDictionary<char, string> Modes = new Dictionary<char, string>
    {
        ['1'] = "LSB", ['2'] = "USB", ['3'] = "CW", ['4'] = "FM", ['5'] = "AM",
        ['6'] = "RTTY-L", ['7'] = "CW-R", ['8'] = "DATA-L", ['9'] = "RTTY-U",
        ['A'] = "DATA-FM", ['B'] = "FM-N", ['C'] = "DATA-U", ['D'] = "AM-N", ['E'] = "C4FM",
    };

    public static string ModeName(char? code) => code is char c && Modes.TryGetValue(c, out var n) ? n : "—";

    public static bool IsDataMode(char? code) => code is '8' or 'A' or 'C';

    public static long? ParseLong(string? frame, string prefix)
    {
        if (!Valid(frame, prefix)) return null;
        var f = frame!;
        var body = f.AsSpan(prefix.Length, f.Length - prefix.Length - 1);
        return long.TryParse(body, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    /// <param name="digits">0 = tutte le cifre fino al ';', altrimenti solo le prime N.</param>
    public static int? ParseInt(string? frame, string prefix, int digits = 0)
    {
        if (!Valid(frame, prefix)) return null;
        var len = frame!.Length - prefix.Length - 1;
        if (digits > 0) { if (len < digits) return null; len = digits; }
        return int.TryParse(frame.AsSpan(prefix.Length, len), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    /// <summary>Valore con segno, es. "IS0+0100;" → 100, "IS0-0250;" → -250.</summary>
    public static int? ParseSigned(string? frame, string prefix)
    {
        if (!Valid(frame, prefix)) return null;
        var f = frame!;
        var body = f.AsSpan(prefix.Length, f.Length - prefix.Length - 1);
        return int.TryParse(body, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    public readonly record struct IfInfo(long Freq, int ClarOffset, bool Rit, bool Xit, char Mode);

    /// <summary>
    /// Risposta IF: "IF" memoria(3) frequenza(9) clarifier(±4) RX-clar(1) TX-clar(1) modo(1) VFO/MEM(1) CTCSS(1) 00 shift(1) ";".
    /// </summary>
    public static IfInfo? ParseIf(string? frame)
    {
        if (frame is null || frame.Length < 27 || !frame.StartsWith("IF", StringComparison.Ordinal) || !frame.EndsWith(';')) return null;
        if (!long.TryParse(frame.AsSpan(5, 9), NumberStyles.None, CultureInfo.InvariantCulture, out var hz)) return null;
        if (!int.TryParse(frame.AsSpan(14, 5), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var clar)) return null;
        return new IfInfo(hz, clar, frame[19] == '1', frame[20] == '1', frame[21]);
    }

    public static char? ParseChar(string? frame, string prefix)
        => Valid(frame, prefix) && frame!.Length == prefix.Length + 2 ? frame[prefix.Length] : null;

    private static bool Valid(string? frame, string prefix)
        => frame is not null && frame.Length > prefix.Length && frame.EndsWith(';') &&
           frame.StartsWith(prefix, StringComparison.Ordinal);

    public static string FormatHz(long? hz)
    {
        if (hz is not long f || f <= 0) return "--.---.---";
        return $"{f / 1_000_000}.{(f / 1000) % 1000:D3}.{f % 1000:D3}";
    }

    public static string SetFrequency(char vfo, long hz) => $"F{vfo}{hz:D9};";

    public static bool IsValidFrequency(long hz) =>
        (hz >= 30_000 && hz <= 56_000_000) || (hz >= 118_000_000 && hz <= 164_000_000) || (hz >= 420_000_000 && hz <= 470_000_000);

    // Pulsanti banda. Code = codice BS (band stack della radio) oppure null = imposta direttamente la frequenza.
    // Codici BS dal manuale CAT FT-991A (1711-D): 02 = 5 MHz, 15 = 144 MHz, 16 = 430 MHz.
    // (Hamlib ft991 segna BS02 come inutilizzato e numera diversamente VHF/UHF: vale il manuale, da verificare sulla radio.)
    public sealed record Band(string Label, string? BsCode, long DefaultHz, long MinHz, long MaxHz);

    public static readonly IReadOnlyList<Band> Bands = new[]
    {
        new Band("160", "00",   1_840_000,   1_800_000,   2_000_000),
        new Band("80",  "01",   3_573_000,   3_500_000,   4_000_000),
        new Band("60",  "02",   5_354_000,   5_250_000,   5_450_000),
        new Band("40",  "03",   7_074_000,   7_000_000,   7_300_000),
        new Band("30",  "04",  10_136_000,  10_100_000,  10_150_000),
        new Band("20",  "05",  14_074_000,  14_000_000,  14_350_000),
        new Band("17",  "06",  18_100_000,  18_068_000,  18_168_000),
        new Band("15",  "07",  21_074_000,  21_000_000,  21_450_000),
        new Band("12",  "08",  24_915_000,  24_890_000,  24_990_000),
        new Band("10",  "09",  28_074_000,  28_000_000,  29_700_000),
        new Band("6",   "10",  50_313_000,  50_000_000,  54_000_000),
        new Band("2m",  "15", 144_300_000, 144_000_000, 148_000_000),
        new Band("70cm","16", 432_200_000, 430_000_000, 450_000_000),
    };

    public static string BandName(long? hz)
    {
        if (hz is not long f) return "";
        foreach (var b in Bands)
            if (f >= b.MinHz && f <= b.MaxHz) return b.Label.EndsWith('m') ? b.Label : b.Label + " m";
        return "GEN";
    }

    // Hamlib FT991_STR_CAL: valore grezzo SM0 (0-255) -> dB rispetto a S9 (indicato "TBC" in Hamlib)
    private static readonly (int Raw, double Db)[] StrCal =
    {
        (0, -54), (12, -48), (27, -42), (40, -36), (55, -30), (65, -24), (80, -18), (95, -12),
        (112, -6), (130, 0), (150, 10), (172, 20), (190, 30), (220, 40), (240, 50), (255, 60),
    };

    // Hamlib FT991_RFPOWER_METER_CAL (da FLRig): RM5 grezzo -> watt
    private static readonly (int Raw, double Value)[] PowerCal =
    {
        (0, 0), (10, 0.8), (50, 8), (100, 26), (150, 54), (200, 92), (250, 140),
    };

    private static double Interpolate((int Raw, double Value)[] table, int raw)
    {
        if (raw <= table[0].Raw) return table[0].Value;
        for (var i = 1; i < table.Length; i++)
        {
            if (raw <= table[i].Raw)
            {
                var (r0, v0) = table[i - 1];
                var (r1, v1) = table[i];
                return v0 + (v1 - v0) * (raw - r0) / (double)(r1 - r0);
            }
        }
        return table[^1].Value;
    }

    public static string SMeterLabel(int? raw)
    {
        if (raw is not int r) return "—";
        var db = Interpolate(StrCal, r);
        if (db <= 0)
        {
            var s = (int)Math.Round(9 + db / 6.0);
            return $"S{Math.Clamp(s, 0, 9)}";
        }
        return $"S9+{(int)Math.Round(db / 10.0) * 10}";
    }

    public static double PowerWatts(int raw) => Interpolate(PowerCal, raw);

    // Corrente assorbita RM7 (Hamlib ft991.h, FT991_ID_CAL): misurata solo fino a 10 A.
    // Oltre l'ultimo punto si prosegue con la pendenza dell'ultimo tratto (stima, segnata con «≈»).
    private static readonly (int Raw, double Value)[] IdCal =
    {
        (0, 0.0), (53, 5.0), (65, 6.0), (78, 7.0), (86, 8.0), (98, 9.0), (107, 10.0),
    };

    /// <summary>RM7 grezzo → ampere (tabella Hamlib; oltre 107 estrapolato).</summary>
    public static double CurrentAmps(int raw)
    {
        var (r0, v0) = IdCal[^2];
        var (r1, v1) = IdCal[^1];
        return raw <= r1 ? Interpolate(IdCal, raw) : v1 + (v1 - v0) * (raw - r1) / (double)(r1 - r0);
    }

    /// <summary>RM7 oltre l'ultimo punto misurato (10 A): la corrente è una stima.</summary>
    public static bool CurrentIsEstimated(int raw) => raw > IdCal[^1].Raw;

    // Tensione RM8 (Hamlib ft991.h, FT991_VD_CAL, «TBC»): retta per 0 → 0 V e 192 → 13,8 V.
    private static readonly (int Raw, double Value)[] VddCal = { (0, 0.0), (192, 13.8) };

    /// <summary>RM8 grezzo → volt (tabella Hamlib a due punti, da verificare).</summary>
    public static double SupplyVolts(int raw) => raw * VddCal[1].Value / VddCal[1].Raw;

    // ------------------------------------------------------------------ AGC

    public const int AgcDelayMin = 20, AgcDelayMax = 4000, AgcDelayStep = 20;

    /// <summary>GT0 → menu del tempo di intervento: 1 FAST (EX001), 2 MID (EX002), 3 SLOW (EX003), 0 con AGC spento. Vale anche per AUTO (4-6).</summary>
    public static int AgcSlot(int? gt0) => gt0 switch { 1 or 4 => 1, 2 or 5 => 2, 3 or 6 => 3, _ => 0 };

    /// <summary>Comando del tempo di intervento dell'AGC, es. (1, 300) → "EX0010300;": 20–4000 ms a passi di 20.</summary>
    public static string SetAgcDelay(int slot, int ms)
    {
        if (slot is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(slot));
        ms = Math.Clamp((int)Math.Round(ms / (double)AgcDelayStep) * AgcDelayStep, AgcDelayMin, AgcDelayMax);
        return $"EX{slot:D3}{ms:D4};";
    }

    // ------------------------------------------------------------------ scale dello strumento a lancetta

    /// <summary>Watt → posizione grezza RM5 (0-255), l'inverso di PowerWatts.</summary>
    public static double RawFromWatts(double w) => Inverse(PowerCal, w);
    /// <summary>ROS → posizione grezza RM6.</summary>
    public static double RawFromSwr(double ratio) => Inverse(SwrCal, ratio);
    /// <summary>dB rispetto a S9 → posizione grezza SM0.</summary>
    public static double RawFromSDb(double db) => Inverse(StrCal, db);

    private static double Inverse((int Raw, double Value)[] table, double value)
    {
        if (value <= table[0].Value) return table[0].Raw;
        for (var i = 1; i < table.Length; i++)
        {
            var (r0, v0) = table[i - 1];
            var (r1, v1) = table[i];
            if (value <= v1) return r0 + (r1 - r0) * (value - v0) / (v1 - v0);
        }
        return table[^1].Raw;
    }

    /// <summary>Pitch CW: `KPnn;` con nn 00-75 = 300-1050 Hz a passi di 10 Hz (manuale CAT 1711-D).</summary>
    public static int CwPitchHz(int raw) => 300 + 10 * Math.Clamp(raw, 0, 75);

    /// <summary>Modo CW: `3` = CW (USB), `7` = CW-R (LSB).</summary>
    public static bool IsCwMode(char? code) => code is '3' or '7';

    /// <summary>
    /// QSY sul segnale sentito a <paramref name="audioHz"/> nell'audio: in CW il segnale a battimento zero suona al pitch,
    /// quindi la frequenza va spostata di (audio − pitch), in su in CW e in giù in CW-R.
    /// </summary>
    public static long CwQsy(long vfoHz, char? mode, double audioHz, int pitchHz)
    {
        double delta = audioHz - pitchHz;
        return vfoHz + (long)Math.Round(mode == '7' ? -delta : delta);
    }

    /// <summary>Testo «13.8 V · 18.5 A» per il pannello; la corrente solo se letta (in trasmissione).</summary>
    public static string DcLabel(int? vddRaw, int? idRaw)
    {
        var parts = new List<string>();
        if (vddRaw is int v) parts.Add(SupplyVolts(v).ToString("0.0", CultureInfo.InvariantCulture) + " V");
        if (idRaw is int i)
            parts.Add((CurrentIsEstimated(i) ? "≈" : "") + CurrentAmps(i).ToString("0.0", CultureInfo.InvariantCulture) + " A");
        return parts.Count == 0 ? "—" : string.Join(" · ", parts);
    }

    /// <summary>SM0 grezzo → dB rispetto a S9 (livello Hamlib STRENGTH).</summary>
    public static int SMeterDb(int raw) => (int)Math.Round(Interpolate(StrCal, raw));

    // Tabella SWR di Hamlib (newcat.c, yaesu_default_swr_cal): «first cut», misurata da M7OTP su un FT-991.
    // Il driver ft991 non ne ha una propria. Interpolazione lineare; oltre 242 resta 5,0 come in Hamlib.
    // Da verificare sul FT-991A con carichi noti (50/75/100 Ω).
    private static readonly (int Raw, double Value)[] SwrCal =
    {
        (12, 1.0), (39, 1.35), (65, 1.5), (89, 2.0), (242, 5.0),
    };

    /// <summary>RM6 grezzo → rapporto SWR con la tabella Hamlib (da verificare sulla radio).</summary>
    public static double SwrRatio(int raw) => Interpolate(SwrCal, raw);

    /// <summary>Testo del ROS per il pannello: "1.4:1", oppure "≥5:1" a fondo tabella.</summary>
    public static string SwrLabel(int raw) =>
        raw >= SwrCal[^1].Raw ? "≥5:1" : SwrRatio(raw).ToString("0.0", CultureInfo.InvariantCulture) + ":1";

    // ------------------------------------------------------------------ larghezza del filtro

    // Manuale CAT 1711-D, comando SH, pagina 16. Indice P2; 0 = la radio non ha quel passo.
    private static readonly int[] SsbNarrow = { 1500, 200, 400, 600, 850, 1100, 1350, 1500, 1650, 1800 };
    private static readonly int[] SsbWide = { 2400, 0, 0, 0, 0, 0, 0, 0, 0, 1800, 1950, 2100, 2200, 2300, 2400, 2500, 2600, 2700, 2800, 2900, 3000, 3200 };
    private static readonly int[] CwNarrow = { 500, 50, 100, 150, 200, 250, 300, 350, 400, 450, 500 };
    private static readonly int[] CwWide = { 2400, 0, 0, 0, 0, 0, 0, 0, 0, 0, 500, 800, 1200, 1400, 1700, 2000, 2400, 3000 };
    private static readonly int[] DataNarrow = { 300, 50, 100, 150, 200, 250, 300, 350, 400, 450, 500 };
    private static readonly int[] DataWide = { 500, 0, 0, 0, 0, 0, 0, 0, 0, 0, 500, 800, 1200, 1400, 1700, 2000, 2400, 3000 };

    /// <summary>AM, FM, DATA-FM e C4FM hanno un filtro fisso: SH non vale.</summary>
    public static bool HasFixedWidth(char? mode) => mode is '4' or '5' or 'A' or 'B' or 'D' or 'E';

    /// <summary>Ultimo indice SH del modo: 21 in SSB, 17 in CW, RTTY e DATA.</summary>
    public static int MaxWidthIndex(char? mode) => mode is null or '1' or '2' ? 21 : 17;

    /// <summary>
    /// Larghezza in Hz dell'indice SH0 nel modo e con il NAR dati. Se l'indice esiste solo nell'altra colonna vale quella.
    /// Filtri fissi dal manuale d'uso, pagina 52: AM 9 kHz (stretto 6), FM e DATA-FM 16 kHz (stretto 9), C4FM 16 kHz.
    /// </summary>
    public static int? FilterWidthHz(char? mode, bool narrow, int? index)
    {
        switch (mode)
        {
            case '5': return narrow ? 6000 : 9000;
            case 'D': return 6000;
            case '4' or 'A': return narrow ? 9000 : 16000;
            case 'B': return 9000;
            case 'E': return 16000;
        }
        var (n, w) = mode switch
        {
            '1' or '2' => (SsbNarrow, SsbWide),
            '3' or '7' => (CwNarrow, CwWide),
            '6' or '8' or '9' or 'C' => (DataNarrow, DataWide),
            _ => (Array.Empty<int>(), Array.Empty<int>()),
        };
        if (index is not int i || i < 0) return null;
        var hz = At(narrow ? n : w, i);
        if (hz == 0) hz = At(narrow ? w : n, i);
        return hz == 0 ? null : hz;

        static int At(int[] t, int i) => i < t.Length ? t[i] : 0;
    }

    // ------------------------------------------------------------------ SPLIT

    /// <summary>Trasmissione su VFO A (split off). Hamlib newcat per il FT-991 usa FT2/FT3, la lettura risponde FT0/FT1.</summary>
    public const string SplitOff = "FT2;";
    /// <summary>Trasmissione su VFO B (split on).</summary>
    public const string SplitOn = "FT3;";

    /// <summary>Risposta a "FT;": true se la radio trasmette sul VFO B.</summary>
    public static bool? ParseSplit(string? frame) => ParseChar(frame, "FT") switch
    {
        '1' or '3' => true,
        '0' or '2' => false,
        _ => null,
    };

    // ------------------------------------------------------------------ modi Hamlib

    private static readonly (char Code, string Hamlib)[] HamlibModes =
    {
        ('1', "LSB"), ('2', "USB"), ('3', "CW"), ('4', "FM"), ('5', "AM"), ('6', "RTTY"), ('7', "CWR"),
        ('8', "PKTLSB"), ('9', "RTTYR"), ('A', "PKTFM"), ('B', "FMN"), ('C', "PKTUSB"), ('D', "AMN"), ('E', "C4FM"),
    };

    public static string ToHamlibMode(char? code)
    {
        foreach (var (c, h) in HamlibModes) if (c == code) return h;
        return "USB";
    }

    public static char? FromHamlibMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode)) return null;
        var m = mode.Trim().ToUpperInvariant();
        foreach (var (c, h) in HamlibModes) if (h == m) return c;
        return m switch
        {
            "PKTAM" => '5',
            "CWN" => '3',
            "DIGU" or "DATA-U" or "DATAU" => 'C',
            "DIGL" or "DATA-L" or "DATAL" => '8',
            _ => null,
        };
    }

    // ------------------------------------------------------------------ lettura o impostazione

    // Lunghezza del selettore che fa parte della forma di lettura (es. "MD0;", "RM5;", "EX031;").
    private static readonly Dictionary<string, int> ReadSelector = new(StringComparer.Ordinal)
    {
        ["AG"] = 1, ["BC"] = 1, ["CT"] = 1, ["DT"] = 1, ["GT"] = 1, ["IS"] = 1, ["MD"] = 1, ["ML"] = 1,
        ["NA"] = 1, ["NB"] = 1, ["NL"] = 1, ["NR"] = 1, ["OS"] = 1, ["PA"] = 1, ["PR"] = 1, ["RA"] = 1,
        ["RG"] = 1, ["RL"] = 1, ["RM"] = 1, ["SH"] = 1, ["SM"] = 1, ["SQ"] = 1,
        ["KM"] = 1, ["LM"] = 1, ["PB"] = 1, ["RI"] = 1,
        ["BP"] = 2, ["CN"] = 2, ["CO"] = 2,
        ["EX"] = 3, ["MR"] = 3, ["MT"] = 3,
    };

    // Azioni senza parametri: la radio non risponde (A→B, B→A, scambio, zero-in, V/M, QMB, clear clarifier, su/giù…).
    private static readonly HashSet<string> ActionCommands = new(StringComparer.Ordinal)
    {
        "AB", "BA", "SV", "ZI", "VM", "QI", "QR", "RC", "UP", "DN", "BU", "BD", "AM", "MA", "QS", "EK",
    };

    /// <summary>
    /// true se il comando (con ';') è una lettura, cioè la radio risponde.
    /// Si basa sulla forma di lettura del manuale CAT: nome di due lettere più l'eventuale selettore fisso.
    /// </summary>
    public static bool IsReadCommand(string command)
    {
        var body = command.EndsWith(';') ? command[..^1] : command;
        if (body.Length < 2) return false;
        var name = body[..2].ToUpperInvariant();
        if (ActionCommands.Contains(name)) return false;
        ReadSelector.TryGetValue(name, out var selector);
        return body.Length == 2 + selector;
    }
}
