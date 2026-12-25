using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using System.Windows;
using FT991A.Ctrl.Cat;

namespace FT991A.Ctrl;

public partial class LogWindow : Window
{
    private const int MaxLines = 5000;
    private readonly CatController _cat;
    private readonly TrafficLog _traffic;
    private readonly ObservableCollection<string> _lines = new();
    private Dictionary<string, string>? _snapshotA;

    public LogWindow(CatController cat, TrafficLog traffic)
    {
        InitializeComponent();
        Ui.Attach(this, Reload);
        _cat = cat;
        _traffic = traffic;
        LogList.ItemsSource = _lines;
        Reload();
        _traffic.Added += OnTraffic;
        Closed += (_, _) => _traffic.Added -= OnTraffic;
    }

    // ------------------------------------------------------------------ log

    private bool Visible(CatTraffic t)
    {
        if (HidePolling.IsChecked != true) return true;
        return t.Kind == CatTrafficKind.Error || t.Kind == CatTrafficKind.Info || t.Text.Contains("scartato", StringComparison.Ordinal);
    }

    /// <summary>Riga a schermo: i frame CAT così come sono, eventi ed errori nella lingua scelta (il file resta in italiano).</summary>
    private static string Line(CatTraffic t) =>
        TrafficLog.Format(t.Kind is CatTrafficKind.Error or CatTrafficKind.Info || t.Text.Contains("scartato", StringComparison.Ordinal)
            ? t with { Text = Ui.Show(Lang.Message(t.Text)) } : t);

    private void Reload()
    {
        _lines.Clear();
        foreach (var t in _traffic.Snapshot())
            if (Visible(t)) _lines.Add(Line(t));
        ScrollToEnd();
    }

    private void OnTraffic(CatTraffic t) => Dispatcher.InvokeAsync(() =>
    {
        if (!Visible(t)) return;
        _lines.Add(Line(t));
        while (_lines.Count > MaxLines) _lines.RemoveAt(0);
        ScrollToEnd();
    });

    private void ScrollToEnd()
    {
        if (AutoScroll.IsChecked == true && _lines.Count > 0) LogList.ScrollIntoView(_lines[^1]);
    }

