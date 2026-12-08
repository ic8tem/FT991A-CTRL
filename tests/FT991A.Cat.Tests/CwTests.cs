// Test del decoder CW: in parte ripresi da CWKey (tests/HfSunSdr.Tests/DecoderTests.cs e DeepCwTests.cs,
// Copyright (C) 2026 IZ0JNY, GPL-3.0-or-later), più quelli specifici del FT-991A (pitch KP, QSY).
using System.Text;
using FT991A.Ctrl.Cat;
using FT991A.Ctrl.Cw;
using FT991A.Sim;
using Xunit.Abstractions;

namespace FT991A.Cat.Tests;

internal static class CwHelpers
{
    public static string Decode(float[] x, int rate, double pitch = 600, bool autoTrack = false)
    {
        var rx = new CwReceiver(pitch, 100) { AutoTrack = autoTrack };
        var sb = new StringBuilder();
        rx.Decoder.Text += s => sb.Append(s);
        int block = rate / 50;   // blocchi da 20 ms, come arrivano da PortAudio
        for (int i = 0; i < x.Length; i += block)
        {
            int n = Math.Min(block, x.Length - i);
            rx.Process(x[i..(i + n)], n, rate);
        }
        return Normalize(sb.ToString());
    }

    public static string Normalize(string s) => string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Distanza di Levenshtein divisa per la lunghezza del testo atteso.</summary>
    public static double ErrorRate(string expected, string actual)
    {
        int n = expected.Length, m = actual.Length;
        var d = new int[n + 1, m + 1];
        for (int i = 0; i <= n; i++) d[i, 0] = i;
        for (int j = 0; j <= m; j++) d[0, j] = j;
        for (int i = 1; i <= n; i++)
            for (int j = 1; j <= m; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (expected[i - 1] == actual[j - 1] ? 0 : 1));
        return n == 0 ? m : (double)d[n, m] / n;
    }
}

/// <summary>I test DSP usano molta CPU (DeepCW): girano da soli, così non fanno scadere i timeout dei test CAT.</summary>
[CollectionDefinition("Dsp", DisableParallelization = true)]
public class DspCollection { }

[Collection("Dsp")]
public class CwDecoderTests
{
    private readonly ITestOutputHelper _out;
    public CwDecoderTests(ITestOutputHelper o) => _out = o;

    private const string Pre = "VVV ";
    private const string Msg = "CQ CQ DE IC8TEM IC8TEM PSE K";

    private string Run(MorseSynth s, string text, double pitch = 600, bool track = false)
    {
        var x = s.Generate(Pre + text);
        string got = CwHelpers.Decode(x, s.SampleRate, pitch, track);
        _out.WriteLine($"{s.Wpm} WPM, SNR {s.SnrDb} dB, rapporto {s.DashRatio}, peso {s.Weight}: «{got}»");
        int i = got.IndexOf(text.Split(' ')[0], StringComparison.Ordinal);
        return i >= 0 ? got[i..] : got;
    }

    [Theory]
    [InlineData(12)]
    [InlineData(20)]
    [InlineData(28)]
    [InlineData(40)]
    public void Decodifica_segnale_pulito(double wpm)
    {
        string got = Run(new MorseSynth { Wpm = wpm }, Msg);
        Assert.True(CwHelpers.ErrorRate(Msg, got) <= 0.04, got);
    }

    [Theory]
    [InlineData(20, 10)]
    [InlineData(25, 6)]
    public void Decodifica_nel_rumore(double wpm, double snr)
    {
        string got = Run(new MorseSynth { Wpm = wpm, SnrDb = snr, Seed = 7 }, Msg);
        Assert.True(CwHelpers.ErrorRate(Msg, got) <= 0.10, got);
    }

    /// <summary>Il peso autoadattivo: rapporto linea/punto da 2:1 a 4:1 e peso del keyer da −30 % a +30 %.</summary>
    [Theory]
    [InlineData(2.0, 0.0, 22)]
    [InlineData(3.5, 0.0, 22)]
    [InlineData(4.0, 0.0, 18)]
    [InlineData(3.0, 0.3, 25)]
    [InlineData(3.0, -0.25, 25)]
    [InlineData(2.2, 0.2, 35)]
    public void Si_adatta_a_rapporto_linea_punto_e_peso(double ratio, double weight, double wpm)
    {
        var s = new MorseSynth { Wpm = wpm, DashRatio = ratio, Weight = weight, SnrDb = 15, Seed = 5 };
        string got = Run(s, Msg + " " + Msg);
        Assert.True(CwHelpers.ErrorRate(Msg + " " + Msg, got) <= 0.05, got);
    }

    [Fact]
    public void Misura_rapporto_e_peso()
    {
        var x = new MorseSynth { Wpm = 24, DashRatio = 3.5, Weight = 0.2, SnrDb = 20, Seed = 3 }.Generate(Pre + Msg + " " + Msg);
        var rx = new CwReceiver(600, 100) { AutoTrack = false };
        for (int i = 0; i < x.Length; i += 160) rx.Process(x[i..Math.Min(x.Length, i + 160)], Math.Min(160, x.Length - i), 8000);
        _out.WriteLine($"{rx.Decoder.Wpm:0.0} WPM, {rx.Decoder.DashRatio:0.00}:1, peso {rx.Decoder.Weight:+0.00;-0.00}");
        Assert.InRange(rx.Decoder.Wpm, 21, 27);
        Assert.InRange(rx.Decoder.DashRatio, 2.9, 4.1);
        Assert.True(rx.Decoder.Weight > 0.05, $"peso {rx.Decoder.Weight}");
    }

    [Fact]
    public void Manipolazione_a_mano()
    {
        string got = Run(new MorseSynth { Wpm = 16, Jitter = 0.12, SnrDb = 15, Seed = 3 }, Msg);
        Assert.True(CwHelpers.ErrorRate(Msg, got) <= 0.12, got);
    }

