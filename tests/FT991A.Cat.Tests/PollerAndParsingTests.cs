using FT991A.Ctrl.Cat;
using FT991A.Sim;

namespace FT991A.Cat.Tests;

public class RadioPollerTests
{
    [Fact]
    public async Task Un_ciclo_completo_legge_tutto_lo_stato()
    {
        await using var h = new CatHarness();
        h.Radio.FreqA = 7_074_000; h.Radio.FreqB = 14_074_000; h.Radio.ModeA = 'C';
        h.Radio.SMeter = 130; h.Radio.AfGain = 100; h.Radio.RfGain = 200; h.Radio.Squelch = 5;
        h.Radio.Power = 25; h.Radio.MicGain = 40; h.Radio.Nb = 1; h.Radio.Nr = 0; h.Radio.Att = 1; h.Radio.Preamp = 2;

        var poller = new RadioPoller(h.Cat) { Interval = TimeSpan.FromMilliseconds(10) };
        var first = new TaskCompletionSource<RadioState>();
        poller.StateUpdated += s => first.TrySetResult(s);
        using var cts = new CancellationTokenSource();
        var run = poller.RunAsync(cts.Token);

        var s = await first.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await run;

        Assert.Equal(7_074_000, s.VfoA);
        Assert.Equal(14_074_000, s.VfoB);
        Assert.Equal('C', s.Mode);
        Assert.False(s.Tx);
        Assert.Equal(130, s.SMeter);
        Assert.Equal(100, s.AfGain);
        Assert.Equal(200, s.RfGain);
        Assert.Equal(5, s.Squelch);
        Assert.Equal(25, s.Power);
        Assert.Equal(40, s.MicGain);
        Assert.True(s.Nb);
        Assert.False(s.Nr);
        Assert.True(s.Att);
        Assert.Equal(2, s.Preamp);
        Assert.Equal(0, s.Timeouts);
        Assert.Equal(0, s.Errors);
    }

    [Fact]
    public async Task In_trasmissione_legge_PO_SWR_ALC()
    {
        await using var h = new CatHarness();
        h.Radio.Tx = 1; h.Radio.PoMeter = 150; h.Radio.SwrMeter = 30; h.Radio.AlcMeter = 60;

        var poller = new RadioPoller(h.Cat) { Interval = TimeSpan.FromMilliseconds(10) };
        var first = new TaskCompletionSource<RadioState>();
        poller.StateUpdated += s => first.TrySetResult(s);
        using var cts = new CancellationTokenSource();
        var run = poller.RunAsync(cts.Token);
        var s = await first.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await run;

        Assert.True(s.Tx);
        Assert.Equal(150, s.PoRaw);
        Assert.Equal(30, s.SwrRaw);
        Assert.Equal(60, s.AlcRaw);
        Assert.Equal(54, Ft991.PowerWatts(s.PoRaw!.Value), 1);
    }

    [Fact]
    public async Task Radio_muta_conta_i_timeout_senza_inventare_valori()
    {
        await using var h = new CatHarness(p => p.Faults.Mute = true);
        h.Cat.DefaultTimeout = TimeSpan.FromMilliseconds(30);

        var poller = new RadioPoller(h.Cat) { Interval = TimeSpan.FromMilliseconds(10) };
        var first = new TaskCompletionSource<RadioState>();
        poller.StateUpdated += s => first.TrySetResult(s);
        using var cts = new CancellationTokenSource();
        var run = poller.RunAsync(cts.Token);
        var s = await first.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await run;

        Assert.Null(s.VfoA);
        Assert.Null(s.Mode);
        Assert.Equal(1, s.Timeouts);    // FA; senza risposta: il resto del ciclo si salta
        Assert.False(s.NoReply);
    }

