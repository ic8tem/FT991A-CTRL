using System.Globalization;

namespace FT991A.Ctrl.Cat;

/// <summary>
/// Regola della rotella sulla frequenza: trascrizione in C# di <c>nbm::WheelDial</c> di NBMODES-IC8TEM
/// (widgets/NbmWheelDial.hpp, voce 802, GPL-3.0), con gli stessi tempi e le stesse soglie.
/// <list type="bullet">
/// <item>dal primo scatto fino a poco dopo la conferma della radio comanda la frequenza della rotella;</item>
/// <item>radio occupata: si aspetta e si manda una sola volta l'ultima frequenza;</item>
/// <item>il passo resta quello della cifra scelta finché il mouse sta fermo, anche se il testo si sposta;</item>
/// <item>i resti di una rotella fine si buttano al cambio di verso e dopo una pausa.</item>
/// </list>
/// Senza orologio: l'ora (ms) la dà chi chiama. Tolta solo la correzione Doppler/transverter, che qui non esiste.
/// </summary>
public sealed class WheelDial
{
    public const int SendMs = 150;            // dall'ultimo scatto all'invio
    public const int RetryMs = 100;           // giro di controllo mentre si aspetta la radio
    public const long SettleMs = 700;         // dopo la conferma: una lettura vecchia in coda non si mostra
    public const long StaleMs = 2000;         // ... e se la radio dice altro, al massimo fin qui
    public const long GiveUpMs = 10000;       // radio che non risponde: si torna al valore vero
    public const long PauseMs = 1000;         // pausa che butta il resto di uno scatto
    public const long SameDigitMs = 1500;
    public const int SameDigitPx = 4;
    public const long ElsewhereHz = 1000;     // fuori dalle cifre

    public enum Do { Nothing, Wait, Send, Release }
    private enum Phase { Idle, Turning, Sent, Settling }

    private Phase _phase = Phase.Idle;
    private long _sinceMs;
    private int _accum;
    private long _deltaMs;
    private long _weight;
    private int _weightX;
    private long _weightMs;

    public bool Active => _phase != Phase.Idle;
    /// <summary>Frequenza da mostrare finché <see cref="Active"/> e da chiedere alla radio.</summary>
    public long Target { get; private set; }

    /// <summary>Scatti interi (120 = uno); rotelle ad alta risoluzione e touchpad mandano frazioni.</summary>
    public int Notches(int delta, long nowMs)
    {
        if ((delta > 0 && _accum < 0) || (delta < 0 && _accum > 0) || nowMs - _deltaMs > PauseMs) _accum = 0;
        _deltaMs = nowMs;
        _accum += delta;
        var n = _accum / 120;
        _accum -= n * 120;
        return n;
    }

    /// <summary>Passo in Hz: <paramref name="underMouse"/> = peso della cifra sotto il mouse, 0 = fuori dalle cifre.</summary>
    public long Weight(int x, long underMouse, long nowMs)
    {
        if (_weight == 0 || Math.Abs(x - _weightX) > SameDigitPx || nowMs - _weightMs > SameDigitMs)
        {
            _weight = underMouse > 0 ? underMouse : ElsewhereHz;
            _weightX = x;
        }
        _weightMs = nowMs;
        return _weight;
    }

    /// <summary>Uno o più scatti; <paramref name="nominal"/> è la frequenza di adesso e conta solo per il primo.</summary>
    public void Turn(int steps, long weightHz, long nominal, long nowMs)
    {
        if (_phase == Phase.Idle) Target = nominal;
        var next = Target + steps * weightHz;
        if (next > 0) Target = next;   // mai sotto zero: lo scatto non vale
        _phase = Phase.Turning;
        _sinceMs = nowMs;
    }

    /// <summary>Allo scadere del timer. <paramref name="awaiting"/> = comando di prima non ancora concluso; <paramref name="nominal"/> = frequenza letta dalla radio.</summary>
    public Do Tick(bool awaiting, long nominal, long nowMs)
    {
        switch (_phase)
        {
            case Phase.Turning:
                if (!awaiting) return Do.Send;
                break;
            case Phase.Sent:
                if (!awaiting)
                {
                    _phase = Phase.Settling;
                    _sinceMs = nowMs;
                    return Do.Wait;
                }
                break;
            case Phase.Settling:
                if (nowMs - _sinceMs < (nominal == Target ? SettleMs : StaleMs)) return Do.Wait;
                Cancel();
                return Do.Release;
            case Phase.Idle:
                return Do.Nothing;
        }
        if (nowMs - _sinceMs < GiveUpMs) return Do.Wait;
        Cancel();
        return Do.Release;
    }

    /// <summary>Esito della richiesta: rifiutata (TX, fuori gamma...) = si torna al valore vero.</summary>
    public void Sent(bool accepted, long nowMs)
    {
        if (!accepted) { Cancel(); return; }
        _phase = Phase.Sent;
        _sinceMs = nowMs;
    }

    /// <summary>Un'altra strada ha cambiato la frequenza, o la radio l'ha rifiutata.</summary>
    public void Cancel() => _phase = Phase.Idle;
}

/// <summary>Cifre e frequenza scritta a mano, come in NBMODES (nbmFreqDigitWeightAt e nbmDialDigitClick).</summary>
public static class DialInput
{
    /// <summary>Peso in Hz della cifra <paramref name="index"/> di «24.915.000»; 0 se lì non c'è una cifra.</summary>
    public static long DigitWeight(string text, int index)
    {
        if (index < 0 || index >= text.Length || !char.IsAsciiDigit(text[index])) return 0;
        long w = 1;
        for (var i = index + 1; i < text.Length; i++) if (char.IsAsciiDigit(text[i])) w *= 10;
        return w;
    }

    /// <summary>Frequenza proposta nella finestra: MHz con il punto, senza zeri inutili («24.915», «14.0»).</summary>
    public static string MhzText(long hz)
    {
        var s = (hz / 1e6).ToString("F6", CultureInfo.InvariantCulture);
        while (s.EndsWith('0') && !s.EndsWith(".0", StringComparison.Ordinal)) s = s[..^1];
        return s;
    }

    /// <summary>MHz se cade in una banda, se no kHz se in kHz cade in una banda, se no MHz solo sotto 1000. Null = non capita.</summary>
    public static long? Parse(string text)
    {
        var t = text.Trim().Replace(" ", "");
        if (!t.Contains('.')) t = t.Replace(',', '.');   // «14,074»; con il punto la virgola resta e il numero non vale
        if (!double.TryParse(t, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v) || !(v > 0)) return null;
        if (InBand(v * 1e6)) return (long)Math.Round(v * 1e6);
        if (InBand(v * 1e3)) return (long)Math.Round(v * 1e3);
        return v < 1000 ? (long)Math.Round(v * 1e6) : null;
    }

    private static bool InBand(double hz) => Ft991.Bands.Any(b => hz >= b.MinHz && hz <= b.MaxHz);
}
