using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FT991A.Ctrl.Cat;

namespace FT991A.Ctrl;

/// <summary>Grandezza scelta per la lancetta. ID, VDD ed efficienza solo nella finestra del multimetro.</summary>
public enum NeedleTx { Po, Swr, Alc, Id, Vdd, Eff }

/// <summary>
/// Strumento a lancetta facoltativo: S in ricezione, PO / ROS / ALC in trasmissione (clic per cambiare).
/// La lancetta segue il valore grezzo della radio (0-255); le scale usano le stesse tabelle delle barre.
/// ID (0-25 A), VDD (10-16 V) ed efficienza (0-100%) hanno scale lineari; ID e VDD si vedono anche in ricezione.
/// Il disegno è pensato per 216×122 e si ingrandisce con la finestra.
/// </summary>
public sealed class NeedleMeter : FrameworkElement
{
    private const double Sweep = 84;      // gradi fra inizio e fondo scala
    private static readonly Brush Face = Frozen("#111820"), Edge = Frozen("#3A4756"), Text = Frozen("#E8EEF2"), Dim = Frozen("#5C6B77"),
        Red = Frozen("#D9534F"), Accent = Frozen("#55C7A5"), Needle = Frozen("#F0B66A");
    private static readonly Typeface Font = new("Segoe UI");
    private static readonly Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private readonly DispatcherTimer _timer;
    private double _target, _shown;
    private const double AmpsFull = 25, VoltsMin = 10, VoltsMax = 16;
    private bool _tx;       // attiva la scala di sotto (in ricezione solo per ID e VDD)
    private string _value = "—";
    private NeedleTx _txScale = NeedleTx.Po;

    public event Action<NeedleTx>? TxScaleChanged;

