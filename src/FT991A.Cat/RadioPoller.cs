using System.Diagnostics;

namespace FT991A.Ctrl.Cat;

public sealed class RadioState
{
    public long? VfoA;
    public long? VfoB;
    public char? Mode;
    public bool Tx;
    public int? SMeter;     // SM0, 0-255
    public int? PoRaw;      // RM5, 0-255
    public int? SwrRaw;     // RM6, 0-255 (poco affidabile su VHF/UHF)
    public int? AlcRaw;     // RM4, 0-255
    public int? AfGain;     // AG0, 0-255
    public int? RfGain;     // RG0, 0-255
    public int? Squelch;    // SQ0, 0-100
    public int? Power;      // PC, 5-100 W
    public int? MicGain;    // MG, 0-100
    public bool? Nb;        // NB0
    public bool? Nr;        // NR0
    public bool? Att;       // RA0
    public int? Preamp;     // PA0: 0 IPO, 1 AMP1, 2 AMP2
    public int Timeouts;
    public int Errors;
    public double CycleMs;

    public RadioState Clone() => (RadioState)MemberwiseClone();
}

/// <summary>Interroga ciclicamente la radio attraverso la coda unica del CatController.</summary>
public sealed class RadioPoller
{
    private readonly CatController _cat;
    public event Action<RadioState>? StateUpdated;
    public TimeSpan Interval { get; set; } = TimeSpan.FromMilliseconds(150);

    public RadioPoller(CatController cat) => _cat = cat;

    public async Task RunAsync(CancellationToken ct)
    {
        var s = new RadioState();
        var cycle = 0;
        var sw = new Stopwatch();
        while (!ct.IsCancellationRequested && _cat.IsConnected)
        {
            sw.Restart();
            try
            {
                s.VfoA = Ft991.ParseLong(await Q("FA;", s, ct), "FA") ?? s.VfoA;
                var tx = Ft991.ParseInt(await Q("TX;", s, ct), "TX", 1);
                if (tx is int t) s.Tx = t != 0;

                if (s.Tx)
                {
                    s.PoRaw = Ft991.ParseInt(await Q("RM5;", s, ct), "RM5", 3) ?? s.PoRaw;
                    s.SwrRaw = Ft991.ParseInt(await Q("RM6;", s, ct), "RM6", 3) ?? s.SwrRaw;
                    s.AlcRaw = Ft991.ParseInt(await Q("RM4;", s, ct), "RM4", 3) ?? s.AlcRaw;
                }
                else
                {
                    s.SMeter = Ft991.ParseInt(await Q("SM0;", s, ct), "SM0", 3) ?? s.SMeter;
                    s.PoRaw = 0; s.AlcRaw = 0;
                }

                if (cycle % 3 == 0)
                {
                    s.VfoB = Ft991.ParseLong(await Q("FB;", s, ct), "FB") ?? s.VfoB;
                    s.Mode = Ft991.ParseChar(await Q("MD0;", s, ct), "MD0") ?? s.Mode;
                }

                if (cycle % 10 == 0)
                {
                    s.AfGain = Ft991.ParseInt(await Q("AG0;", s, ct), "AG0") ?? s.AfGain;
                    s.RfGain = Ft991.ParseInt(await Q("RG0;", s, ct), "RG0") ?? s.RfGain;
                    s.Squelch = Ft991.ParseInt(await Q("SQ0;", s, ct), "SQ0") ?? s.Squelch;
                    s.Power = Ft991.ParseInt(await Q("PC;", s, ct), "PC") ?? s.Power;
                    s.MicGain = Ft991.ParseInt(await Q("MG;", s, ct), "MG") ?? s.MicGain;
                    var nb = Ft991.ParseInt(await Q("NB0;", s, ct), "NB0"); if (nb is int a) s.Nb = a != 0;
                    var nr = Ft991.ParseInt(await Q("NR0;", s, ct), "NR0"); if (nr is int b) s.Nr = b != 0;
                    var ra = Ft991.ParseInt(await Q("RA0;", s, ct), "RA0"); if (ra is int c) s.Att = c != 0;
                    s.Preamp = Ft991.ParseInt(await Q("PA0;", s, ct), "PA0") ?? s.Preamp;
                }
            }
            catch (InvalidOperationException) { break; }   // CAT non connesso
            catch (OperationCanceledException) { break; }

            s.CycleMs = sw.Elapsed.TotalMilliseconds;
            StateUpdated?.Invoke(s.Clone());
            cycle++;
            try { await Task.Delay(Interval, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task<string?> Q(string command, RadioState s, CancellationToken ct)
    {
        try { return await _cat.QueryAsync(command, null, ct).ConfigureAwait(false); }
        catch (TimeoutException) { s.Timeouts++; return null; }
        catch (CatException) { s.Errors++; return null; }
    }
}