    private void HidePolling_Click(object sender, RoutedEventArgs e) => Reload();

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(string.Join(Environment.NewLine, _lines)); } catch { }
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        _traffic.Clear();
        _lines.Clear();
    }

    // ------------------------------------------------------------------ test di affidabilità

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (!_cat.IsConnected) { Ui.Set(TestResult, Lang.M("CAT non connesso.")); return; }
        TestButton.IsEnabled = false;
        int ok = 0, timeouts = 0, errors = 0, bad = 0;
        double sum = 0, max = 0;
        var sw = new Stopwatch();
        const int total = 1000;
        var result = Txt.Empty;
        try
        {
            for (var i = 1; i <= total && _cat.IsConnected; i++)
            {
                sw.Restart();
                try
                {
                    var r = await _cat.QueryAsync("FA;");
                    if (Ft991.ParseLong(r, "FA") is not null && r.Length == 12) ok++; else bad++;
                }
                catch (TimeoutException) { timeouts++; }
                catch (CatException) { errors++; }
                var ms = sw.Elapsed.TotalMilliseconds;
                sum += ms; if (ms > max) max = ms;
                if (i % 25 == 0 || i == total)
                    Ui.Set(TestResult, result = Lang.M("{0}/{1} · corrette {2} · malformate {3} · timeout {4} · rifiutate {5} · media {6:0.0} ms · max {7:0} ms",
                        i, total, ok, bad, timeouts, errors, sum / i, max));
            }
        }
        catch (InvalidOperationException) { Ui.Set(TestResult, Lang.M("{0}  — interrotto: CAT disconnesso", result)); }
        finally { TestButton.IsEnabled = true; }
    }

    // ------------------------------------------------------------------ comandi manuali

    private async void ManualQuery_Click(object sender, RoutedEventArgs e)
    {
        try { ManualResult.Text = await _cat.QueryAsync(ManualCommand.Text, TimeSpan.FromSeconds(1)); }
        catch (Exception ex) { Ui.Set(ManualResult, Lang.E(ex)); }
    }

    private async void ManualSet_Click(object sender, RoutedEventArgs e)
    {
        var cmd = ManualCommand.Text.Trim();
        if (MessageBox.Show(this, Ui.Show(Lang.M("Inviare alla radio il comando di impostazione\n\n{0}\n\n?", cmd)), Ui.Show(Lang.M("Conferma")),
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        try { await _cat.SetAsync(cmd); Ui.Set(ManualResult, Lang.M("inviato")); }
        catch (Exception ex) { Ui.Set(ManualResult, Lang.E(ex)); }
    }

    // ------------------------------------------------------------------ studio DT GAIN

    // Solo comandi di LETTURA: nessun valore viene scritto nella radio.
    private static IEnumerable<string> SnapshotCommands()
    {
        for (var i = 1; i <= 153; i++) yield return $"EX{i:D3};";
        foreach (var c in new[] { "MG;", "AG0;", "RG0;", "SQ0;", "PC;", "PR0;", "PL;", "VG;", "VD;", "SH0;", "NA0;", "MD0;", "IF;" })
            yield return c;
    }

    private async Task<Dictionary<string, string>> TakeSnapshotAsync()
    {
        var result = new Dictionary<string, string>();
        var list = SnapshotCommands().ToList();
        var n = 0;
        foreach (var cmd in list)
        {
            n++;
            try { result[cmd] = await _cat.QueryAsync(cmd, TimeSpan.FromMilliseconds(500)); }
            catch (TimeoutException) { result[cmd] = "(timeout)"; }
            catch (CatException) { result[cmd] = "?;"; }
            if (n % 10 == 0) Ui.Set(SnapshotInfo, Lang.M("Lettura {0}/{1}…", n, list.Count));
        }
        return result;
    }

    private async void SnapshotA_Click(object sender, RoutedEventArgs e)
    {
        if (!_cat.IsConnected) { Ui.Set(SnapshotInfo, Lang.M("CAT non connesso.")); return; }
        SnapshotButton.IsEnabled = CompareButton.IsEnabled = false;
        try
        {
            _snapshotA = await TakeSnapshotAsync();
            Ui.Set(SnapshotInfo, Lang.M("Istantanea A: {0} valori. Ora cambia DT GAIN sulla radio e premi «Istantanea B».", _snapshotA.Count));
        }
        catch (InvalidOperationException) { Ui.Set(SnapshotInfo, Lang.M("Interrotto: CAT disconnesso.")); }
        finally
        {
            SnapshotButton.IsEnabled = true;
            CompareButton.IsEnabled = _snapshotA is not null;
        }
    }

    private async void SnapshotB_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshotA is null || !_cat.IsConnected) return;
        SnapshotButton.IsEnabled = CompareButton.IsEnabled = false;
        try
        {
            var b = await TakeSnapshotAsync();
            var diff = new StringBuilder();
            foreach (var (cmd, before) in _snapshotA)
                if (b.TryGetValue(cmd, out var after) && after != before)
                    diff.AppendLine($"{cmd,-8} {before}  →  {after}");

            var text = diff.Length == 0
                ? Lang.M("Nessuna differenza: il valore modificato non è leggibile con EX001-153 né con i livelli interrogati.")
                : Lang.M("{0}", diff.ToString().TrimEnd());
            _traffic.Add(new CatTraffic(DateTime.Now, CatTrafficKind.Info, "CONFRONTO ISTANTANEE:\n" + text.It));
            Ui.Set(SnapshotInfo, diff.Length == 0 ? Lang.M("Nessuna differenza trovata.") : Lang.M("Differenze trovate: vedi il log."));
            MessageBox.Show(this, Ui.Show(text), Ui.Show(Lang.M("Confronto istantanee A → B")));
        }
        catch (InvalidOperationException) { Ui.Set(SnapshotInfo, Lang.M("Interrotto: CAT disconnesso.")); }
        finally
        {
            SnapshotButton.IsEnabled = true;
            CompareButton.IsEnabled = true;
        }
    }
}