    public NeedleMeter()
    {
        Cursor = Cursors.Hand;
        Ui.Tip(this, Lang.M("Ricezione: S-meter · Trasmissione: clic per scegliere PO, ROS o ALC"));
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) => Move();
        Unloaded += (_, _) => _timer.Stop();
    }

    public NeedleTx TxScale
    {
        get => _txScale;
        set { _txScale = Enum.IsDefined(value) ? value : NeedleTx.Po; InvalidateVisual(); }
    }

    public void Update(RadioState? s, double? efficiency = null)
    {
        var tx = s?.Tx == true || _txScale is NeedleTx.Id or NeedleTx.Vdd;
        int? id = s is null ? null : s.Tx ? s.IdRaw : s.IdRxRaw;
        double? raw = s is null ? null : !tx ? s.SMeter : _txScale switch
        {
            NeedleTx.Swr => s.SwrRaw,
            NeedleTx.Alc => s.AlcRaw,
            NeedleTx.Id => id is int i ? FromAmps(Ft991.CurrentAmps(i)) : null,
            NeedleTx.Vdd => s.VddRaw is int v ? FromVolts(Ft991.SupplyVolts(v)) : null,
            NeedleTx.Eff => efficiency is double e ? FromPercent(e) : null,
            _ => s.PoRaw,
        };
        var text = raw is not double r ? "—" : !tx ? Ft991.SMeterLabel((int)r) : _txScale switch
        {
            NeedleTx.Swr => Ft991.SwrLabel((int)r),
            NeedleTx.Alc => r.ToString("0", CultureInfo.InvariantCulture),
            NeedleTx.Id => Ft991.DcLabel(null, id),
            NeedleTx.Vdd => Ft991.DcLabel(s!.VddRaw, null),
            NeedleTx.Eff => $"≈{efficiency:0}%",
            _ => $"{Ft991.PowerWatts((int)r):0} W",
        };
        var target = Math.Clamp(raw ?? 0, 0, 255);
        if (tx == _tx && text == _value && target == _target) return;
        _tx = tx; _value = text; _target = target;
        InvalidateVisual();
        if (IsVisible) _timer.Start(); else _shown = target;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        TxScale = (NeedleTx)(((int)_txScale + 1) % 3);      // nella finestra principale solo PO, ROS e ALC
        TxScaleChanged?.Invoke(_txScale);
    }

    private static double FromAmps(double a) => a / AmpsFull * 255;
    private static double FromVolts(double v) => (v - VoltsMin) / (VoltsMax - VoltsMin) * 255;
    private static double FromPercent(double p) => p / 100 * 255;

    // Come uno strumento vero: sale in fretta, scende piano.
    private void Move()
    {
        var d = _target - _shown;
        if (Math.Abs(d) < 0.4) { _shown = _target; _timer.Stop(); }
        else _shown += d * (d > 0 ? 0.35 : 0.18);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 80 || h < 60) return;
        var zoom = Math.Max(1, Math.Min(w / 216, h / 122));
        w /= zoom; h /= zoom;
        dc.PushTransform(new ScaleTransform(zoom, zoom));
        dc.DrawRoundedRectangle(Face, new Pen(Edge, 1), new Rect(0.5, 0.5, w - 1, h - 1), 6, 6);
        dc.PushClip(new RectangleGeometry(new Rect(1, 1, w - 2, h - 2), 6, 6));

        // centro sotto il bordo: arco largo e piatto
        var radius = Math.Min((w / 2 - 20) / Math.Sin(Sweep / 2 * Math.PI / 180), h * 1.25);
        var c = new Point(w / 2, 32 + radius);

        // scala di sopra: S
        Arc(dc, c, radius, 0, 130, _tx ? Dim : Text);
        Arc(dc, c, radius, 130, 255, _tx ? Dim : Red);
        foreach (var (label, db) in new[] { ("1", -48.0), ("3", -36), ("5", -24), ("7", -12), ("9", 0), ("+20", 20), ("+40", 40), ("+60", 60) })
            Tick(dc, c, radius, Ft991.RawFromSDb(db), 6, label, _tx ? Dim : db > 0 ? Red : Text, outside: true);

        // scala di sotto: quella scelta per la trasmissione
        var r2 = radius - 16;
        var on = _tx ? Accent : Dim;
        Arc(dc, c, r2, 0, 255, on);
        switch (_txScale)
        {
            case NeedleTx.Swr:
                foreach (var v in new[] { 1.0, 1.5, 2, 3, 5 })
                    Tick(dc, c, r2, Ft991.RawFromSwr(v), -5, v.ToString("0.#", CultureInfo.InvariantCulture), _tx && v >= 3 ? Red : on, outside: false);
                break;
            case NeedleTx.Alc:
                foreach (var v in new[] { 0, 64, 128, 192, 255 }) Tick(dc, c, r2, v, -5, v.ToString(CultureInfo.InvariantCulture), on, outside: false);
                break;
            case NeedleTx.Id:
                for (var v = 0; v <= AmpsFull; v += 5) Tick(dc, c, r2, FromAmps(v), -5, v.ToString(CultureInfo.InvariantCulture), on, outside: false);
                break;
            case NeedleTx.Vdd:
                // alimentazione ammessa: 13,8 V ± 15%
                for (var v = (int)VoltsMin; v <= VoltsMax; v++)
                    Tick(dc, c, r2, FromVolts(v), -5, v.ToString(CultureInfo.InvariantCulture), _tx && v is < 12 or > 15 ? Red : on, outside: false);
                break;
            case NeedleTx.Eff:
                for (var v = 0; v <= 100; v += 20) Tick(dc, c, r2, FromPercent(v), -5, v.ToString(CultureInfo.InvariantCulture), on, outside: false);
                break;
            default:
                foreach (var v in new[] { 0, 5, 10, 25, 50, 100 }) Tick(dc, c, r2, Ft991.RawFromWatts(v), -5, v.ToString(CultureInfo.InvariantCulture), on, outside: false);
                break;
        }

        // scritte: grandezza a sinistra, valore a destra
        var name = !_tx ? "S" : _txScale switch { NeedleTx.Swr => Lang.T("ROS"), NeedleTx.Alc => "ALC", NeedleTx.Id => "ID", NeedleTx.Vdd => "VDD", NeedleTx.Eff => "η", _ => "PO" };
        var ft = Label(name, 11, _tx ? Accent : Dim, Bold);
        dc.DrawText(ft, new Point(8, h - ft.Height - 5));
        ft = Label(_value, 13, Text, Bold);
        dc.DrawText(ft, new Point(w - ft.Width - 8, h - ft.Height - 4));

        dc.DrawLine(new Pen(Needle, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, At(c, radius * 0.2, _shown), At(c, radius + 3, _shown));
        dc.Pop();
        dc.Pop();
    }

    private static Point At(Point c, double r, double raw)
    {
        var a = (raw / 255 - 0.5) * Sweep * Math.PI / 180;
        return new Point(c.X + r * Math.Sin(a), c.Y - r * Math.Cos(a));
    }

    private static void Arc(DrawingContext dc, Point c, double r, double from, double to, Brush b)
    {
        var g = new StreamGeometry();
        using (var x = g.Open())
        {
            x.BeginFigure(At(c, r, from), false, false);
            x.ArcTo(At(c, r, to), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
        }
        dc.DrawGeometry(null, new Pen(b, 1.5), g);
    }

    private void Tick(DrawingContext dc, Point c, double r, double raw, double len, string label, Brush b, bool outside)
    {
        dc.DrawLine(new Pen(b, 1.5), At(c, r, raw), At(c, r + len, raw));
        var ft = Label(label, 10, b, Font);
        var p = At(c, r + (outside ? 13 : -12), raw);
        dc.DrawText(ft, new Point(p.X - ft.Width / 2, p.Y - ft.Height / 2));
    }

    private FormattedText Label(string s, double size, Brush b, Typeface f) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, f, size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static Brush Frozen(string color)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        b.Freeze();
        return b;
    }
}
