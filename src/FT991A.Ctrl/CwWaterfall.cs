// FT991A-CTRL — cascata orizzontale per la finestra CW
// Adattata a WPF da CWKey (github.com/IZ0JNY/CWKey, src/HfSunSdr.App/HWaterfall.cs), Copyright (C) 2026 IZ0JNY;
// tavolozza e adattamento al rumore derivati da IP-TRX-CTRL (UI/Waterfall.cs), Copyright (C) 2026 IC8TEM
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FT991A.Ctrl.Cw;

namespace FT991A.Ctrl;

/// <summary>
/// Cascata orizzontale dell'audio: il tempo scorre da sinistra a destra (il presente a destra), la frequenza
/// è in verticale. La fascia del decoder è evidenziata, il pitch della radio è segnato ai bordi e sotto la
/// cascata compaiono le lettere decodificate, allineate ai segni che le hanno prodotte (grigie finché DeepCW
/// non è sicuro, poi bianche). Rotella: secondi visibili; Ctrl + rotella: intensità; Maiusc + rotella: bianco.
/// </summary>
public sealed class CwWaterfall : FrameworkElement
{
    public const double MinHz = 200, NarrowHz = 1400, WideHz = 3000;
    private const int Cap = 1000;               // colonne tenute (circa 21 s)
    private const double LabelH = 22;
    // si tiene sempre 200–3000 Hz; si mostra fino a ViewMaxHz
    private readonly int _b0 = (int)(MinHz / Spectrum.BinHz), _b1 = (int)(WideHz / Spectrum.BinHz);
    private int Bins => _b1 - _b0;
    private int ViewBins => Math.Clamp((int)(ViewMaxHz / Spectrum.BinHz) - _b0, 8, Bins);
    private int _bmpRows;
    private readonly float[] _db;
    private readonly double[] _times = new double[Cap];
    private int _head, _count;
    private WriteableBitmap? _bmp;
    private int _bmpCols;
    private int[] _pixels = Array.Empty<int>();
    private readonly int[] _palette = BuildPalette();
    private int[]? _lut;
    private int _lutCap = -1;
    private double _floor = -100, _top = 30;
    private static readonly int[] Gamma = BuildGamma();
    private readonly List<(string text, double t)> _chars = new();
    private readonly List<(string text, double t)> _pending = new();

    public double PitchHz { get; set; } = 600;
    public double DecodeHz { get; set; } = 600;
    public double Intensity { get; set; } = 50;
    public double White { get; set; } = 40;
    public double Seconds { get; set; } = 10;
    /// <summary>Frequenza audio più alta mostrata: 1400 Hz in CW, 3000 Hz negli altri modi (FT8 arriva a 3 kHz).</summary>
    public double ViewMaxHz { get; set; } = NarrowHz;
    /// <summary>Rotella: nuovi secondi, intensità o bianco (da salvare nelle impostazioni).</summary>
    public event Action? ViewChanged;
    /// <summary>Clic sinistro su una traccia: frequenza audio (Hz).</summary>
    public event Action<double>? FrequencyClicked;

