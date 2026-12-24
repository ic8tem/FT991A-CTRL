using System.Diagnostics;

namespace FT991A.Ctrl.Cat;

public sealed class RadioState
{
    public long? VfoA;
    public long? VfoB;
    public char? Mode;
    public bool Tx;
    public bool? Split;     // FT: TX su VFO B
    public int? SMeter;     // SM0, 0-255
    public int? PoRaw;      // RM5, 0-255
    public int? SwrRaw;     // RM6, 0-255 (poco affidabile su VHF/UHF)
    public int? AlcRaw;     // RM4, 0-255
    public int? IdRaw;      // RM7, corrente assorbita (solo in TX)
    public int? IdRxRaw;    // RM7 letto in ricezione (per l'efficienza del finale)
    public long DcSample;   // cresce a ogni lettura riuscita di tensione e corrente insieme
    public int? VddRaw;     // RM8, tensione di alimentazione
    public int? AfGain;     // AG0, 0-255
    public int? RfGain;     // RG0, 0-255
    public int? Squelch;    // SQ0, 0-100
    public int? Power;      // PC, 5-100 W
    public int? MicGain;    // MG, 0-100
    public bool? Nb;        // NB0
    public bool? Nr;        // NR0
    public bool? Att;       // RA0
    public int? Preamp;     // PA0: 0 IPO, 1 AMP1, 2 AMP2

    // Filtri (gruppo letto ogni 10 cicli)
    public int? Agc;        // GT0: 0 OFF, 1 FAST, 2 MID, 3 SLOW, 4-6 AUTO
    public int? AgcDelay;   // EX001/002/003: tempo in ms dell'AGC in uso
    public int AgcDelaySlot;// a quale AGC si riferisce AgcDelay: 1 FAST, 2 MID, 3 SLOW, 0 nessuno
    public int? Width;      // SH0: indice 00-21
    public int? Shift;      // IS0: ±1200 Hz
    public bool? Nar;       // NA0
    public int? NbLevel;    // NL0: 0-10
    public int? DnrLevel;   // RL0: 1-15
    public bool? Dnf;       // BC0
    public bool? Notch;     // BP00
    public int? NotchFreq;  // BP01: ×10 Hz
    public bool? Contour;   // CO00
    public int? ContourFreq;// CO01: Hz
    public bool? Apf;       // CO02
    public int? ClarOffset; // IF: Hz
    public bool? Rit;       // IF / RT
    public bool? Xit;       // IF / XT

    // Trasmissione e CW (gruppo letto ogni 10 cicli)
    public bool? Monitor;   // ML0
    public int? MonitorLevel; // ML1
    public bool? Proc;      // PR0
    public bool? MicEq;     // PR1
    public int? ProcLevel;  // PL
    public bool? Vox;       // VX
    public int? VoxGain;    // VG
    public int? VoxDelay;   // VD, ms
    public bool? Mox;       // MX
    public bool? BkIn;      // BI
    public bool? Keyer;     // KR
    public int? KeySpeed;   // KS, WPM
    public int? KeyPitch;   // KP: 00-75 (300-1050 Hz)
    public int? Tuner;      // AC: 0 off, 1 on, 2 sintonia in corso

    /// <summary>La porta è aperta ma la radio non risponde (spenta, cavo CAT staccato dalla radio): si interroga solo FA ogni tanto.</summary>
    public bool NoReply;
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
    /// <summary>Dopo quanti <c>FA;</c> di fila senza risposta la radio è «muta».</summary>
    public int NoReplyAfter { get; set; } = 3;
    /// <summary>Con la radio muta, ogni quanto si riprova con un solo <c>FA;</c>.</summary>
    public TimeSpan NoReplyRetry { get; set; } = TimeSpan.FromSeconds(2);

    private int _agcRequested;

    public RadioPoller(CatController cat) => _cat = cat;

    /// <summary>Rilegge AGC e tempo di intervento al prossimo ciclo (dopo un cambio dal programma).</summary>
    public void RequestAgc() => Interlocked.Exchange(ref _agcRequested, 1);

