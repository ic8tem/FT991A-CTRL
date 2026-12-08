using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using FT991A.Ctrl.Cat;
using FT991A.Sim;

namespace FT991A.Cat.Tests;

/// <summary>Lato «programma esterno» di una coppia com0com, in memoria.</summary>
internal sealed class FakeVirtualPort : ICatTransport, IControlLines
{
    private readonly BlockingCollection<byte> _incoming = new();
    private readonly StringBuilder _written = new();
    private bool _open;

    public string Name => "COMV";
    public string Description => "porta virtuale di test";
    public bool CtsHolding { get; private set; }
    public bool DsrHolding { get; private set; }
    public event Action? LinesChanged;

    /// <summary>Il programma esterno scrive sulla sua porta.</summary>
    public void Send(string text) { foreach (var b in Encoding.ASCII.GetBytes(text)) _incoming.Add(b); }

    public void SetRts(bool on) { CtsHolding = on; LinesChanged?.Invoke(); }
    public void SetDtr(bool on) { DsrHolding = on; LinesChanged?.Invoke(); }

    /// <summary>Quanto il ponte ha restituito al programma esterno.</summary>
    public string Written { get { lock (_written) return _written.ToString(); } }

    public void Open() => _open = true;
    public void DiscardBuffers() { }

    public int Read(byte[] buffer, int offset, int count)
    {
        if (!_open) throw new InvalidOperationException("chiusa");
        if (!_incoming.TryTake(out var first, 100)) throw new TimeoutException();
        buffer[offset] = first;
        var n = 1;
        while (n < count && _incoming.TryTake(out var b)) buffer[offset + n++] = b;
        return n;
    }

    public void Write(byte[] buffer, int offset, int count)
    {
        lock (_written) _written.Append(Encoding.ASCII.GetString(buffer, offset, count));
    }

    public void Close() => _open = false;
    public void Dispose() => _open = false;
}

public class SplitTests
{
    [Fact]
    public async Task Split_on_off_con_FT3_FT2_e_lettura_FT()
    {
        await using var h = new CatHarness();
        var rig = new Ft991Rig(h.Cat);

        Assert.False(await rig.GetSplitAsync());
        await rig.SetSplitAsync(true);
        Assert.True(h.Radio.Split);
        Assert.True(await rig.GetSplitAsync());
        await rig.SetSplitAsync(false);
        Assert.False(await rig.GetSplitAsync());
        Assert.Contains("FT3;", h.Radio.Received);
        Assert.Contains("FT2;", h.Radio.Received);
    }

    [Fact]
    public async Task Il_poller_legge_lo_split()
    {
        await using var h = new CatHarness();
        h.Radio.Split = true;
        var poller = new RadioPoller(h.Cat) { Interval = TimeSpan.FromMilliseconds(5) };
        var first = new TaskCompletionSource<RadioState>();
        poller.StateUpdated += s => first.TrySetResult(s);
        using var cts = new CancellationTokenSource();
        var run = poller.RunAsync(cts.Token);
        var state = await first.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await run;
        Assert.True(state.Split);
    }

    [Fact]
    public async Task Il_poller_legge_filtri_e_trasmissione_senza_errori()
    {
        await using var h = new CatHarness();
        h.Radio.Width = 15;
        h.Radio.Generic["IS0"] = "-0250";
        h.Radio.Generic["PR0"] = "1";
        h.Radio.Generic["AC"] = "001";
        h.Radio.Clarifier = -120;
        h.Radio.Generic["RT"] = "1";
        var poller = new RadioPoller(h.Cat) { Interval = TimeSpan.FromMilliseconds(1) };
        var done = new TaskCompletionSource<RadioState>();
        var count = 0;
        poller.StateUpdated += s => { if (++count == 10) done.TrySetResult(s); };
        using var cts = new CancellationTokenSource();
        var run = poller.RunAsync(cts.Token);
        var state = await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();
        await run;

        Assert.Equal(15, state.Width);
        Assert.Equal(-250, state.Shift);
        Assert.True(state.Proc);
        Assert.Equal(1, state.Tuner);
        Assert.Equal(-120, state.ClarOffset);
        Assert.True(state.Rit);
        Assert.False(state.Xit);
        Assert.Equal(20, state.KeySpeed);
        Assert.Equal(0, state.Errors);
        Assert.Equal(0, state.Timeouts);
    }
}

