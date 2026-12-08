using System.Globalization;
using System.Text.RegularExpressions;

namespace FT991A.Ctrl.Cat;

/// <summary>Voce del menu EX del FT-991A (tabella del manuale «FT-991A CAT Operation Reference Book», 1711-D).</summary>
/// <param name="Digits">Cifre del parametro P2 (0 = testo libero, es. RADIO ID).</param>
/// <param name="Values">Valori ammessi come scritti nel manuale.</param>
public sealed partial record MenuItem(int Number, string Name, int Digits, string Values)
{
    public string ReadCommand => $"EX{Number:D3};";

    /// <summary>Estrae il valore grezzo da una risposta "EXnnnP2…;".</summary>
    public string? RawValue(string? reply)
    {
        var prefix = $"EX{Number:D3}";
        if (reply is null || !reply.StartsWith(prefix, StringComparison.Ordinal) || !reply.EndsWith(';')) return null;
        return reply[prefix.Length..^1];
    }

    /// <summary>Valore leggibile: per le voci a scelta (es. "0: OFF 1: ON") restituisce l'etichetta.</summary>
    public string Decode(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "—";
        if (EnumStart().IsMatch(Values) && int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var v))
        {
            foreach (Match m in EnumPair().Matches(Values))
                if (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) == v) return m.Groups[2].Value.Trim();
        }
        return raw;
    }

    [GeneratedRegex(@"^\d+\s*:")]
    private static partial Regex EnumStart();

    [GeneratedRegex(@"(\d+)\s*:\s*(.+?)(?=\s+\d+\s*:|\s+~|$)")]
    private static partial Regex EnumPair();
}

