using FT991A.Ctrl.Cat;

namespace FT991A.Cat.Tests;

public sealed class TrafficFileWriterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ft991a-log-test-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Day = new(2026, 12, 8, 10, 0, 0);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static CatTraffic T(CatTrafficKind kind, string text) => new(Day, kind, text);

    private string[] WriteAll(FileLogLevel level)
    {
        using (var w = new TrafficFileWriter(_dir, level, now: () => Day))
        {
            w.Write(T(CatTrafficKind.Tx, "FA;"));
            w.Write(T(CatTrafficKind.Rx, "FA007074000;"));
            w.Write(T(CatTrafficKind.Rx, "MD0C;  (inatteso per FA;, scartato)"));
            w.Write(T(CatTrafficKind.Error, "Timeout: SM0;"));
            w.Write(T(CatTrafficKind.Info, "Porta aperta: COM5"));
            w.Note("Avvio");
        }
        var path = Path.Combine(_dir, "cat-20261208.log");
        return File.Exists(path) ? File.ReadAllLines(path) : Array.Empty<string>();
    }

    [Fact]
    public void Livello_eventi_scrive_solo_errori_eventi_e_scarti()
    {
        var lines = WriteAll(FileLogLevel.Events);
        Assert.Equal(4, lines.Length);
        Assert.DoesNotContain(lines, l => l.EndsWith("FA;") || l.EndsWith("FA007074000;"));
        Assert.Contains(lines, l => l.Contains("scartato"));
        Assert.Contains(lines, l => l.Contains("Timeout: SM0;"));
        Assert.Contains(lines, l => l.Contains("Porta aperta"));
        Assert.Contains(lines, l => l.Contains("Avvio"));
    }

    [Fact]
    public void Livello_tutto_scrive_anche_il_polling_con_data_e_ora()
    {
        var lines = WriteAll(FileLogLevel.All);
        Assert.Equal(6, lines.Length);
        Assert.StartsWith("2026-12-08 10:00:00.000  TX   FA;", lines[0]);
    }

    [Fact]
    public void Livello_spento_non_crea_il_file() => Assert.Empty(WriteAll(FileLogLevel.Off));

    [Fact]
    public void Il_livello_si_cambia_a_programma_aperto()
    {
        using (var w = new TrafficFileWriter(_dir, FileLogLevel.Events, now: () => Day))
        {
            w.Write(T(CatTrafficKind.Tx, "FA;"));
            w.Level = FileLogLevel.All;
            w.Write(T(CatTrafficKind.Tx, "FB;"));
        }
        var lines = File.ReadAllLines(Path.Combine(_dir, "cat-20261208.log"));
        Assert.Single(lines);
        Assert.EndsWith("FB;", lines[0]);
    }

    [Fact]
    public void I_file_vecchi_vengono_cancellati()
    {
        Directory.CreateDirectory(_dir);
        var old = Path.Combine(_dir, "cat-20261101.log");
        var recent = Path.Combine(_dir, "cat-20261201.log");
        var other = Path.Combine(_dir, "crash-20261101-120000.txt");
        File.WriteAllText(old, "x"); File.WriteAllText(recent, "x"); File.WriteAllText(other, "x");

        using (new TrafficFileWriter(_dir, FileLogLevel.Events, keepDays: 14, now: () => Day)) { }

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(other));     // i rapporti di errore non vengono toccati
    }
}

public class SupplyMeterTests
{
    [Theory]
    [InlineData(0, 0.0)]
    [InlineData(53, 5.0)]
    [InlineData(92, 8.5)]
    [InlineData(107, 10.0)]
    [InlineData(116, 11.0)]    // oltre la tabella: pendenza dell'ultimo tratto (1 A ogni 9)
    public void CurrentAmps(int raw, double amps) => Assert.Equal(amps, Ft991.CurrentAmps(raw), 2);

    [Theory]
    [InlineData(192, 13.8)]
    [InlineData(96, 6.9)]
    public void SupplyVolts(int raw, double volts) => Assert.Equal(volts, Ft991.SupplyVolts(raw), 2);

    [Theory]
    [InlineData(null, null, "—")]
    [InlineData(192, null, "13.8 V")]
    [InlineData(192, 98, "13.8 V · 9.0 A")]
    [InlineData(192, 116, "13.8 V · ≈11.0 A")]
    public void DcLabel(int? vdd, int? id, string expected) => Assert.Equal(expected, Ft991.DcLabel(vdd, id));

    [Fact]
    public async Task In_trasmissione_il_poller_legge_tensione_e_corrente()
    {
        await using var h = new CatHarness();
        h.Radio.Tx = 1; h.Radio.IdMeter = 107; h.Radio.VddMeter = 192;

        var poller = new RadioPoller(h.Cat) { Interval = TimeSpan.FromMilliseconds(10) };
        var got = new TaskCompletionSource<RadioState>();
        poller.StateUpdated += s => { if (s.IdRaw is not null && s.VddRaw is not null) got.TrySetResult(s); };
        using var cts = new CancellationTokenSource();
        var run = poller.RunAsync(cts.Token);
        var state = await got.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await run;

        Assert.Equal(107, state.IdRaw);
        Assert.Equal(192, state.VddRaw);
        Assert.Equal("13.8 V · 10.0 A", Ft991.DcLabel(state.VddRaw, state.IdRaw));
    }

    [Fact]
    public async Task In_ricezione_legge_tensione_e_corrente_dei_circuiti()
    {
        await using var h = new CatHarness();
        h.Radio.Tx = 0;

        var poller = new RadioPoller(h.Cat) { Interval = TimeSpan.FromMilliseconds(10) };
        var got = new TaskCompletionSource<RadioState>();
        poller.StateUpdated += s => { if (s.VddRaw is not null) got.TrySetResult(s); };
        using var cts = new CancellationTokenSource();
        var run = poller.RunAsync(cts.Token);
        var state = await got.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await run;

        Assert.Null(state.IdRaw);                       // IdRaw resta la corrente in trasmissione
        Assert.Equal(h.Radio.IdRxMeter, state.IdRxRaw);
        Assert.Equal(1, state.DcSample);
    }
}