    private static readonly Typeface Mono = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface MonoBold = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Brush Back = Frozen(new SolidColorBrush(Color.FromRgb(2, 6, 30)));
    private static readonly Brush LabelBack = Frozen(new SolidColorBrush(Color.FromRgb(12, 16, 24)));
    private static readonly Brush Band = Frozen(new SolidColorBrush(Color.FromArgb(60, 120, 170, 255)));
    private static readonly Brush Muted = Frozen(new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)));
    private static readonly Brush Grey = Frozen(new SolidColorBrush(Color.FromArgb(170, 170, 180, 190)));
    private static readonly Pen PitchPen = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromArgb(230, 60, 210, 100))), 2));

    private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    public CwWaterfall()
    {
        _db = new float[Cap * Bins];
        ClipToBounds = true;
        Cursor = Cursors.Cross;
        Focusable = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    private static int[] BuildGamma()
    {
        var g = new int[256];
        for (int i = 0; i < 256; i++) g[i] = (int)Math.Round(255 * Math.Pow(i / 255.0, 1.4));
        return g;
    }

    private static int[] BuildPalette()
    {
        // blu notte → verde → giallo → bianco
        var stops = new (double p, byte r, byte g, byte b)[] { (0, 4, 10, 60), (0.4, 10, 40, 140), (0.62, 20, 150, 120), (0.8, 60, 230, 60), (0.93, 230, 240, 70), (1, 255, 255, 255) };
        var pal = new int[256];
        for (int i = 0; i < 256; i++)
        {
            double x = i / 255.0;
            int k = 0;
            while (k < stops.Length - 2 && x > stops[k + 1].p) k++;
            var a = stops[k]; var b = stops[k + 1];
            double t = Math.Clamp((x - a.p) / (b.p - a.p), 0, 1);
            byte r = (byte)(a.r + (b.r - a.r) * t), g = (byte)(a.g + (b.g - a.g) * t), bl = (byte)(a.b + (b.b - a.b) * t);
            pal[i] = unchecked((int)0xFF000000) | (r << 16) | (g << 8) | bl;
        }
        return pal;
    }

    /// <summary>Aggiunge una riga dello spettro con il suo istante (thread dell'interfaccia).</summary>
    public void Add(float[] row, double seconds)
    {
        var seg = new float[Bins];
        Array.Copy(row, _b0, seg, 0, Math.Min(Bins, row.Length - _b0));
        // nero e bianco si misurano solo sulla parte mostrata
        int vb = ViewBins;
        var copy = seg[..vb];
        Array.Sort(copy);
        _floor = _count == 0 ? copy[copy.Length / 2] : _floor + (copy[copy.Length / 2] - _floor) * 0.02;
        int col = _head * Bins;
        float mx = 0;
        for (int k = 0; k < Bins; k++) { float v = (float)(seg[k] - _floor); _db[col + k] = v; if (k < vb && v > mx) mx = v; }
        _top = mx > _top ? mx : _top + (mx - _top) * 0.002;   // scala automatica: sale subito, scende in ~10 s
        _times[_head] = seconds;
        _head = (_head + 1) % Cap;
        if (_count < Cap) _count++;
    }

    public void AddChars(IEnumerable<DeepCwChar> chars)
    {
        foreach (var c in chars) _chars.Add((c.Text, c.Seconds));
        if (_chars.Count > 400) _chars.RemoveRange(0, _chars.Count - 300);
    }

    /// <summary>Una lettera del decoder classico, all'istante in cui è uscita.</summary>
    public void AddChar(string text, double seconds)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        _chars.Add((text, seconds));
        if (_chars.Count > 400) _chars.RemoveRange(0, _chars.Count - 300);
    }

    public void SetPending(IEnumerable<DeepCwChar> chars)
    {
        _pending.Clear();
        foreach (var c in chars) _pending.Add((c.Text, c.Seconds));
    }

    public void ClearChars() { _chars.Clear(); _pending.Clear(); }

    public void Clear()
    {
        _count = 0; _head = 0; _top = 30;
        ClearChars();
        InvalidateVisual();
    }

    private double Y(double hz, double h) => (ViewMaxHz - hz) / (ViewMaxHz - MinHz) * h;

    protected override void OnRender(DrawingContext ctx)
    {
        double w = ActualWidth, h = ActualHeight - LabelH;
        if (w < 20 || h < 10) return;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        ctx.DrawRectangle(Back, null, new Rect(0, 0, w, h));
        ctx.DrawRectangle(LabelBack, null, new Rect(0, h, w, LabelH));
        if (_count == 0)
        {
            var wait = Text(Ui.Show(Lang.M("in attesa dell'audio…")), 12, Muted, Mono, dpi);
            ctx.DrawText(wait, new Point((w - wait.Width) / 2, (h - wait.Height) / 2));
            return;
        }
        double now = _times[(_head - 1 + Cap) % Cap];
        double dt = _count > 1 ? Math.Max(0.005, (now - _times[(_head - _count + Cap) % Cap]) / (_count - 1)) : 0.0214;
        int cols = (int)Math.Max(1, Math.Min(_count, Math.Ceiling(Seconds / dt)));
        int vb = ViewBins;
        if (_bmp == null || _bmpCols != cols || _bmpRows != vb)
        {
            _bmp = new WriteableBitmap(cols, vb, 96, 96, PixelFormats.Bgra32, null);
            _bmpCols = cols;
            _bmpRows = vb;
            _pixels = new int[cols * vb];
        }
        // scala automatica: il nero poco sopra il rumore, il bianco al picco (al più 80 dB sopra); l'intensità sposta il nero
        float range = (float)Math.Clamp(_top - 4, 20, 80);
        float offset = (float)(4 + (50 - Intensity) * 0.2), scale = 255f / range;
        int cap = (int)Math.Round(185 + 70 * Math.Clamp(White, 0, 100) / 100);
        var lut = _lut;
        if (lut == null || _lutCap != cap)
        {
            lut = _lut = new int[256];
            for (int i = 0; i < 256; i++) lut[i] = _palette[Gamma[i] * cap / 255];
            _lutCap = cap;
        }
        for (int y = 0; y < vb; y++)
        {
            int k = vb - 1 - y, o = y * cols;
            for (int x = 0; x < cols; x++)
            {
                int c = (_head - cols + x + Cap) % Cap;
                float v = (_db[c * Bins + k] - offset) * scale;
                _pixels[o + x] = lut[v <= 0 ? 0 : v >= 255 ? 255 : (int)v];
            }
        }
        _bmp.WritePixels(new Int32Rect(0, 0, cols, vb), _pixels, cols * 4, 0);
        double span = cols * dt;
        double wImg = Math.Min(w, w * span / Seconds);   // all'avvio la cascata riempie la finestra da destra
        ctx.DrawImage(_bmp, new Rect(w - wImg, 0, wImg, h));

        // fascia del decoder (±18 Hz, quanto guarda DeepCW) e pitch della radio ai bordi
        double yd = Y(DecodeHz, h), band = Math.Max(3, 36 / (ViewMaxHz - MinHz) * h);
        ctx.DrawRectangle(Band, null, new Rect(0, yd - band / 2, w, band));
        double yp = Y(PitchHz, h);
        ctx.DrawLine(PitchPen, new Point(0, yp), new Point(8, yp));
        ctx.DrawLine(PitchPen, new Point(w - 8, yp), new Point(w, yp));
        foreach (int f in ViewMaxHz > 2000 ? new[] { 500, 1000, 1500, 2000, 2500 } : new[] { 400, 600, 800, 1000, 1200 })
        {
            var ft = Text(f.ToString(CultureInfo.InvariantCulture), 9, Muted, Mono, dpi);
            ctx.DrawText(ft, new Point(2, Y(f, h) - ft.Height / 2));
        }

        // lettere sotto la cascata, alla loro posizione nel tempo
        double t0 = now - Seconds;
        void Letters(List<(string text, double t)> list, Brush b)
        {
            foreach (var (text, t) in list)
            {
                if (t < t0) continue;
                double x = (t - t0) / Seconds * w;
                var ft = Text(text, 15, b, MonoBold, dpi);
                ctx.DrawText(ft, new Point(Math.Clamp(x - ft.Width / 2, 0, Math.Max(0, w - ft.Width)), h + (LabelH - ft.Height) / 2));
            }
        }
        Letters(_chars, Brushes.White);
        double lastFinal = _chars.Count > 0 ? _chars[^1].t : double.MinValue;
        _pending.RemoveAll(p => p.t <= lastFinal);
        Letters(_pending, Grey);

        var info = Text(Ui.Show(Lang.M("{0:0} s  bianco {1:0}%", Seconds, White)), 9, Muted, Mono, dpi);
        ctx.DrawText(info, new Point(w - info.Width - 3, 2));
    }

    private static FormattedText Text(string s, double size, Brush b, Typeface tf, double dpi) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, size, b, dpi);

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        bool up = e.Delta > 0;
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) Intensity = Math.Clamp(Intensity + (up ? 5 : -5), 0, 100);
        else if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) White = Math.Clamp(White + (up ? 10 : -10), 0, 100);
        else Seconds = Math.Clamp(Math.Round(Seconds * (up ? 0.8 : 1.25)), 3, 20);
        e.Handled = true;
        ViewChanged?.Invoke();
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        double h = ActualHeight - LabelH;
        double y = e.GetPosition(this).Y;
        if (y > h || h <= 0) return;
        FrequencyClicked?.Invoke(Math.Round(ViewMaxHz - y / h * (ViewMaxHz - MinHz)));
        e.Handled = true;
    }
}
