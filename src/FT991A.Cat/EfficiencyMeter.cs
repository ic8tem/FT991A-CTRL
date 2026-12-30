using System.Globalization;
using System.Text;

namespace FT991A.Ctrl.Cat;

/// <summary>Una trasmissione nello storico dell'efficienza del finale: valori medi dei campioni con potenza in uscita.</summary>
public sealed record EfficiencyRecord(
    DateTime Utc, double Seconds, long? Hz, char? Mode,
    double RxWatts, double Volts, double Amps, double AbsorbedWatts, double FinalWatts, double RfWatts,
    double Percent, double? Swr);

/// <summary>Valori istantanei del multimetro. AmpsEstimated: corrente oltre i punti misurati della tabella.</summary>
public sealed record PowerReading(double? Volts, double? Amps, bool AmpsEstimated, double? FinalWatts, double? TotalWatts, double? IdleWatts, double? RfWatts);

/// <summary>
/// Efficienza del finale (metodo di IC8TEM): potenza RF / potenza assorbita dal solo finale, senza i circuiti dell'apparato.
/// Secondo i manuali RM7 (ID) è la corrente dei soli finali: si tara con l'amperometro fra J4006 e J4007 della HF-PA Unit,
/// quindi efficienza = potenza RF / (VDD × ID) e non c'è altro da togliere. Se però in ricezione RM7 supera
/// <see cref="TotalThresholdAmps"/>, la radio misura il totale: allora si toglie <see cref="CircuitAmps"/>. Da verificare sulla radio.
/// La corrente di riposo (IDQ) è consumo del finale e non si toglie mai.
/// Riceve gli stati del poller, nell'ordine; non parla con la radio.
/// </summary>
public sealed class EfficiencyMeter
{
    /// <summary>RM7 in ricezione oltre questa corrente: non è il solo finale (che in ricezione non assorbe) ma il totale.</summary>
    public const double TotalThresholdAmps = 1.0;
    /// <summary>Assorbimento in ricezione dai manuali Yaesu (con segnale), A.</summary>
    public const double DefaultCircuitAmps = 2.2;
    /// <summary>Corrente di riposo della coppia di finali HF/50 MHz: 1,5 A ciascuno (Technical Supplement, ALIGNMENT-15).</summary>
    public const double DefaultIdqAmps = 3.0;
    /// <summary>Sotto questa efficienza si avvisa.</summary>
    public const double AlarmPercent = 20;
    /// <summary>Un campione sotto questa potenza (pause della voce, tasto alzato) non conta.</summary>
    public const double MinSampleWatts = 4;
    private const int MinSamples = 3;

    /// <summary>Corrente dei circuiti dell'apparato (A), assunta uguale in ricezione e in trasmissione.</summary>
    public double CircuitAmps { get; set; } = DefaultCircuitAmps;
    /// <summary>Corrente di riposo della coppia di finali HF/50 MHz (A).</summary>
    public double IdqAmps { get; set; } = DefaultIdqAmps;
    /// <summary>L'avviso vale solo da questa potenza in su: a bassa potenza un finale lineare rende poco per natura.</summary>
    public double AlarmMinWatts { get; set; } = 20;

    /// <summary>Potenza dei circuiti dell'apparato, W; null finché non è stata letta la tensione.</summary>
    public double? RxWatts { get; private set; }
    /// <summary>RM7 in ricezione (media), A; null finché non è stato letto.</summary>
    public double? RxIdAmps { get; private set; }
    /// <summary>RM7 comprende anche i circuiti dell'apparato.</summary>
    public bool MeasuresTotal => RxIdAmps > TotalThresholdAmps;
    /// <summary>Efficienza % della trasmissione in corso, oppure dell'ultima; null se non c'è una misura valida.</summary>
    public double? Percent { get; private set; }
    /// <summary>Potenza assorbita dal finale nell'ultima misura, W.</summary>
    public double? FinalWatts { get; private set; }

    /// <summary>Fine di una trasmissione con una misura valida.</summary>
    public event Action<EfficiencyRecord>? Completed;
    /// <summary>Efficienza sotto AlarmPercent (percento, watt RF): una volta sola per trasmissione.</summary>
    public event Action<double, double>? Low;

