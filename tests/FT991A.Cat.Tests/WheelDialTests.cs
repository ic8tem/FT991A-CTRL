using FT991A.Ctrl.Cat;

namespace FT991A.Cat.Tests;

/// <summary>Prove riprese da NBMODES-IC8TEM (tests/unit/common/test_nbm_wheel_dial.cpp, voce 802).</summary>
public class WheelDialTests
{
    private const long Start = 144_138_000;

    /// <summary>Radio e finestra a passi di 10 ms: comando concluso dopo un ritardo, lettura periodica, letture vecchie.</summary>
    private sealed class Scene
    {
        public int Latency = 800;
        public bool Stale;
        public long KnobAt = -1, KnobHz;
        public readonly WheelDial Dial = new();
        public readonly List<long> Shown = new() { Start }, Sent = new();
        public long Rig = Start;

        public void Run(IReadOnlyDictionary<long, int> steps, long weight, long until)
        {
            long read = Start, before = Start, due = -1, doneAt = -1, staleAt = -1, pending = 0;
            for (long now = 1000; now < until; now += 10)
            {
                if (steps.TryGetValue(now, out var n))
                {
                    Dial.Turn(n, weight, Dial.Active ? Dial.Target : read, now);
                    due = now + WheelDial.SendMs;
                }
                if (due >= 0 && now >= due)
                {
                    due = -1;
                    if (Dial.Tick(doneAt >= 0, read, now) == WheelDial.Do.Send)
                    {
                        pending = Dial.Target; Sent.Add(pending); doneAt = now + Latency;
                        Dial.Sent(true, now);
                    }
                    if (Dial.Active) due = now + WheelDial.RetryMs;
                }
                if (doneAt >= 0 && now >= doneAt)
                {
                    doneAt = -1; before = Rig; Rig = pending; read = Rig;
                    if (Stale) staleAt = now + 300;
                }
                if (staleAt >= 0 && now >= staleAt) { staleAt = -1; read = before; }
                if (now == KnobAt) Rig = KnobHz;
                if (now % 1000 == 500) read = Rig;
                var s = Dial.Active ? Dial.Target : read;
                if (s != Shown[^1]) Shown.Add(s);
            }
        }

        public int Backwards(int direction) => Shown.Zip(Shown.Skip(1), (a, b) => (b - a) * direction).Count(d => d < 0);
    }

    private static Dictionary<long, int> SlowTurn(int count, int gap, int steps = 1) =>
        Enumerable.Range(0, count).ToDictionary(i => 1200L + i * gap, _ => steps);

    [Fact]
    public void Mai_indietro_e_nessuno_scatto_perso()
    {
        foreach (var latency in new[] { 50, 500, 800, 2000 })
            foreach (var gap in new[] { 40, 200, 300, 900 })
                foreach (var stale in new[] { false, true })
                    foreach (var dir in new[] { 1, -1 })
                    {
                        var s = new Scene { Latency = latency, Stale = stale };
                        s.Run(SlowTurn(8, gap, dir), 1000, 25000);
                        Assert.Equal(0, s.Backwards(dir));
                        Assert.Equal(Start + dir * 8000, s.Shown[^1]);
                        Assert.Equal(Start + dir * 8000, s.Rig);
                        Assert.False(s.Dial.Active);
                    }
    }

    [Fact]
    public void Una_sola_richiesta_per_giro()
    {
        var s = new Scene();
        s.Run(SlowTurn(10, 60), 100, 8000);
        Assert.Equal(new[] { Start + 1000 }, s.Sent);
    }

    [Fact]
    public void Cambio_di_verso()
    {
        var s = new Scene { Latency = 1500, Stale = true };
        var steps = SlowTurn(5, 300);
        for (var i = 0; i < 3; i++) steps[2700 + i * 300] = -1;
        s.Run(steps, 1000, 15000);
        Assert.Equal(new long[] { 0, 1000, 2000, 3000, 4000, 5000, 4000, 3000, 2000 }.Select(d => Start + d), s.Shown);
    }

