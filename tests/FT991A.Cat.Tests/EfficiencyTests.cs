using FT991A.Ctrl.Cat;

namespace FT991A.Cat.Tests;

public class EfficiencyTests
{
    private static readonly DateTime T0 = new(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>Fa scorrere ricezione, trasmissione e di nuovo ricezione con letture ogni mezzo secondo.</summary>
    private static (EfficiencyMeter M, List<EfficiencyRecord> Done, List<double> Low) Run(int rxId, int txId, int po, double txSeconds, Action<EfficiencyMeter>? setup = null)
    {
        var m = new EfficiencyMeter();
        setup?.Invoke(m);
        var done = new List<EfficiencyRecord>(); var low = new List<double>();
        m.Completed += done.Add;
        m.Low += (p, _) => low.Add(p);
        long n = 0; var t = T0;
        for (var i = 0; i < 6; i++, t = t.AddSeconds(0.5))
            m.Update(new RadioState { VddRaw = 192, IdRxRaw = rxId, DcSample = ++n }, t);
        for (var end = t.AddSeconds(txSeconds); t < end; t = t.AddSeconds(0.5))
            m.Update(new RadioState { Tx = true, VddRaw = 192, IdRaw = txId, PoRaw = po, SwrRaw = 12, VfoA = 14_074_000, Mode = 'C', DcSample = ++n }, t);
        m.Update(new RadioState { VddRaw = 192, IdRxRaw = rxId, DcSample = ++n }, t);
        return (m, done, low);
    }

    [Fact]
    public void Formula_di_IC8TEM()
    {
        // 13,8 V: RX 2 A = 27,6 W; TX 20 A = 276 W; finale = 276 − 1,05 × 27,6 = 247,02 W; 100 W RF → 40,5%
        Assert.Equal(40.48, EfficiencyMeter.Compute(100, 276, 27.6)!.Value, 2);
        Assert.Null(EfficiencyMeter.Compute(0, 276, 27.6));
        Assert.Null(EfficiencyMeter.Compute(50, 20, 27.6));      // finale negativo
        Assert.Null(EfficiencyMeter.Compute(300, 276, 27.6));    // oltre il 100%
    }

    [Fact]
    public void Una_trasmissione_finisce_nello_storico()
    {
        var (m, done, low) = Run(rxId: 0, txId: 107, po: 150, txSeconds: 5);   // 10 A × 13,8 V = 138 W, 54 W RF
        var r = Assert.Single(done);
        Assert.Equal(54 / 138.0 * 100, r.Percent, 3);
        Assert.Equal(54, r.RfWatts, 3);
        Assert.Equal(138, r.FinalWatts, 3);
        Assert.Equal(1.0, r.Swr!.Value, 3);
        Assert.Equal(14_074_000, r.Hz);
        Assert.Equal(r.Percent, m.Percent);
        Assert.Empty(low);
    }

    [Fact]
    public void La_ricezione_si_sottrae_con_il_cinque_per_cento()
    {
        var (m, done, _) = Run(rxId: 53, txId: 107, po: 100, txSeconds: 5);    // RX 5 A = 69 W; finale = 138 − 72,45
        Assert.Equal(69, m.RxWatts!.Value, 3);
        Assert.Equal(138 - 1.05 * 69, Assert.Single(done).FinalWatts, 3);
    }

    [Fact]
    public void Corrente_in_ricezione_scritta_a_mano()
    {
        var (m, _, _) = Run(rxId: 0, txId: 107, po: 150, txSeconds: 3, m => m.ManualRxAmps = 2);
        Assert.Equal(27.6, m.RxWatts!.Value, 3);
    }

    [Fact]
    public void Sotto_il_venti_avvisa_una_volta_sola()
    {
        var (_, done, low) = Run(rxId: 0, txId: 107, po: 100, txSeconds: 10, m => m.AlarmMinWatts = 20);   // 26 W su 138 = 18,8%
        Assert.Single(low);
        Assert.Single(done);
    }

    [Fact]
    public void Niente_avviso_a_bassa_potenza_e_sopra_il_venti()
    {
        Assert.Empty(Run(0, 107, 50, 10).Low);     // 8 W: sotto la soglia di potenza
        Assert.Empty(Run(0, 107, 120, 10).Low);    // 37 W: 27%, solo storico
    }

    [Fact]
    public void Trasmissioni_brevissime_o_senza_potenza_non_si_registrano()
    {
        Assert.Empty(Run(0, 107, 150, 1).Done);
        Assert.Empty(Run(0, 20, 0, 5).Done);
    }

    [Fact]
    public void Storico_su_file_scritto_e_riletto()
    {
        var path = Path.Combine(Path.GetTempPath(), "ft991a-eff-" + Guid.NewGuid().ToString("N"), "e.csv");
        try
        {
            var log = new EfficiencyLog(path);
            Assert.Empty(log.Load());
            var r = Run(16, 107, 150, 5).Done[0];
            log.Append(r); log.Append(r with { Swr = null, Hz = null, Mode = null });
            var back = log.Load();
            Assert.Equal(2, back.Count);
            Assert.Equal(r.Utc, back[0].Utc);
            Assert.Equal(r.Percent, back[0].Percent, 1);
            Assert.Equal('C', back[0].Mode);
            Assert.Null(back[1].Swr);
            Assert.Contains(",", File.ReadAllLines(path)[1]);      // virgola decimale
            log.Clear();
            Assert.Empty(log.Load());
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { } }
    }

    // ---------------------------------------------------------------- AGC

    [Theory]
    [InlineData(0, 0)] [InlineData(1, 1)] [InlineData(2, 2)] [InlineData(3, 3)] [InlineData(4, 1)] [InlineData(5, 2)] [InlineData(6, 3)]
    public void Slot_AGC(int gt0, int slot) => Assert.Equal(slot, Ft991.AgcSlot(gt0));

    [Theory]
    [InlineData(1, 300, "EX0010300;")] [InlineData(2, 711, "EX0020720;")] [InlineData(3, 9999, "EX0034000;")] [InlineData(1, 0, "EX0010020;")]
    public void Comando_tempo_AGC(int slot, int ms, string cmd) => Assert.Equal(cmd, Ft991.SetAgcDelay(slot, ms));

    [Fact]
    public async Task Il_poller_legge_il_tempo_dell_AGC_in_uso()
    {
        await using var h = new CatHarness();
        h.Radio.Generic["GT0"] = "3";
        var poller = new RadioPoller(h.Cat) { Interval = TimeSpan.FromMilliseconds(5) };
        RadioState? last = null;
        poller.StateUpdated += s => last = s;
        using var cts = new CancellationTokenSource();
        var run = poller.RunAsync(cts.Token);
        await Wait.Until(() => last is { AgcDelaySlot: 3, AgcDelay: 3000 });

        await h.Cat.SetAsync("GT01;");
        await h.Cat.SetAsync(Ft991.SetAgcDelay(1, 500));
        poller.RequestAgc();
        await Wait.Until(() => last is { AgcDelaySlot: 1, AgcDelay: 500 });

        await h.Cat.SetAsync("GT00;");
        poller.RequestAgc();
        await Wait.Until(() => last is { AgcDelaySlot: 0, AgcDelay: null });
        Assert.Equal(0, last!.Errors);
        cts.Cancel();
        await run;
    }

    [Theory]
    [InlineData(10)] [InlineData(50)] [InlineData(100)]
    public void Scala_della_lancetta_inversa_dei_watt(double w) => Assert.Equal(w, Ft991.PowerWatts((int)Math.Round(Ft991.RawFromWatts(w))), 0);
}