public class ReadCommandTests
{
    [Theory]
    [InlineData("FA;", true)]
    [InlineData("FA014074000;", false)]
    [InlineData("MD0;", true)]
    [InlineData("MD0C;", false)]
    [InlineData("EX031;", true)]
    [InlineData("EX0313;", false)]
    [InlineData("RM5;", true)]
    [InlineData("CO02;", true)]
    [InlineData("CO020001;", false)]
    [InlineData("IF;", true)]
    [InlineData("TX1;", false)]
    [InlineData("AC002;", false)]
    [InlineData("ZI;", false)]  // azione senza risposta
    [InlineData("SV;", false)]
    [InlineData("PC;", true)]
    [InlineData("KM1;", true)]   // lettura del testo memoria CW
    [InlineData("LM0;", true)]
    [InlineData("PB0;", true)]
    [InlineData("RI0;", true)]   // sola lettura
    [InlineData("PB01;", false)]
    [InlineData("QS;", false)]   // quick split: solo impostazione
    [InlineData("EK;", false)]
    public void IsReadCommand(string command, bool expected) => Assert.Equal(expected, Ft991.IsReadCommand(command));

    [Fact]
    public void ParseIf_legge_frequenza_clarifier_e_modo()
    {
        var info = Ft991.ParseIf("IF001014074000-012010C00000;");
        Assert.NotNull(info);
        Assert.Equal(14_074_000, info!.Value.Freq);
        Assert.Equal(-120, info.Value.ClarOffset);
        Assert.True(info.Value.Rit);
        Assert.False(info.Value.Xit);
        Assert.Equal('C', info.Value.Mode);
    }

    [Theory]
    [InlineData("PKTUSB", 'C')]
    [InlineData("usb", '2')]
    [InlineData("CWR", '7')]
    [InlineData("PKTLSB", '8')]
    [InlineData("XYZ", null)]
    public void Modi_Hamlib(string hamlib, char? code) => Assert.Equal(code, Ft991.FromHamlibMode(hamlib));
}

public class RigctlServerTests
{
    private static async Task<(CatHarness H, RigctlServer Server)> Start()
    {
        var h = new CatHarness();
        var server = new RigctlServer(new Ft991Rig(h.Cat));
        server.Start(port: 0);
        return (h, server);
    }

    [Theory]
    [InlineData("f", "14074000\n")]
    [InlineData("\\get_freq", "14074000\n")]
    [InlineData("m", "USB\n3000\n")]
    [InlineData("t", "0\n")]
    [InlineData("s", "0\nVFOA\n")]
    [InlineData("i", "7074000\n")]
    [InlineData("v", "VFOA\n")]
    [InlineData("\\chk_vfo", "0\n")]
    [InlineData("l RFPOWER", "0.5\n")]
    [InlineData("l STRENGTH", "0\n")]
    [InlineData("u NB", "0\n")]
    [InlineData("\\pippo", "RPRT -4\n")]
    public async Task Letture(string command, string expected)
    {
        var (h, server) = await Start();
        await using var _ = h; await using var __ = server;
        Assert.Equal(expected, await server.AnswerAsync(command));
    }

    [Fact]
    public async Task Impostazioni_raggiungono_la_radio()
    {
        var (h, server) = await Start();
        await using var _ = h; await using var __ = server;

        Assert.Equal("RPRT 0\n", await server.AnswerAsync("F 7074000"));
        Assert.Equal("RPRT 0\n", await server.AnswerAsync("M PKTUSB 3000"));
        Assert.Equal("RPRT 0\n", await server.AnswerAsync("S 1 VFOB"));
        Assert.Equal("RPRT 0\n", await server.AnswerAsync("I 7076000"));
        Assert.Equal("RPRT 0\n", await server.AnswerAsync("L RFPOWER 0.25"));
        Assert.Equal("RPRT 0\n", await server.AnswerAsync("T 1"));
        await Task.Delay(20);

        Assert.Equal(7_074_000, h.Radio.FreqA);
        Assert.Equal('C', h.Radio.ModeA);
        Assert.True(h.Radio.Split);
        Assert.Equal(7_076_000, h.Radio.FreqB);
        Assert.Equal(25, h.Radio.Power);
        Assert.Equal(1, h.Radio.Tx);
        Assert.Equal("1\nVFOB\n", await server.AnswerAsync("s"));
        Assert.Equal("RPRT 0\n", await server.AnswerAsync("T 0"));
    }

