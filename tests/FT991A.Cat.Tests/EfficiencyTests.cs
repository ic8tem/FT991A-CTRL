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
        // 13,8 V × 20 A = 276 W al finale; 100 W RF → 36,2%
        Assert.Equal(36.23, EfficiencyMeter.Compute(100, 276)!.Value, 2);
        Assert.Null(EfficiencyMeter.Compute(0, 276));
        Assert.Null(EfficiencyMeter.Compute(50, 0));       // finale senza assorbimento
        Assert.Null(EfficiencyMeter.Compute(300, 276));    // oltre il 100%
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
    public void Se_RM7_misura_il_totale_si_tolgono_i_circuiti()
    {
        var (m, done, _) = Run(rxId: 23, txId: 107, po: 100, txSeconds: 5);    // RX ≈ 2,2 A: RM7 non è il solo finale
        Assert.True(m.MeasuresTotal);
        var r = Assert.Single(done);
        Assert.Equal(13.8 * (10 - 2.2), r.FinalWatts, 3);
        Assert.Equal(138, r.AbsorbedWatts, 3);
    }

    [Fact]
    public void Con_RM7_del_solo_finale_i_circuiti_entrano_solo_nel_totale()
    {
        var (m, done, _) = Run(rxId: 0, txId: 107, po: 150, txSeconds: 5);
        Assert.False(m.MeasuresTotal);
        var r = Assert.Single(done);
        Assert.Equal(138, r.FinalWatts, 3);
        Assert.Equal(13.8 * 12.2, r.AbsorbedWatts, 3);
        Assert.Equal(13.8 * 2.2, r.RxWatts, 3);
    }

    [Fact]
    public void Assorbimento_a_zero_RF_solo_in_HF_e_50_MHz()
    {
        var m = new EfficiencyMeter();
        Assert.Equal(13.8 * 5.2, m.IdleWatts(13.8, 14_200_000)!.Value, 6);     // 2,2 A + 3,0 A
        Assert.NotNull(m.IdleWatts(13.8, 50_313_000));
        Assert.Null(m.IdleWatts(13.8, 144_300_000));
        Assert.Null(m.IdleWatts(13.8, null));
    }

    [Fact]
    public void Letture_del_multimetro()
    {
        var m = new EfficiencyMeter();
        var rx = m.Read(new RadioState { VddRaw = 192, IdRxRaw = 0, VfoA = 14_074_000 });
        Assert.Equal(0, rx.FinalWatts!.Value, 6);
        Assert.Equal(13.8 * 2.2, rx.TotalWatts!.Value, 6);
        Assert.Null(rx.RfWatts);

        // split: conta la banda del VFO B; oltre 10 A la corrente è una stima
        var tx = m.Read(new RadioState { Tx = true, Split = true, VddRaw = 192, IdRaw = 180, PoRaw = 150, VfoA = 14_074_000, VfoB = 145_000_000 });
        Assert.True(tx.AmpsEstimated);
        Assert.Null(tx.IdleWatts);
        Assert.Equal(54, tx.RfWatts!.Value, 3);

        // appena in trasmissione RM7 non è ancora arrivato: niente numeri inventati
        var start = m.Read(new RadioState { Tx = true, VddRaw = 192, IdRxRaw = 0 });
        Assert.Null(start.Amps);
        Assert.Null(start.FinalWatts);
        Assert.Null(start.TotalWatts);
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