/// <summary>
/// Tabella completa dei menu EX001–153 dal manuale CAT ufficiale.
/// Correzioni a refusi del manuale: 068/069 (cifre invertite), 100 (primo valore "0: 170 Hz").
/// DT GAIN non compare nella tabella: non è un menu EX.
/// </summary>
public static class Ft991Menu
{
    public static readonly IReadOnlyList<MenuItem> Items = new MenuItem[]
    {
        new(1, "AGC FAST DELAY", 4, "20 ~ 4000 msec (P2= 0020 ~ 4000, 20 msec/step)"),
        new(2, "AGC MID DELAY", 4, "20 ~ 4000 msec (P2= 0020 ~ 4000, 20 msec/step)"),
        new(3, "AGC SLOW DELAY", 4, "20 ~ 4000 msec (P2= 0020 ~ 4000, 20 msec/step)"),
        new(4, "HOME FUNCTION", 1, "0: SCOPE 1: FUNCTION"),
        new(5, "MY CALL INDICATION", 1, "0 ~ 5 sec"),
        new(6, "DISPLAY COLOR", 1, "0: BLUE 1: GRAY 2: GREEN 3: ORANGE 4: PURPLE 5: RED 6: SKY BLUE"),
        new(7, "DIMMER LED", 1, "0: 1 1: 2"),
        new(8, "DIMMER TFT", 2, "00 ~ 15"),
        new(9, "BAR MTR PEAK HOLD", 1, "0: OFF 1: 0.5 sec 2: 1.0 sec 3: 2.0 sec"),
        new(10, "DVS RX OUT LEVEL", 3, "0 ~ 100 (P2 = 000 ~ 100)"),
        new(11, "DVS TX OUT LEVEL", 3, "0 ~ 100 (P2 = 000 ~ 100)"),
        new(12, "KEYER TYPE", 1, "0: OFF 1: BUG 2: ELEKEY-A 3: ELEKEY-B 4: ELEKEY-Y 5: ACS"),
        new(13, "KEYER DOT/DASH", 1, "0: NORMAL 1: REVERSE"),
        new(14, "CW WEIGHT 2.5 ~ 4.5", 2, "(P2 = 25 ~ 45)"),
        new(15, "BEACON INTERVAL", 3, "OFF / 1 ~ 690 sec (P2 = 000 ~ 690, 000: OFF)"),
        new(16, "NUMBER STYLE", 1, "0: 1290 1: AUNO 2: AUNT 3: A2NO 4: A2NT 5: 12NO 6: 12NT"),
        new(17, "CONTEST NUMBER", 4, "0000 ~ 9999"),
        new(18, "CW MEMORY 1", 1, "0: TEXT 1: MESSAGE"),
        new(19, "CW MEMORY 2", 1, "0: TEXT 1: MESSAGE"),
        new(20, "CW MEMORY 3", 1, "0: TEXT 1: MESSAGE"),
        new(21, "CW MEMORY 4", 1, "0: TEXT 1: MESSAGE"),
        new(22, "CW MEMORY 5", 1, "0: TEXT 1: MESSAGE"),
        new(23, "NB WIDTH", 1, "0: 1 ms 1: 3 ms 2: 10 ms"),
        new(24, "NB REJECTION", 1, "0: 10 dB 1: 30 dB 2: 50 dB"),
        new(25, "NB LEVEL", 2, "0 ~ 10 (P2 = 00 ~ 10)"),
        new(26, "BEEP LEVEL", 3, "0 ~ 100 (P2 = 000 ~ 100)"),
        new(27, "TIME ZONE UTC", 5, "–12:00 ~ +14:00"),
        new(28, "GPS/232C SELECT", 1, "0: GPS1 1: GPS2 3: RS232C"),
        new(29, "232C RATE", 1, "0: 4800 bps 1: 9600 bps 2: 19200 bps 3: 38400 bps"),
        new(30, "232C TOT", 1, "0: 10 msec 1: 100 msec 2: 1000 msec 3: 3000 msec"),
        new(31, "CAT RATE", 1, "0: 4800 bps 1: 9600 bps 2: 19200 bps 3: 38400 bps"),
        new(32, "CAT TOT", 1, "0: 10 msec 1: 100 msec 2: 1000 msec 3: 3000 msec"),
        new(33, "CAT RTS", 1, "0: DISABLE 1: ENABLE"),
        new(34, "MEM GROUP", 1, "0: DISABLE 1: ENABLE"),
        new(35, "QUICK SPLIT FREQ", 3, "–20 kHz ~ +00 (or –00) ~ +20 kHz (P2= –20 ~ +00 or –00 ~ +20)"),
        new(36, "TX TOT", 2, "0 (OFF) ~ 30 min (P2= 00 ~ 30)"),
        new(37, "MIC SCAN", 1, "0: DISABLE 1: ENABLE"),
        new(38, "MIC SCAN RESUME", 1, "0: PAUSE 1: TIME"),
        new(39, "REF FREQ ADJ", 3, "–25 ~ +00 (or –00) ~ +25 (P2= –25 ~ +00 or –00 ~ +25)"),
        new(40, "CLAR MODE SELECT", 1, "0: RX 1: TX 2: TRX"),
        new(41, "AM LCUT FREQ", 2, "00: OFF 01: 100 Hz ~ 19: 1000 Hz (50 Hz steps)"),
        new(42, "AM LCUT SLOPE", 1, "0: 6 dB/oct 1: 18 dB/oct"),
        new(43, "AM HCUT FREQ", 2, "00: OFF 01: 700 Hz ~ 67: 4000 Hz (50 Hz steps)"),
        new(44, "AM HCUT SLOPE", 1, "0: 6 dB/oct 1: 18 dB/oct"),
        new(45, "AM MIC SELECT", 1, "0: MIC 1: REAR"),
        new(46, "AM OUT LEVEL", 3, "0 ~ 100 (P2 = 000 ~ 100)"),
        new(47, "AM PTT SELECT", 1, "0: DAKY 1: RTS 2: DTR"),
        new(48, "AM PORT SELECT", 1, "0: DATA 1: USB"),
        new(49, "AM DATA GAIN", 3, "0 ~ 100 (P2 = 000 ~ 100)"),
        new(50, "CW LCUT FREQ", 2, "00: OFF 01: 100 Hz ~ 19: 1000 Hz (50 Hz steps)"),
        new(51, "CW LCUT SLOPE", 1, "0: 6 dB/oct 1: 18 dB/oct"),
        new(52, "CW HCUT FREQ", 2, "00: OFF 01: 700 Hz ~ 67: 4000 Hz (50 Hz steps)"),
        new(53, "CW HCUT SLOPE", 1, "0: 6 dB/oct 1: 18 dB/oct"),
        new(54, "CW OUT LEVEL", 3, "0 ~ 100 (P2 = 000 ~ 100)"),
        new(55, "CW AUTO MODE", 1, "0: OFF 1: 50 MHz 2: ON"),
        new(56, "CW BK-IN TYPE", 1, "0: SEMI BREAK-IN 1: FULL BREAK-IN"),
        new(57, "CW BK-IN DELAY", 4, "30 ~ 3000 msec (P2 = 0030 ~ 3000, 10 msec/step)"),
        new(58, "CW WAVE SHAPE", 1, "0: 1 msec 1: 2 msec 2: 4 msec 3: 6 msec"),
        new(59, "CW FREQ DISPLAY", 1, "0: DIRECT FREQ 1: PITCH OFFSET"),
        new(60, "PC KEYING", 1, "0: OFF 1: DAKY 2: RTS 3: DTR"),
        new(61, "QSK DELAY TIME", 1, "0: 15 msec 1: 20 msec 2: 25 mesc 3: 30 msec"),
        new(62, "DATA MODE", 1, "0: PSK 1: OTHER"),
        new(63, "PSK TONE", 1, "0: 1000 Hz 1: 1500 Hz 2: 2000 Hz"),
        new(64, "OTHER DISP", 5, "(SSB) –3000 Hz ~ 0 ~ +3000 Hz (P2 = –3000 ~ –0000 or +0000 ~ +3000, 10 Hz steps)"),
        new(65, "OTHER SHIFT", 5, "(SSB) –3000 Hz ~ 0 ~ +3000 Hz (P2 = –3000 ~ –0000 or +0000 ~ +3000, 10 Hz steps)"),
        new(66, "DATA LCUT FREQ", 2, "00: OFF 01: 100 Hz ~ 19: 1000 Hz (50 Hz steps)"),
        new(67, "DATA LCUT SLOPE", 1, "0: 6 dB/oct 1: 18 dB/oct"),
        new(68, "DATA HCUT FREQ", 2, "00: OFF 01: 700 Hz ~ 67: 4000 Hz (50 Hz steps)"),
        new(69, "DATA HCUT SLOPE", 1, "0: 6 dB/oct 1: 18 dB/oct"),
        new(70, "DATA IN SELECT", 1, "0: MIC 1: REAR"),
        new(71, "DATA PTT SELECT", 1, "0: DAKY 1: RTS 2: DTR"),
        new(72, "DATA PORT SELECT", 1, "1: DATA 2: USB"),
        new(73, "DATA OUT LEVEL", 3, "0 ~ 100 (P2 = 000 ~ 100)"),
        new(74, "FM MIC SELECT", 1, "0: MIC 1: REAR"),
        new(75, "FM OUT LEVEL", 3, "0 ~ 100 (P2 = 000 ~ 100)"),
        new(76, "FM PKT PTT SELECT", 1, "0: DAKY 1: RTS 2: DTR"),
        new(77, "FM PKT PORT SELECT", 1, "1: DATA 2: USB"),
        new(78, "FM PKT TX GAIN", 3, "0 ~ 100 (P2 = 000 ~ 100)"),
        new(79, "FM PKT MODE", 1, "0: 1200 1: 9600"),
        new(80, "RPT SHIFT 28MHz", 4, "0 ~ 1000 kHz (P2 = 0000 ~ 1000, 10 kHz/step)"),
        new(81, "RPT SHIFT 50MHz", 4, "0 ~ 4000 kHz (P2 = 0000 ~ 4000, 10 kHz/step)"),
        new(82, "RPT SHIFT 144MHz", 4, "0 ~ 4000 kHz (P2 = 0000 ~ 4000, 10 kHz/step)"),
        new(83, "RPT SHIFT 430MHz", 5, "0 ~ 10000 kHz (P2 = 0000 ~ 10000, 10 kHz/step)"),
        new(84, "ARS 144MHz", 1, "0: OFF 1: ON"),
        new(85, "ARS 430MHz", 1, "0: OFF 1: ON"),
        new(86, "DCS POLARITY", 1, "0: Tn-Rn 1: Tn-Riv 2: Tiv-Rn 3: Tiv-Riv"),
        new(87, "RADIO ID", 0, "testo (sola lettura)"),
        new(88, "GM DISPLY", 1, "0: DISTANCE 1: STRENGTH"),
        new(89, "DISTANCE", 1, "0: km 1: mile"),
        new(90, "AMS TX MODE", 1, "0: AUTO 1: MANUAL 2: DN 3: VW 4: ANALOG"),
        new(91, "STANDBY BEEP", 1, "0: OFF 1: ON"),
        new(92, "RTTY LCUT FREQ", 2, "00: OFF 01: 100 Hz ~ 19: 1000Hz (50 Hz steps)"),
        new(93, "RTTY LCUT SLOPE", 1, "0: 6 dB/oct 1: 18 dB/oct"),
        new(94, "RTTY HCUT FREQ", 2, "00: OFF 01: 700 Hz ~ 67: 4000Hz (50 Hz steps)"),
        new(95, "RTTY HCUT SLOPE", 1, "0: 6 dB/oct 1: 18 dB/oct"),
        new(96, "RTTY SHIFT PORT", 1, "0: SHIFT 1: DTR 2: RTS"),
        new(97, "RTTY POLARITY-RX", 1, "0: NORMAL 1: REVERSE"),
        new(98, "RTTY POLARITY-TX", 1, "0: NORMAL 1: REVERSE"),
        new(99, "RTTY OUT LEVEL", 3, "0 ~ 100 (P2 = 000 ~ 100)"),
        new(100, "RTTY SHIFT FREQ", 1, "0: 170 Hz 1: 200 Hz 2: 425 Hz 3: 850 Hz"),
        new(101, "RTTY MARK FREQ", 1, "1: 1275 Hz 2: 2125 Hz"),
        new(102, "SSB LCUT FREQ", 2, "00: OFF 01: 100 Hz ~ 19: 1000 Hz (50 Hz steps)"),
        new(103, "SSB LCUT SLOPE", 1, "0: 6 dB/oct 1: 18 dB/oct"),
        new(104, "SSB HCUT FREQ", 2, "00: OFF 01: 700 Hz ~ 67: 4000 Hz (50 Hz steps)"),
        new(105, "SSB HCUT SLOPE", 1, "0: 6 dB/oct 1: 18 dB/oct"),
        new(106, "SSB MIC SELECT", 1, "0: MIC 1: REAR"),
        new(107, "SSB OUT LEVEL", 3, "0 ~ 100 (P2 = 000 ~ 100)"),
        new(108, "SSB PTT SELECT", 1, "0: DAKY 1: RTS 2: DTR"),
        new(109, "SSB PORT SELECT", 1, "0: DATA 1: USB"),
        new(110, "SSB TX BPF", 1, "0: 50 ~ 3000 1: 100 ~ 2900 2: 200 ~ 2800 3: 300 ~ 2700 4: 400 ~ 2600"),
        new(111, "APF WIDTH", 1, "0: NARROW 1: MEDIUM 2: WIDE"),
        new(112, "CONTOUR LEVEL", 3, "–40 ~ 0 ~ +20 (P2 = –40 ~ –00 or +00 ~ +20)"),
        new(113, "CONTOUR WIDTH", 2, "01 ~ 11"),
        new(114, "IF NOTCH WIDTH", 1, "0: NARROW 1: WIDE"),
        new(115, "SCP DISPLAY MODE", 1, "0: SPECTRUM 1: WATER FALL"),
        new(116, "SCP SPAN FREQ", 2, "03: 50 kHz 04: 100 kHz 05: 200 kHz 06: 500 kHz 07: 1000 kHz"),
        new(117, "SPECTRUM COLOR", 1, "0: BLUE 1: GRAY 2: GREEN 3: ORANGE 4: PURPLE 5: RED 6: SKY BLUE"),
        new(118, "WATER FALL COLOR", 1, "0: BLUE 1: GRAY 2: GREEN 3: ORANGE 4: PURPLE 5: RED 6: SKY BLUE 7: MULTI"),
        new(119, "PRMTRC EQ1 FREQ", 2, "00 : OFF 01: 100 02: 200 03: 300 04: 400 05: 500 06: 600 07: 700 Hz"),
        new(120, "PRMTRC EQ1 LEVEL", 3, "–20 ~ 0 ~ +10 (P2 = –20 ~ –00 or +00 ~ +10)"),
        new(121, "PRMTRC EQ1 BWTH", 2, "01 ~ 10"),
        new(122, "PRMTRC EQ2 FREQ", 2, "00: OFF 01: 700 02: 800 03: 900 04: 1000 05: 1100 06: 1200 07: 1300 08: 1400 09: 1500 Hz"),
        new(123, "PRMTRC EQ2 LEVEL", 3, "–20 ~ 0 ~ +10 (P2 = –20 ~ –00 or +00 ~ +10)"),
        new(124, "PRMTRC EQ2 BWTH", 2, "01 ~ 10"),
        new(125, "PRMTRC EQ3 FREQ", 2, "00 : OFF 01: 1500 02: 1600 03: 1700 04: 1800 05: 1900 06: 2000 ~ 18: 3200 Hz"),
        new(126, "PRMTRC EQ3 LEVEL", 3, "–20 ~ 0 ~ +10 (P2 = –20 ~ –00 or +00 ~ +10)"),
        new(127, "PRMTRC EQ3 BWTH", 2, "01 ~ 10"),
        new(128, "P-PRMTRC EQ1 FREQ", 2, "00 : OFF 01: 100 02: 200 03: 300 04: 400 05: 500 06: 600 07: 700 Hz"),
        new(129, "P-PRMTRC EQ1 LEVEL", 3, "–20 ~ 0 ~ +10 (P2 = –20 ~ –00 or +00 ~ +10)"),
        new(130, "P-PRMTRC EQ1 BWTH", 2, "01 ~ 10"),
        new(131, "P-PRMTRC EQ2 FREQ", 2, "00: OFF 01: 700 02: 800 03: 900 04: 1000 05: 1100 06: 1200 07: 1300 08: 1400 09: 1500 Hz"),
        new(132, "P-PRMTRC EQ2 LEVEL", 3, "–20 ~ 0 ~ +10 (P2 = –20 ~ –00 or +00 ~ +10)"),
        new(133, "P-PRMTRC EQ2 BWTH", 2, "01 ~ 10"),
        new(134, "P-PRMTRC EQ3 FREQ", 2, "00 : OFF 01: 1500 02: 1600 03: 1700 04: 1800 05: 1900 06: 2000 ~ 18: 3200 Hz"),
        new(135, "P-PRMTRC EQ3 LEVEL", 3, "–20 ~ 0 ~ +10 (P2 = –20 ~ –00 or +00 ~ +10)"),
        new(136, "P-PRMTRC EQ3 BWTH", 2, "01 ~ 10"),
        new(137, "HF TX MAX POWER", 3, "5 ~ 100 (P2 = 005 ~ 100)"),
        new(138, "50M TX MAX POWER", 3, "5 ~ 100 (P2 = 005 ~ 100)"),
        new(139, "144M TX MAX POWER", 3, "5 ~ 50 (P2 = 005 ~ 050)"),
        new(140, "430M TX MAX POWER", 3, "5 ~ 50 (P2 = 005 ~ 050)"),
        new(141, "TUNER SELECT", 1, "0: OFF 1: INTERNAL 2: EXTERNAL 3: ATAS 4: LAMP"),
        new(142, "VOX SELECT", 1, "0: MIC 1: DATA"),
        new(143, "VOX GAIN", 3, "000 ~ 100"),
        new(144, "VOX DELAY", 4, "30 ~ 3000 msec (P2 = 0030 ~ 3000, 10 msec/step)"),
        new(145, "ANTI VOX GAIN", 3, "000 ~ 100"),
        new(146, "DATA VOX GAIN", 3, "000 ~ 100"),
        new(147, "DATA VOX DELAY", 4, "30 ~ 3000 msec (P2 = 0030 ~ 3000)"),
        new(148, "ANTI DVOX GAIN", 3, "000 ~ 100"),
        new(149, "EMERGENCY FREQ TX", 1, "0: DISABLE 1: ENABLE"),
        new(150, "PRT/WIRES FREQ", 1, "0: MANUAL 1: PRESET"),
        new(151, "PRESET FREQUENCY", 8, "00030000 ~ 47000000"),
        new(152, "SEARCH SETUP", 1, "0: HISTORY 1: ACTIVITY"),
        new(153, "WIRES DG-ID", 2, "00: AUTO 01: DG-ID 01 ~ 99: DG-ID 99"),
    };

    public static MenuItem? Get(int number) => number is >= 1 and <= 153 ? Items[number - 1] : null;

    /// <summary>
    /// Legge tutti i menu (solo letture EXnnn;) attraverso la coda unica.
    /// Risultato: numero → valore grezzo, oppure null se la voce non ha risposto (timeout o "?;").
    /// </summary>
    public static async Task<Dictionary<int, string?>> ReadAllAsync(CatController cat, IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        var result = new Dictionary<int, string?>();
        foreach (var item in Items)
        {
            ct.ThrowIfCancellationRequested();
            try { result[item.Number] = item.RawValue(await cat.QueryAsync(item.ReadCommand, TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false)); }
            catch (TimeoutException) { result[item.Number] = null; }
            catch (CatException) when (cat.IsConnected) { result[item.Number] = null; }
            progress?.Report(item.Number);
        }
        return result;
    }
}