    [Fact]
    public async Task Modo_uguale_non_viene_riscritto()
    {
        var (h, server) = await Start();
        await using var _ = h; await using var __ = server;
        Assert.Equal("RPRT 0\n", await server.AnswerAsync("M USB 2400"));
        Assert.DoesNotContain(h.Radio.Received, c => c.StartsWith("MD02", StringComparison.Ordinal) && c.Length > 4);
    }

    [Fact]
    public async Task Frequenza_fuori_gamma_e_radio_muta_danno_codici_Hamlib()
    {
        var (h, server) = await Start();
        await using var _ = h; await using var __ = server;
        Assert.Equal("RPRT -1\n", await server.AnswerAsync("F abc"));
        Assert.Equal("RPRT -1\n", await server.AnswerAsync("F 99000000"));
        h.Faults.Mute = true;
        Assert.Equal("RPRT -5\n", await server.AnswerAsync("f"));
    }

    [Fact]
    public async Task Con_vfo_come_argomento()
    {
        var (h, server) = await Start();
        await using var _ = h; await using var __ = server;
        Assert.Equal("7074000\n", await server.AnswerAsync("f VFOB"));
        Assert.Equal("RPRT 0\n", await server.AnswerAsync("F VFOB 7080000"));
        Assert.Equal(7_080_000, h.Radio.FreqB);
    }

    [Fact]
    public async Task Sessione_TCP_come_WSJT_X()
    {
        var (h, server) = await Start();
        await using var _ = h; await using var __ = server;

        using var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", server.Port);
        var stream = tcp.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII);
        async Task Send(string line) => await stream.WriteAsync(Encoding.ASCII.GetBytes(line + "\n"));

        await Send("\\dump_state");
        Assert.Equal("0", await reader.ReadLineAsync());   // protocollo 0
        for (var i = 0; i < 26; i++) await reader.ReadLineAsync();
        await Send("f");
        // salta eventuali righe residue del dump_state fino alla frequenza
        string? line;
        do line = await reader.ReadLineAsync(); while (line is not null && line != "14074000");
        Assert.Equal("14074000", line);

        await Send("F 21074000");
        Assert.Equal("RPRT 0", await reader.ReadLineAsync());
        await Send("f");
        Assert.Equal("21074000", await reader.ReadLineAsync());
        await Wait.Until(() => server.ClientCount == 1);
        await Send("q");
        await Wait.Until(() => server.ClientCount == 0);
    }

    [Fact]
    public async Task Piu_programmi_insieme()
    {
        var (h, server) = await Start();
        await using var _ = h; await using var __ = server;
        var tasks = Enumerable.Range(0, 3).Select(async i =>
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync("127.0.0.1", server.Port);
            var stream = tcp.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            for (var k = 0; k < 20; k++)
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes(k % 2 == 0 ? "f\n" : "t\n"));
                var reply = await reader.ReadLineAsync();
                Assert.Equal(k % 2 == 0 ? "14074000" : "0", reply);
            }
        });
        await Task.WhenAll(tasks);
    }
}

public class CatBridgeTests
{
    [Fact]
    public async Task Letture_e_impostazioni_dal_programma_esterno()
    {
        await using var h = new CatHarness();
        var port = new FakeVirtualPort();
        await using var bridge = new CatBridge(h.Cat, port);
        bridge.Start();

        port.Send("FA;");
        await Wait.Until(() => port.Written.Contains("FA014074000;"));

        port.Send("FA007074000;MD0C;");
        await Wait.Until(() => h.Radio.FreqA == 7_074_000 && h.Radio.ModeA == 'C');

        port.Send("ID;IF;");
        await Wait.Until(() => port.Written.Contains("ID0670;") && port.Written.Contains("IF001007074000"));
    }

