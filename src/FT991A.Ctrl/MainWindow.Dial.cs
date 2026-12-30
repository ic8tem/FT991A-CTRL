using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FT991A.Ctrl.Cat;

namespace FT991A.Ctrl;

/// <summary>
/// Cambio di frequenza come in NBMODES-IC8TEM (wheelEvent, nbmDialDigitClick, nbmWheelTurn, nbmWheelApply):
/// rotella sopra una cifra = quella cifra, altrove ±1 kHz; clic sulla metà alta di una cifra = su, sulla metà bassa = giù,
/// clic destro = su; clic accanto alle cifre = si scrive la frequenza. Niente in trasmissione.
/// </summary>
public partial class MainWindow
{
    private sealed class Dial
    {
        public required char Vfo { get; init; }
        public required TextBlock Label { get; init; }
        public WheelDial Wheel { get; } = new();
        public DispatcherTimer Timer { get; } = new();
        public bool Awaiting { get; set; }      // comando della rotella non ancora concluso
    }

    private Dial _dialA = null!, _dialB = null!;

    private void InitDials()
    {
        _dialA = Make('A', VfoAText);
        _dialB = Make('B', VfoBText);

        Dial Make(char vfo, TextBlock label)
        {
            var d = new Dial { Vfo = vfo, Label = label };
            d.Timer.Tick += (_, _) => { d.Timer.Stop(); WheelApply(d); };
            label.MouseWheel += (_, e) => DialWheel(d, e);
            label.MouseDown += (_, e) => DialClick(d, e);
            return d;
        }
    }

    private void CancelDials() { _dialA.Wheel.Cancel(); _dialB.Wheel.Cancel(); }

    private long? Shown(Dial d) => d.Vfo == 'A' ? _shownVfoA ?? _state?.VfoA : _shownVfoB ?? _state?.VfoB;
    private long? Read(Dial d) => d.Vfo == 'A' ? _state?.VfoA : _state?.VfoB;

    private void ShowDial(Dial d, long? hz)
    {
        if (d.Vfo == 'A') _shownVfoA = hz; else _shownVfoB = hz;
        d.Label.Text = Ft991.FormatHz(hz);
    }

