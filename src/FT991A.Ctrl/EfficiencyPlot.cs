using System.Globalization;
using System.Windows;
using System.Windows.Media;
using FT991A.Ctrl.Cat;

namespace FT991A.Ctrl;

/// <summary>Colori dell'efficienza RF: verde oltre il 55%, giallo 45–55%, rosso sotto il 45%.</summary>
public static class EfficiencyColor
{
    public static readonly Brush Green = Make("#55C7A5"), Yellow = Make("#F2D04B"), Red = Make("#E8645F");
    public static Brush For(double percent) => percent > 55 ? Green : percent >= 45 ? Yellow : Red;
    private static Brush Make(string c) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)); b.Freeze(); return b; }
}

/// <summary>Andamento dell'efficienza: un punto per trasmissione, dalla più vecchia (sinistra) alla più recente.</summary>
public sealed class EfficiencyPlot : FrameworkElement
{
    private const int Points = 200;
    private IReadOnlyList<EfficiencyRecord> _data = Array.Empty<EfficiencyRecord>();

    public void Show(IReadOnlyList<EfficiencyRecord> data) { _data = data.TakeLast(Points).ToList(); InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, left = 34, top = 6, bottom = h - 6;
        dc.DrawRectangle((Brush)FindResource("WindowBrush"), null, new Rect(0, 0, w, h));
        double Y(double p) => bottom - Math.Clamp(p, 0, 80) / 80 * (bottom - top);
        var dim = (Brush)FindResource("DimBrush");
        foreach (var p in new[] { 20, 45, 55 })
        {
            dc.DrawLine(new Pen(p == 20 ? EfficiencyColor.Red : dim, 0.6) { DashStyle = DashStyles.Dash }, new Point(left, Y(p)), new Point(w - 6, Y(p)));
            var t = new FormattedText(p + "%", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, dim, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(t, new Point(left - t.Width - 5, Y(p) - t.Height / 2));
        }
        if (_data.Count == 0) return;
        var step = (w - left - 14) / Math.Max(1, Math.Max(20, _data.Count) - 1);
        for (var i = 0; i < _data.Count; i++)
            dc.DrawEllipse(EfficiencyColor.For(_data[i].Percent), null, new Point(left + 6 + i * step, Y(_data[i].Percent)), 3, 3);
    }
}
