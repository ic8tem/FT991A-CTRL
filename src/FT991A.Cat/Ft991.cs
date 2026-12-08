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
    // Hamlib ft991 elenca BS02 (60 m) come inutilizzato e numera diversamente VHF/UHF:
    // per 60 m, 2 m e 70 cm si usa quindi FA con una frequenza fissa.
    public sealed record Band(string Label, string? BsCode, long DefaultHz, long MinHz, long MaxHz);

    public static readonly IReadOnlyList<Band> Bands = new[]
    {
        new Band("160", "00",   1_840_000,   1_800_000,   2_000_000),
        new Band("80",  "01",   3_573_000,   3_500_000,   4_000_000),
        new Band("60",  null,   5_354_000,   5_250_000,   5_450_000),
        new Band("40",  "03",   7_074_000,   7_000_000,   7_300_000),
        new Band("30",  "04",  10_136_000,  10_100_000,  10_150_000),
        new Band("20",  "05",  14_074_000,  14_000_000,  14_350_000),
        new Band("17",  "06",  18_100_000,  18_068_000,  18_168_000),
        new Band("15",  "07",  21_074_000,  21_000_000,  21_450_000),
        new Band("12",  "08",  24_915_000,  24_890_000,  24_990_000),
        new Band("10",  "09",  28_074_000,  28_000_000,  29_700_000),
        new Band("6",   "10",  50_313_000,  50_000_000,  54_000_000),
        new Band("2m",  null, 144_300_000, 144_000_000, 148_000_000),
        new Band("70cm",null, 432_200_000, 430_000_000, 450_000_000),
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
}