    [Fact]
    public void Audio_a_48_kHz_come_dalla_scheda_USB()
    {
        string got = Run(new MorseSynth { Wpm = 24, SampleRate = 48000, SnrDb = 12 }, Msg);
        Assert.True(CwHelpers.ErrorRate(Msg, got) <= 0.06, got);
    }

    [Fact]
    public void Aggancio_al_segnale_fuori_pitch()
    {
        var x = new MorseSynth { Wpm = 20, PitchHz = 660, SnrDb = 12 }.Generate(Pre + Pre + Msg);
        string got = CwHelpers.Decode(x, 8000, 600, autoTrack: true);
        int i = got.IndexOf("CQ", StringComparison.Ordinal);
        Assert.True(i >= 0, got);
        Assert.True(CwHelpers.ErrorRate(Msg, got[i..]) <= 0.06, got);
    }

    [Fact]
    public void Abbreviazioni()
    {
        string got = Run(new MorseSynth { Wpm = 22 }, "TNX FER QSO 73 |SK|");
        Assert.EndsWith("73 <SK>", got);
    }
}

[Collection("Dsp")]
public class DeepCwTests
{
    private readonly ITestOutputHelper _out;
    public DeepCwTests(ITestOutputHelper o) => _out = o;
    private static readonly Lazy<DeepCwModel> Model = new(() => DeepCwModel.TryLoad() ?? throw new InvalidOperationException("modello mancante"));
    private const string Msg = "CQ CQ DE IC8TEM IC8TEM PSE K";

    private string Run(float[] x, double pitch, int rate = 8000)
    {
        var rx = new CwReceiver(pitch, 100, Model.Value);
        var sb = new StringBuilder();
        rx.Deep!.Text += t => sb.Append(t);
        int block = rate / 20;
        for (int i = 0; i < x.Length; i += block) { int n = Math.Min(block, x.Length - i); rx.Process(x[i..(i + n)], n, rate); }
        rx.Deep.Flush();
        _out.WriteLine(sb.ToString());
        return CwHelpers.Normalize(sb.ToString());
    }

    [Fact]
    public void Il_modello_interno_si_carica() => Assert.True(Model.Value.Narrow);

    [Theory]
    [InlineData(18, 0)]
    [InlineData(30, 3)]
    public void Decodifica_sotto_il_rumore(double wpm, double snr)
    {
        var x = new MorseSynth { Wpm = wpm, SnrDb = snr, Jitter = 0.08, Seed = 4 }.Generate("VVV " + Msg);
        Assert.Contains("CQ DE IC8TEM IC8TEM PSE", Run(x, 600));
    }

    [Fact]
    public void Peso_e_rapporto_insoliti()
    {
        var x = new MorseSynth { Wpm = 25, DashRatio = 3.8, Weight = 0.3, SnrDb = 8, Seed = 6 }.Generate("VVV " + Msg);
        Assert.Contains("IC8TEM IC8TEM", Run(x, 600));
    }

    [Fact]
    public void Audio_a_48_kHz()
    {
        var x = new MorseSynth { Wpm = 22, SampleRate = 48000, SnrDb = 6, Seed = 2 }.Generate("VVV " + Msg);
        Assert.Contains("IC8TEM", Run(x, 600, 48000));
    }
}

public class CwRadioTests
{
    [Theory]
    [InlineData(0, 300)]
    [InlineData(30, 600)]
    [InlineData(75, 1050)]
    [InlineData(99, 1050)]
    public void Pitch_da_KP(int raw, int hz) => Assert.Equal(hz, Ft991.CwPitchHz(raw));

    [Theory]
    [InlineData('3', 700, 600, 7_030_100)]   // CW: segnale più acuto = più in alto
    [InlineData('7', 700, 600, 7_029_900)]   // CW-R: al contrario
    [InlineData('3', 600, 600, 7_030_000)]
    public void Qsy_sul_segnale(char mode, double audio, int pitch, long expected) =>
        Assert.Equal(expected, Ft991.CwQsy(7_030_000, mode, audio, pitch));

    [Fact]
    public void Solo_i_modi_CW()
    {
        Assert.True(Ft991.IsCwMode('3'));
        Assert.True(Ft991.IsCwMode('7'));
        Assert.False(Ft991.IsCwMode('2'));
        Assert.False(Ft991.IsCwMode(null));
    }

    [Fact]
    public void KP_e_una_lettura() => Assert.True(Ft991.IsReadCommand("KP;"));

    [Fact]
    public async Task Il_poller_legge_il_pitch_dal_simulatore()
    {
        var sim = new Ft991Simulator { KeyPitch = 45 };
        await using var cat = new CatController { PostWriteDelayMs = 0 };
        cat.Connect(new SimulatedTransport(sim));
        var poller = new RadioPoller(cat) { Interval = TimeSpan.FromMilliseconds(1) };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var got = new TaskCompletionSource<int>();
        poller.StateUpdated += s => { if (s.KeyPitch is int kp) got.TrySetResult(kp); };
        var run = poller.RunAsync(cts.Token);
        int raw = await got.Task.WaitAsync(cts.Token);
        cts.Cancel();
        try { await run; } catch (OperationCanceledException) { }
        Assert.Equal(45, raw);
        Assert.Equal(750, Ft991.CwPitchHz(raw));
    }

    [Fact]
    public void Il_simulatore_imposta_il_pitch()
    {
        var sim = new Ft991Simulator();
        Assert.Null(sim.Process("KP50;"));
        Assert.Equal("KP50;", sim.Process("KP;"));
        Assert.Equal("?;", sim.Process("KP80;"));
    }
}
