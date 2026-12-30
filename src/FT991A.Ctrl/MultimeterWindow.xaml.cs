using System.Globalization;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using FT991A.Ctrl.Cat;

namespace FT991A.Ctrl;

/// <summary>
/// Multimetro ad ago in una finestra indipendente (senza Owner: può stare su un altro monitor).
/// Mostra gli stati del poller, non parla con la radio. «≈» = valore assunto o estrapolato, non misurato.
/// </summary>
public partial class MultimeterWindow : Window
{
    private readonly AppSettings _settings;
    private readonly EfficiencyMeter _efficiency;
    private RadioState? _state;

    public MultimeterWindow(AppSettings settings, EfficiencyMeter efficiency)
    {
        InitializeComponent();
        Ui.Attach(this, Needle.InvalidateVisual);
        _settings = settings;
        _efficiency = efficiency;
        if (settings.MeterWidth is double w && settings.MeterHeight is double h) { Width = Math.Max(MinWidth, w); Height = Math.Max(MinHeight, h); }
        if (settings.MeterLeft is double l && settings.MeterTop is double t && CwWindow.OnScreen(l, t)) { Left = l; Top = t; }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowScale();
    }

    /// <summary>Ultimo stato della radio, o null se il CAT è scollegato.</summary>
    public void Update(RadioState? s)
    {
        _state = s;
        Needle.Update(s, _efficiency.Percent);
        var p = s is null ? new PowerReading(null, null, false, null, null, null, null) : _efficiency.Read(s);
        VoltsText.Text = Number(p.Volts, "0.0", " V");
        AmpsText.Text = Number(p.Amps, "0.0", " A", p.AmpsEstimated);
        FinalText.Text = Number(p.FinalWatts, "0", " W", p.AmpsEstimated || _efficiency.MeasuresTotal);
        TotalText.Text = Number(p.TotalWatts, "0", " W", p.AmpsEstimated || !_efficiency.MeasuresTotal);
        IdleText.Text = Number(p.IdleWatts, "0", " W", true);
        RfText.Text = Number(p.RfWatts, "0", " W");
        // in ricezione resta quella dell'ultima trasmissione, attenuata
        var eff = s is null ? null : _efficiency.Percent;
        EffText.Text = Number(eff, "0", "%", true);
        EffText.Foreground = eff is double e ? EfficiencyColor.For(e) : (Brush)FindResource("DimBrush");
        EffText.Opacity = s?.Tx == true ? 1 : 0.7;
    }

    private static string Number(double? v, string format, string unit, bool estimated = false) =>
        v is double d ? (estimated ? "≈" : "") + d.ToString(format, CultureInfo.InvariantCulture) + unit : "—";

    private void Scale_Click(object sender, RoutedEventArgs e)
    {
        _settings.MeterScale = Enum.Parse<NeedleTx>((string)((ToggleButton)sender).Tag);
        ShowScale();
    }

    private void ShowScale()
    {
        foreach (var b in Scales.Children.OfType<ToggleButton>()) b.IsChecked = (string)b.Tag == _settings.MeterScale.ToString();
        Needle.TxScale = _settings.MeterScale;
        Update(_state);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (WindowState == WindowState.Normal)
        {
            _settings.MeterLeft = Left; _settings.MeterTop = Top;
            _settings.MeterWidth = Width; _settings.MeterHeight = Height;
        }
        _settings.Save();
        base.OnClosed(e);
    }
}