    public async Task RunAsync(CancellationToken ct)
    {
        var s = new RadioState();
        var cycle = 0;
        var silent = 0;     // FA; consecutivi senza risposta
        var sw = new Stopwatch();
        while (!ct.IsCancellationRequested && _cat.IsConnected)
        {
            sw.Restart();
            try
            {
                if (s.NoReply)
                {
                    // radio muta: niente raffiche di timeout, un solo FA; ogni NoReplyRetry finché non risponde
                    try { await Task.Delay(NoReplyRetry, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                    var fa = Ft991.ParseLong(await Q("FA;", s, ct), "FA");
                    if (fa is null) { s.CycleMs = sw.Elapsed.TotalMilliseconds; StateUpdated?.Invoke(s.Clone()); continue; }
                    s.VfoA = fa;
                    s.NoReply = false;
                    silent = 0;
                    cycle = 0;      // si rilegge tutto
                }
                else
                {
                    int before = s.Timeouts;
                    var fa = Ft991.ParseLong(await Q("FA;", s, ct), "FA");
                    if (fa is null && s.Timeouts > before) silent++; else silent = 0;
                    s.VfoA = fa ?? s.VfoA;
                    if (silent >= NoReplyAfter)
                    {
                        s.NoReply = true;
                        s.Tx = false;
                        s.CycleMs = sw.Elapsed.TotalMilliseconds;
                        StateUpdated?.Invoke(s.Clone());
                        continue;
                    }
                    // FA; senza risposta: il resto del ciclo andrebbe in timeout uno per uno, si salta
                    if (silent > 0) goto Publish;
                }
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
                    s.PoRaw = 0; s.AlcRaw = 0; s.IdRaw = null;
                }

                // Alimentazione, tensione e corrente: in TX ogni 3 cicli, in RX ogni 10.
                if (cycle % (s.Tx ? 3 : 10) == 1)
                {
                    var id = Ft991.ParseInt(await Q("RM7;", s, ct), "RM7", 3);
                    var vdd = Ft991.ParseInt(await Q("RM8;", s, ct), "RM8", 3);
                    if (s.Tx) s.IdRaw = id ?? s.IdRaw; else s.IdRxRaw = id ?? s.IdRxRaw;
                    s.VddRaw = vdd ?? s.VddRaw;
                    if (id is not null && vdd is not null) s.DcSample++;
                }

                if (cycle % 3 == 0)
                {
                    s.VfoB = Ft991.ParseLong(await Q("FB;", s, ct), "FB") ?? s.VfoB;
                    s.Mode = Ft991.ParseChar(await Q("MD0;", s, ct), "MD0") ?? s.Mode;
                    s.Split = Ft991.ParseSplit(await Q("FT;", s, ct)) ?? s.Split;
                }

                if (cycle % 10 == 0)
                {
                    s.AfGain = Ft991.ParseInt(await Q("AG0;", s, ct), "AG0") ?? s.AfGain;
                    s.RfGain = Ft991.ParseInt(await Q("RG0;", s, ct), "RG0") ?? s.RfGain;
                    s.Squelch = Ft991.ParseInt(await Q("SQ0;", s, ct), "SQ0") ?? s.Squelch;
                    s.Power = Ft991.ParseInt(await Q("PC;", s, ct), "PC") ?? s.Power;
                    s.MicGain = Ft991.ParseInt(await Q("MG;", s, ct), "MG") ?? s.MicGain;
                    s.Nb = Bool(await Q("NB0;", s, ct), "NB0") ?? s.Nb;
                    s.Nr = Bool(await Q("NR0;", s, ct), "NR0") ?? s.Nr;
                    s.Att = Bool(await Q("RA0;", s, ct), "RA0") ?? s.Att;
                    s.Preamp = Ft991.ParseInt(await Q("PA0;", s, ct), "PA0") ?? s.Preamp;
                    s.KeySpeed = Ft991.ParseInt(await Q("KS;", s, ct), "KS") ?? s.KeySpeed;
                }

                if (cycle % 10 == 4 || Interlocked.Exchange(ref _agcRequested, 0) != 0)
                {
                    s.Agc = Ft991.ParseInt(await Q("GT0;", s, ct), "GT0") ?? s.Agc;
                    var slot = Ft991.AgcSlot(s.Agc);
                    var delay = slot == 0 ? null : Ft991.ParseInt(await Q($"EX{slot:D3};", s, ct), $"EX{slot:D3}");
                    if (delay is not null || slot != s.AgcDelaySlot) { s.AgcDelay = delay; s.AgcDelaySlot = slot; }
                }

                if (cycle % 10 == 4)
                {
                    s.Width = Ft991.ParseInt(await Q("SH0;", s, ct), "SH0") ?? s.Width;
                    s.Shift = Ft991.ParseSigned(await Q("IS0;", s, ct), "IS0") ?? s.Shift;
                    s.Nar = Bool(await Q("NA0;", s, ct), "NA0") ?? s.Nar;
                    s.NbLevel = Ft991.ParseInt(await Q("NL0;", s, ct), "NL0") ?? s.NbLevel;
                    s.DnrLevel = Ft991.ParseInt(await Q("RL0;", s, ct), "RL0") ?? s.DnrLevel;
                    s.Dnf = Bool(await Q("BC0;", s, ct), "BC0") ?? s.Dnf;
                    s.Notch = Bool(await Q("BP00;", s, ct), "BP00") ?? s.Notch;
                    s.NotchFreq = Ft991.ParseInt(await Q("BP01;", s, ct), "BP01") ?? s.NotchFreq;
                    s.Contour = Bool(await Q("CO00;", s, ct), "CO00") ?? s.Contour;
                    s.ContourFreq = Ft991.ParseInt(await Q("CO01;", s, ct), "CO01") ?? s.ContourFreq;
                    s.Apf = Bool(await Q("CO02;", s, ct), "CO02") ?? s.Apf;
                    if (Ft991.ParseIf(await Q("IF;", s, ct)) is { } info)
                    {
                        s.ClarOffset = info.ClarOffset; s.Rit = info.Rit; s.Xit = info.Xit;
                    }
                }

                if (cycle % 10 == 7)
                {
                    s.Monitor = Bool(await Q("ML0;", s, ct), "ML0") ?? s.Monitor;
                    s.MonitorLevel = Ft991.ParseInt(await Q("ML1;", s, ct), "ML1") ?? s.MonitorLevel;
                    s.Proc = Bool(await Q("PR0;", s, ct), "PR0") ?? s.Proc;
                    s.MicEq = Bool(await Q("PR1;", s, ct), "PR1") ?? s.MicEq;
                    s.ProcLevel = Ft991.ParseInt(await Q("PL;", s, ct), "PL") ?? s.ProcLevel;
                    s.Vox = Bool(await Q("VX;", s, ct), "VX") ?? s.Vox;
                    s.VoxGain = Ft991.ParseInt(await Q("VG;", s, ct), "VG") ?? s.VoxGain;
                    s.VoxDelay = Ft991.ParseInt(await Q("VD;", s, ct), "VD") ?? s.VoxDelay;
                    s.Mox = Bool(await Q("MX;", s, ct), "MX") ?? s.Mox;
                    s.BkIn = Bool(await Q("BI;", s, ct), "BI") ?? s.BkIn;
                    s.Keyer = Bool(await Q("KR;", s, ct), "KR") ?? s.Keyer;
                    s.KeyPitch = Ft991.ParseInt(await Q("KP;", s, ct), "KP") ?? s.KeyPitch;
                    s.Tuner = Ft991.ParseInt(await Q("AC;", s, ct), "AC") ?? s.Tuner;
                }
            }
            catch (InvalidOperationException) { break; }   // CAT non connesso
            catch (OperationCanceledException) { break; }

            Publish:
            s.CycleMs = sw.Elapsed.TotalMilliseconds;
            StateUpdated?.Invoke(s.Clone());
            cycle++;
            try { await Task.Delay(Interval, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private static bool? Bool(string? frame, string prefix) => Ft991.ParseInt(frame, prefix) is int v ? v != 0 : null;

    private async Task<string?> Q(string command, RadioState s, CancellationToken ct)
    {
        try { return await _cat.QueryAsync(command, null, ct).ConfigureAwait(false); }
        catch (TimeoutException) { s.Timeouts++; return null; }
        catch (CatException) { s.Errors++; return null; }
    }
}