    private bool _tx;
    private DateTime _txStart, _rxStart, _lastSample;
    private long _seen;
    private int _n, _nSwr;
    private double _sumV, _sumA, _sumAbs, _sumFinal, _sumRf, _sumSwr;
    private long? _hz;
    private char? _mode;
    private bool _alarmed;

    /// <summary>Efficienza in percento, o null se il conto non ha senso (niente RF, finale ≤ 1 W, oltre il 100%).</summary>
    public static double? Compute(double rfWatts, double finalWatts)
    {
        if (rfWatts <= 0 || finalWatts <= 1) return null;
        var p = 100 * rfWatts / finalWatts;
        return p > 100 ? null : p;
    }

    /// <summary>Potenze da una lettura di tensione e RM7: il solo finale e il totale della radio (stimato con CircuitAmps).</summary>
    public (double Final, double Total) Split(double volts, double idAmps) => MeasuresTotal
        ? (Math.Max(0, volts * (idAmps - CircuitAmps)), volts * idAmps)
        : (volts * idAmps, volts * (idAmps + CircuitAmps));

    /// <summary>Assorbimento in trasmissione a zero RF, W: circuiti più IDQ. Null sopra i 50 MHz: lì il finale è un altro.</summary>
    public double? IdleWatts(double volts, long? hz) =>
        hz is > 0 and < 100_000_000 ? volts * (CircuitAmps + IdqAmps) : null;

    /// <summary>Valori del momento per il multimetro; ciò che la radio non ha ancora dato resta null.</summary>
    public PowerReading Read(RadioState s)
    {
        double? volts = s.VddRaw is int v ? Ft991.SupplyVolts(v) : null;
        var raw = s.Tx ? s.IdRaw : s.IdRxRaw;
        double? amps = raw is int i ? Ft991.CurrentAmps(i) : null;
        double? final = null, total = null;
        if (volts is double u && amps is double a) (final, total) = Split(u, a);
        return new PowerReading(volts, amps, raw is int r && Ft991.CurrentIsEstimated(r), final, total,
            volts is double w ? IdleWatts(w, s.Split == true ? s.VfoB : s.VfoA) : null,
            s.Tx && s.PoRaw is int po ? Ft991.PowerWatts(po) : null);
    }

    public void Update(RadioState s, DateTime utc)
    {
        if (s.Tx != _tx)
        {
            if (_tx) Finish();
            _tx = s.Tx;
            if (_tx) Begin(utc); else _rxStart = utc;
        }
        if (s.DcSample == _seen) return;     // nessuna lettura nuova di tensione e corrente
        _seen = s.DcSample;

        if (!s.Tx) { Receive(s, utc); return; }
        if (s.IdRaw is not int id || s.VddRaw is not int vdd || s.PoRaw is not int po) return;
        if ((utc - _txStart).TotalSeconds < 0.4) return;     // strumenti ancora in movimento
        var watts = Ft991.PowerWatts(po);
        if (watts < MinSampleWatts) return;

        double v = Ft991.SupplyVolts(vdd), a = Ft991.CurrentAmps(id);
        _n++;
        _lastSample = utc;
        var (final, total) = Split(v, a);
        RxWatts = v * CircuitAmps;
        _sumV += v; _sumA += a; _sumAbs += total; _sumFinal += final; _sumRf += watts;
        if (s.SwrRaw is int swr) { _sumSwr += Ft991.SwrRatio(swr); _nSwr++; }
        _hz = s.Split == true ? s.VfoB : s.VfoA;
        _mode = s.Mode;

        // rapporto fra le medie: un campione di potenza e corrente non proprio contemporanei pesa poco
        var rf = _sumRf / _n;
        FinalWatts = _sumFinal / _n;
        Percent = Compute(rf, FinalWatts.Value);
        if (!_alarmed && Percent < AlarmPercent && rf >= AlarmMinWatts && _n >= 5 && (utc - _txStart).TotalSeconds >= 3)
        {
            _alarmed = true;
            Low?.Invoke(Percent.Value, rf);
        }
    }

    /// <summary>Collegamento caduto: chiude la trasmissione in corso e dimentica la misura in ricezione.</summary>
    public void Reset()
    {
        if (_tx) Finish();
        _tx = false;
        _seen = 0;
        _rxStart = default;
        RxWatts = RxIdAmps = null;
    }