    [Fact]
    public async Task Comando_sconosciuto_restituisce_punto_interrogativo()
    {
        await using var h = new CatHarness();
        var port = new FakeVirtualPort();
        await using var bridge = new CatBridge(h.Cat, port);
        bridge.Start();

        port.Send("ZZ;FA;");
        await Wait.Until(() => port.Written == "?;FA014074000;");
    }

    [Fact]
    public async Task AI_resta_spento()
    {
        await using var h = new CatHarness();
        var port = new FakeVirtualPort();
        await using var bridge = new CatBridge(h.Cat, port);
        bridge.Start();

        port.Send("AI1;AI;");
        await Wait.Until(() => port.Written == "AI0;");
        Assert.DoesNotContain("AI1;", h.Radio.Received);
    }

    [Fact]
    public async Task Ponte_e_poller_insieme_non_si_mescolano()
    {
        await using var h = new CatHarness(p => p.Faults.ChunkSize = 2);
        var poller = new RadioPoller(h.Cat) { Interval = TimeSpan.FromMilliseconds(1) };
        using var cts = new CancellationTokenSource();
        var run = poller.RunAsync(cts.Token);

        var port = new FakeVirtualPort();
        await using var bridge = new CatBridge(h.Cat, port);
        bridge.Start();
        for (var i = 0; i < 30; i++) port.Send("FB;MD0;");
        var expected = string.Concat(Enumerable.Repeat("FB007074000;MD02;", 30));
        await Wait.Until(() => port.Written.Length >= expected.Length, 10000);
        cts.Cancel();
        await run;

        Assert.Equal(expected, port.Written);
    }

    [Fact]
    public async Task PTT_dalla_linea_RTS()
    {
        await using var h = new CatHarness();
        var port = new FakeVirtualPort();
        await using var bridge = new CatBridge(h.Cat, port, BridgePttLine.Rts);
        bridge.Start();

        port.SetRts(true);
        await Wait.Until(() => h.Radio.Tx == 1);
        port.SetRts(false);
        await Wait.Until(() => h.Radio.Tx == 0);
        port.SetDtr(true);   // DTR non configurato: nessun effetto
        await Task.Delay(50);
        Assert.Equal(0, h.Radio.Tx);
    }

    [Fact]
    public async Task Radio_scollegata_nessuna_risposta_e_ponte_vivo()
    {
        var h = new CatHarness();
        var port = new FakeVirtualPort();
        await using var bridge = new CatBridge(h.Cat, port);
        bridge.Start();
        await h.Cat.DisconnectAsync();

        port.Send("FA;");
        await Task.Delay(100);
        Assert.Equal("", port.Written);
        Assert.True(bridge.IsRunning);
    }
}

public class SimulatorExtraTests
{
    [Theory]
    [InlineData("GT0;", "GT04;")]
    [InlineData("SH0;", "SH010;")]
    [InlineData("IS0;", "IS0+0000;")]
    [InlineData("CO02;", "CO020000;")]
    [InlineData("VD;", "VD0500;")]
    [InlineData("AC;", "AC000;")]
    [InlineData("FT;", "FT0;")]
    [InlineData("FT1;", "?;")]
    public void Letture(string command, string expected) => Assert.Equal(expected, new Ft991Simulator().Process(command));

    [Fact]
    public void Impostazioni_generiche()
    {
        var r = new Ft991Simulator();
        Assert.Null(r.Process("IS0-0300;"));
        Assert.Equal("IS0-0300;", r.Process("IS0;"));
        Assert.Null(r.Process("AC002;"));
        Assert.Equal("AC001;", r.Process("AC;"));
        Assert.Equal("?;", r.Process("SH0123;"));
        Assert.Null(r.Process("RU0050;"));
        Assert.Equal(50, r.Clarifier);
    }
}