    [Fact]
    public async Task Radio_muta_passa_al_controllo_leggero_e_riprende_quando_risponde()
    {
        await using var h = new CatHarness(p => p.Faults.Mute = true);
        h.Cat.DefaultTimeout = TimeSpan.FromMilliseconds(30);
        h.Radio.FreqA = 14_030_000;

        var poller = new RadioPoller(h.Cat)
        {
            Interval = TimeSpan.FromMilliseconds(10),
            NoReplyRetry = TimeSpan.FromMilliseconds(50),
        };
        var states = new System.Collections.Concurrent.ConcurrentQueue<RadioState>();
        var mute = new TaskCompletionSource<RadioState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var back = new TaskCompletionSource<RadioState>(TaskCreationOptions.RunContinuationsAsynchronously);
        poller.StateUpdated += s =>
        {
            states.Enqueue(s);
            if (s.NoReply) mute.TrySetResult(s);
            else if (mute.Task.IsCompleted && s.Mode != null) back.TrySetResult(s);
        };
        using var cts = new CancellationTokenSource();
        var run = poller.RunAsync(cts.Token);

        var m = await mute.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3, m.Timeouts);    // tre FA; e basta, niente raffiche
        await Task.Delay(200);
        int during = states.Last().Timeouts;
        Assert.InRange(during, 4, 3 + 200 / 50 + 2);   // un solo FA; ogni NoReplyRetry

        h.Faults.Mute = false;
        var b = await back.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await run;

        Assert.False(b.NoReply);
        Assert.Equal(14_030_000, b.VfoA);
        Assert.NotNull(b.Mode);         // dopo la ripresa si rilegge tutto
    }

    [Fact]
    public async Task Il_poller_si_ferma_quando_la_porta_si_chiude()
    {
        var h = new CatHarness();
        var poller = new RadioPoller(h.Cat) { Interval = TimeSpan.FromMilliseconds(5) };
        var run = poller.RunAsync(CancellationToken.None);
        await Task.Delay(50);

        await h.Cat.DisconnectAsync();

        Assert.Same(run, await Task.WhenAny(run, Task.Delay(3000)));
    }
}

public class Ft991ParsingTests
{
    [Theory]
    [InlineData(7_074_000L, "7.074.000")]
    [InlineData(14_074_000L, "14.074.000")]
    [InlineData(432_200_000L, "432.200.000")]
    [InlineData(null, "--.---.---")]
    public void FormatHz_senza_zeri_iniziali(long? hz, string expected) => Assert.Equal(expected, Ft991.FormatHz(hz));

    [Theory]
    [InlineData("FA014074000;", "FA", 14_074_000L)]
    [InlineData("FA01407400;", "FA", 1_407_400L)]
    [InlineData("FB;", "FB", null)]
    [InlineData("FA0140x4000;", "FA", null)]
    [InlineData("FA014074000", "FA", null)]
    [InlineData("MD02;", "FA", null)]
    [InlineData(null, "FA", null)]
    public void ParseLong(string? frame, string prefix, long? expected) => Assert.Equal(expected, Ft991.ParseLong(frame, prefix));

    [Theory]
    [InlineData("RM5150000;", "RM5", 3, 150)]
    [InlineData("SM0130;", "SM0", 3, 130)]
    [InlineData("TX1;", "TX", 1, 1)]
    [InlineData("SM01;", "SM0", 3, null)]
    public void ParseInt(string frame, string prefix, int digits, int? expected)
        => Assert.Equal(expected, Ft991.ParseInt(frame, prefix, digits));

    [Theory]
    [InlineData("MD0C;", 'C')]
    [InlineData("MD02;", '2')]
    [InlineData("MD0;", null)]
    [InlineData("MD012;", null)]
    public void ParseChar(string frame, char? expected) => Assert.Equal(expected, Ft991.ParseChar(frame, "MD0"));

    [Theory]
    [InlineData(0, "S0")]
    [InlineData(130, "S9")]
    [InlineData(172, "S9+20")]
    [InlineData(255, "S9+60")]
    [InlineData(null, "—")]
    public void SMeterLabel(int? raw, string expected) => Assert.Equal(expected, Ft991.SMeterLabel(raw));