    private void Receive(RadioState s, DateTime utc)
    {
        if (s.VddRaw is not int vdd) return;
        if ((utc - _rxStart).TotalSeconds < 1) return;       // coda della trasmissione
        RxWatts = Ft991.SupplyVolts(vdd) * CircuitAmps;
        if (s.IdRxRaw is not int raw) return;
        var a = Ft991.CurrentAmps(raw);
        RxIdAmps = RxIdAmps is double old ? old + 0.2 * (a - old) : a;
    }

    private void Begin(DateTime utc)
    {
        _txStart = _lastSample = utc;
        _n = _nSwr = 0;
        _sumV = _sumA = _sumAbs = _sumFinal = _sumRf = _sumSwr = 0;
        _alarmed = false;
        Percent = null;
        FinalWatts = null;
    }

    private void Finish()
    {
        if (_n < MinSamples || Percent is not double p || RxWatts is not double rx) return;
        Completed?.Invoke(new EfficiencyRecord(_txStart, (_lastSample - _txStart).TotalSeconds, _hz, _mode,
            rx, _sumV / _n, _sumA / _n, _sumAbs / _n, _sumFinal / _n, _sumRf / _n, p,
            _nSwr > 0 ? _sumSwr / _nSwr : null));
    }
}

/// <summary>
/// Storico su file: testo con «;» e virgola decimale, si apre direttamente in Excel. Una riga per trasmissione.
/// Gli errori del disco arrivano al chiamante.
/// </summary>
public sealed class EfficiencyLog
{
    private const string Header =
        "UTC;Secondi;Hz;Modo;P ricezione W;Tensione V;Corrente A;P assorbita W;P finale W;P RF W;Efficienza %;ROS";
    private static readonly CultureInfo It = CultureInfo.GetCultureInfo("it-IT");
    private readonly object _lock = new();

    public string FilePath { get; }
    public EfficiencyLog(string path) => FilePath = path;

    public void Append(EfficiencyRecord r)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var text = Format(r) + Environment.NewLine;
            if (File.Exists(FilePath)) File.AppendAllText(FilePath, text, new UTF8Encoding(false));
            else File.WriteAllText(FilePath, Header + Environment.NewLine + text, new UTF8Encoding(true));
        }
    }

    /// <summary>Le ultime <paramref name="max"/> righe, dalla più vecchia; quelle illeggibili si saltano.</summary>
    public IReadOnlyList<EfficiencyRecord> Load(int max = 5000)
    {
        lock (_lock)
        {
            if (!File.Exists(FilePath)) return Array.Empty<EfficiencyRecord>();
            return File.ReadLines(FilePath).TakeLast(max).Select(Parse).OfType<EfficiencyRecord>().ToList();
        }
    }

    public void Clear() { lock (_lock) File.Delete(FilePath); }

    public static string Format(EfficiencyRecord r) => string.Join(';',
        r.Utc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), N(r.Seconds),
        r.Hz?.ToString(CultureInfo.InvariantCulture) ?? "", r.Mode is char m ? Ft991.ModeName(m) : "",
        N(r.RxWatts), N(r.Volts), N(r.Amps), N(r.AbsorbedWatts), N(r.FinalWatts), N(r.RfWatts), N(r.Percent),
        r.Swr is double swr ? swr.ToString("0.00", It) : "");

    public static EfficiencyRecord? Parse(string line)
    {
        var f = line.Split(';');
        if (f.Length < 12 || !DateTime.TryParseExact(f[0], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc)) return null;
        var v = new double[7];
        for (var i = 0; i < 7; i++) if (!double.TryParse(f[4 + i], NumberStyles.Float, It, out v[i])) return null;
        double.TryParse(f[1], NumberStyles.Float, It, out var sec);
        long? hz = long.TryParse(f[2], NumberStyles.None, CultureInfo.InvariantCulture, out var h) ? h : null;
        char? mode = null;
        foreach (var (code, name) in Ft991.Modes) if (name == f[3]) mode = code;
        double? swr = double.TryParse(f[11], NumberStyles.Float, It, out var s) ? s : null;
        return new EfficiencyRecord(utc, sec, hz, mode, v[0], v[1], v[2], v[3], v[4], v[5], v[6], swr);
    }

    private static string N(double v) => v.ToString("0.0", It);
}