    [Fact]
    public void La_manopola_della_radio_vince()
    {
        var s = new Scene { KnobAt = 3000, KnobHz = Start + 25000 };
        s.Run(SlowTurn(2, 100), 1000, 7000);
        Assert.Equal(Start + 25000, s.Shown[^1]);
        Assert.False(s.Dial.Active);
    }

    [Fact]
    public void Richiesta_rifiutata_o_radio_muta()
    {
        var d = new WheelDial();
        d.Turn(1, 1000, Start, 1000);
        Assert.Equal(Start + 1000, d.Target);
        Assert.Equal(WheelDial.Do.Send, d.Tick(false, Start, 1150));
        d.Sent(false, 1150);
        Assert.False(d.Active);

        d.Turn(1, 1000, Start, 2000);
        Assert.Equal(WheelDial.Do.Wait, d.Tick(true, Start, 2150));
        Assert.True(d.Active);
        Assert.Equal(WheelDial.Do.Release, d.Tick(true, Start, 12000));
        Assert.False(d.Active);
        Assert.Equal(WheelDial.Do.Nothing, d.Tick(false, Start, 12100));
    }

    [Fact]
    public void Frazioni_di_scatto()
    {
        var d = new WheelDial();
        Assert.Equal(2, Enumerable.Range(0, 16).Sum(i => d.Notches(15, 1000 + i * 10)));
        Assert.Equal(0, d.Notches(90, 1300));
        Assert.Equal(-1, d.Notches(-120, 1310));
        Assert.Equal(0, d.Notches(90, 1400));
        Assert.Equal(0, d.Notches(40, 3000));
        Assert.Equal(2, d.Notches(240, 3010));
    }

    [Fact]
    public void La_cifra_resta_quella_a_mouse_fermo()
    {
        var d = new WheelDial();
        Assert.Equal(1000, d.Weight(100, 1000, 1000));
        Assert.Equal(1000, d.Weight(100, 100, 1200));
        Assert.Equal(1000, d.Weight(103, 0, 1400));
        Assert.Equal(100, d.Weight(112, 100, 1600));
        Assert.Equal(10, d.Weight(112, 10, 4000));
        Assert.Equal(1000, d.Weight(200, 0, 4100));
    }

    [Fact]
    public void Mai_sotto_zero()
    {
        var d = new WheelDial();
        d.Turn(-1, 100_000_000, 14_074_000, 1000);
        Assert.Equal(14_074_000, d.Target);
    }

    [Fact]
    public void Peso_delle_cifre()
    {
        const string t = "24.915.000";
        Assert.Equal(new long[] { 10_000_000, 1_000_000, 0, 100_000, 10_000, 1000, 0, 100, 10, 1 },
            Enumerable.Range(0, t.Length).Select(i => DialInput.DigitWeight(t, i)));
        Assert.Equal(100_000_000, DialInput.DigitWeight("144.300.000", 0));
        Assert.Equal(0, DialInput.DigitWeight("--.---.---", 0));
        Assert.Equal(0, DialInput.DigitWeight(t, 10));
    }

    [Theory]
    [InlineData("14.074", 14_074_000L)]
    [InlineData("14,074", 14_074_000L)]
    [InlineData("14074", 14_074_000L)]       // kHz scritti al posto dei MHz
    [InlineData(" 144 300 ", 144_300_000L)]
    [InlineData("9.65", 9_650_000L)]         // fuori banda, sotto 1000: MHz
    [InlineData("9650", null)]
    [InlineData("14,074.5", null)]
    [InlineData("-14", null)]
    [InlineData("ciao", null)]
    [InlineData("", null)]
    public void Frequenza_scritta(string text, long? hz) => Assert.Equal(hz, DialInput.Parse(text));

    [Theory]
    [InlineData(24_915_000, "24.915")]
    [InlineData(14_000_000, "14.0")]
    [InlineData(144_300_501, "144.300501")]
    public void Frequenza_proposta(long hz, string text) => Assert.Equal(text, DialInput.MhzText(hz));
}