    [Fact]
    public void SetFrequency_formato_a_nove_cifre() => Assert.Equal("FA007074000;", Ft991.SetFrequency('A', 7_074_000));

    [Fact]
    public void Codici_banda_BS_accettati_dal_simulatore()
    {
        var radio = new Ft991Simulator();
        // Codici del manuale CAT: 60 m = 02, 2 m = 15, 70 cm = 16.
        Assert.Equal(new[] { "00", "01", "02", "03", "04", "05", "06", "07", "08", "09", "10", "15", "16" }, Ft991.Bands.Select(b => b.BsCode));
        Assert.Equal("?;", radio.Process("BS13;"));
        foreach (var band in Ft991.Bands.Where(b => b.BsCode is not null))
            Assert.Null(radio.Process($"BS{band.BsCode};"));
        foreach (var band in Ft991.Bands)
            Assert.InRange(band.DefaultHz, band.MinHz, band.MaxHz);
    }
}

public class SimulatorTests
{
    [Theory]
    [InlineData("FA;", "FA014074000;")]
    [InlineData("ID;", "ID0670;")]
    [InlineData("MD0;", "MD02;")]
    [InlineData("SM0;", "SM0130;")]
    [InlineData("PC;", "PC050;")]
    [InlineData("AG0;", "AG0080;")]
    [InlineData("EX033;", "EX0330;")]
    [InlineData("XX;", "?;")]
    [InlineData("EX999;", "?;")]
    [InlineData("FA1;", "?;")]
    public void Risposte(string command, string expected) => Assert.Equal(expected, new Ft991Simulator().Process(command));

    [Fact]
    public void Impostazioni_non_rispondono_e_si_rileggono()
    {
        var r = new Ft991Simulator();
        Assert.Null(r.Process("MD0C;"));
        Assert.Null(r.Process("PC100;"));
        Assert.Null(r.Process("EX0331;"));
        Assert.Equal("MD0C;", r.Process("MD0;"));
        Assert.Equal("PC100;", r.Process("PC;"));
        Assert.Equal("EX0331;", r.Process("EX033;"));
        Assert.Equal("?;", r.Process("PC200;"));
    }

    [Fact]
    public void Radio_spenta_non_risponde()
    {
        var r = new Ft991Simulator { PowerOn = 0 };
        Assert.Null(r.Process("FA;"));
        Assert.Equal("PS0;", r.Process("PS;"));
    }
}

public class SwrTests
{
    // Punti della tabella Hamlib yaesu_default_swr_cal e interpolazione lineare tra i punti.
    [Theory]
    [InlineData(0, 1.0)]
    [InlineData(12, 1.0)]
    [InlineData(39, 1.35)]
    [InlineData(52, 1.425)]
    [InlineData(65, 1.5)]
    [InlineData(89, 2.0)]
    [InlineData(242, 5.0)]
    [InlineData(255, 5.0)]
    public void SwrRatio_tabella_Hamlib(int raw, double expected) => Assert.Equal(expected, Ft991.SwrRatio(raw), 3);

    [Theory]
    [InlineData(12, "1.0:1")]
    [InlineData(65, "1.5:1")]
    [InlineData(100, "2.2:1")]
    [InlineData(241, "5.0:1")]
    [InlineData(242, "≥5:1")]
    public void SwrLabel(int raw, string expected) => Assert.Equal(expected, Ft991.SwrLabel(raw));

    [Fact]
    public async Task rigctld_SWR_usa_la_tabella_Hamlib()
    {
        await using var h = new CatHarness();
        h.Radio.Tx = 1; h.Radio.SwrMeter = 65;
        var server = new RigctlServer(new Ft991Rig(h.Cat));
        Assert.Equal("1.5\n", await server.AnswerAsync("l SWR"));
    }
}