    /// <summary>Peso in Hz della cifra sotto la coordinata x, 0 se x non cade su una cifra.</summary>
    private static long DigitWeightAt(TextBlock label, double x)
    {
        var text = label.Text;
        var font = new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch);
        var left = 0.0;
        for (var i = 0; i < text.Length; i++)
        {
            var w = new FormattedText(text[i].ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, font, label.FontSize,
                Brushes.Black, VisualTreeHelper.GetDpi(label).PixelsPerDip).WidthIncludingTrailingWhitespace;
            if (x >= left && x < left + w) return DialInput.DigitWeight(text, i);
            left += w;
        }
        return 0;
    }

    private void DialWheel(Dial d, MouseWheelEventArgs e)
    {
        if (_state?.Tx == true) return;
        e.Handled = true;
        if (!_cat.IsConnected || Shown(d) is not long) return;
        var now = Environment.TickCount64;
        var steps = d.Wheel.Notches(e.Delta, now);
        if (steps == 0) return;                               // sotto uno scatto: accumula e aspetta
        var x = e.GetPosition(d.Label).X;
        WheelTurn(d, steps, d.Wheel.Weight((int)x, DigitWeightAt(d.Label, x), now));
    }

    private void DialClick(Dial d, MouseButtonEventArgs e)
    {
        if (e.ChangedButton is not (MouseButton.Left or MouseButton.Right)) return;
        if (!_cat.IsConnected || Shown(d) is not long current) return;
        var p = e.GetPosition(d.Label);
        var weight = DigitWeightAt(d.Label, p.X);
        if (weight == 0)
        {
            // il secondo di due clic ravvicinati qui non conta: la finestra è già in arrivo
            if (e.ChangedButton == MouseButton.Left && e.ClickCount == 1) Dispatcher.BeginInvoke(() => AskFrequency(d, current));
            return;
        }
        e.Handled = true;
        var up = e.ChangedButton == MouseButton.Right || p.Y < d.Label.ActualHeight / 2;
        // la frequenza della rotella non è ancora arrivata alla radio: uno scatto in più
        if (d.Wheel.Active && _state?.Tx != true) { WheelTurn(d, up ? 1 : -1, weight); return; }
        var hz = current + (up ? weight : -weight);
        if (hz > 0) RequestFrequency(d, hz);
    }

    private void AskFrequency(Dial d, long current)
    {
        var w = new FrequencyDialog(DialInput.MhzText(current)) { Owner = this };
        if (w.ShowDialog() != true || w.Value.Length == 0) return;
        if (DialInput.Parse(w.Value) is long hz) RequestFrequency(d, hz);
        else ShowStatus(Lang.M("Frequenza non capita: {0}", w.Value), true);
    }

    private void RequestFrequency(Dial d, long hz)
    {
        if (RefusedInTx()) return;
        SetVfo(d.Vfo, hz);
    }

    private bool RefusedInTx()
    {
        if (_state?.Tx != true) return false;
        ShowStatus(Lang.M("Interrompere la trasmissione o la sintonizzazione prima di modificare la frequenza."), true);
        return true;
    }

    /// <summary>Scatti della rotella, subito a video; alla radio ci pensa <see cref="WheelApply"/>.</summary>
    private void WheelTurn(Dial d, int steps, long weight)
    {
        if (Shown(d) is not long current) return;
        d.Wheel.Turn(steps, weight, current, Environment.TickCount64);
        ShowDial(d, d.Wheel.Target);
        StartDialTimer(d, WheelDial.SendMs);
    }

    private static void StartDialTimer(Dial d, int ms)
    {
        d.Timer.Stop();
        d.Timer.Interval = TimeSpan.FromMilliseconds(ms);
        d.Timer.Start();
    }

    /// <summary>Invia la frequenza della rotella 150 ms dopo l'ultimo scatto, una sola volta, e la tiene fino a poco dopo la conferma.</summary>
    private void WheelApply(Dial d)
    {
        if (d.Wheel.Tick(d.Awaiting, Read(d) ?? 0, Environment.TickCount64) == WheelDial.Do.Send)
        {
            var hz = d.Wheel.Target;
            var ok = _cat.IsConnected && !RefusedInTx();
            if (ok && !Ft991.IsValidFrequency(hz))
            {
                ShowStatus(Lang.M("Frequenza fuori gamma: {0} Hz", hz), true);
                ok = false;
            }
            d.Wheel.Sent(ok, Environment.TickCount64);
            if (ok) SendDial(d, hz);
        }
        if (d.Wheel.Active) StartDialTimer(d, WheelDial.RetryMs);
        else ShowDial(d, Read(d));   // il valore vero, senza aspettare la prossima lettura
    }

    private async void SendDial(Dial d, long hz)
    {
        d.Awaiting = true;
        try { await _cat.SetAsync(Ft991.SetFrequency(d.Vfo, hz)); }
        catch (Exception ex)
        {
            d.Wheel.Cancel();
            ShowStatus(Lang.E(ex), true, ex);
        }
        finally { d.Awaiting = false; }
    }

    // ------------------------------------------------------------------ banda e modo attivi in verde

    private Button? _litBand, _litMode;

    private void ShowBandAndMode(long? hz, char? mode)
    {
        // FM-N e AM-N non hanno un pulsante proprio: si accende quello del modo largo
        var code = mode switch { 'B' => '4', 'D' => '5', _ => mode };
        Light(ref _litBand, BandPanel.Children.OfType<Button>().FirstOrDefault(b => b.Tag is Ft991.Band r && hz >= r.MinHz && hz <= r.MaxHz));
        Light(ref _litMode, ModePanel.Children.OfType<Button>().FirstOrDefault(b => b.Tag is string t && t.Length == 1 && t[0] == code));
    }

    private void Light(ref Button? lit, Button? next)
    {
        if (ReferenceEquals(lit, next)) return;
        lit?.ClearValue(BackgroundProperty);
        lit?.ClearValue(ForegroundProperty);
        if (next is not null)
        {
            next.Background = (Brush)FindResource("AccentBrush");
            next.Foreground = (Brush)FindResource("WindowBrush");
        }
        lit = next;
    }
}
