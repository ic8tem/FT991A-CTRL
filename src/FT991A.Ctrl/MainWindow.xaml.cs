using System.ComponentModel;
using System.Globalization;
using System.IO.Ports;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FT991A.Ctrl.Cat;

namespace FT991A.Ctrl;

public partial class MainWindow : Window
{
    private readonly CatController _cat = new();
    private readonly TrafficLog _traffic = new();
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly Dictionary<string, string> _pendingSets = new();
    private readonly Dictionary<string, DateTime> _userTouched = new();
    private readonly DispatcherTimer _setTimer;

    private CancellationTokenSource? _pollCts;
    private RadioState? _state;
    private long? _shownVfoA;
    private bool _updating;
    private bool _closeReady;
    private CwWindow? _cw;
    private LogWindow? _log;

    public MainWindow()
    {
        InitializeComponent();

        _setTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _setTimer.Tick += SetTimer_Tick;

        foreach (var baud in new[] { 4800, 9600, 19200, 38400 }) BaudCombo.Items.Add(baud);
        BaudCombo.SelectedItem = _settings.Baud;
        if (BaudCombo.SelectedIndex < 0) BaudCombo.SelectedItem = 38400;
        RtsCombo.SelectedIndex = _settings.RtsCts ? 1 : 0;
        RefreshPorts();

        foreach (var band in Ft991.Bands)
        {
            var b = new Button { Content = band.Label, Tag = band, MinWidth = 38 };
            b.Click += Band_Click;
            BandPanel.Children.Add(b);
        }

        _cat.Traffic += _traffic.Add;
        _cat.ConnectionChanged += c => Dispatcher.InvokeAsync(() => OnConnectionChanged(c));
    }

    // ------------------------------------------------------------------ collegamento

    private void RefreshPorts()
    {
        var current = PortCombo.SelectedItem as string ?? _settings.Port;
        var ports = SerialPort.GetPortNames().Distinct()
            .OrderBy(p => p.Length).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        PortCombo.ItemsSource = ports;
        if (current is not null && ports.Contains(current)) PortCombo.SelectedItem = current;
        else if (ports.Length > 0) PortCombo.SelectedIndex = 0;
    }

    private void RefreshPorts_Click(object sender, RoutedEventArgs e) => RefreshPorts();

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (_cat.IsConnected)
        {
            ConnectButton.IsEnabled = false;
            await DisconnectAsync();
            ConnectButton.IsEnabled = true;
            return;
        }

        if (PortCombo.SelectedItem is not string port) { ShowStatus("Nessuna porta COM selezionata.", true); return; }
        var baud = BaudCombo.SelectedItem is int b ? b : 38400;
        var rtsCts = RtsCombo.SelectedIndex == 1;

        try
        {
            _cat.Connect(port, baud, rtsCts);
        }
        catch (Exception ex)
        {
            ShowStatus($"Impossibile aprire {port}: {ex.Message}  (porta occupata da un altro programma?)", true);
            return;
        }

        _settings.Port = port; _settings.Baud = baud; _settings.RtsCts = rtsCts; _settings.Save();

        ConnectButton.IsEnabled = false;
        try
        {
            await _cat.SetAsync("AI0;");    // nessuna Auto-Information: lo stato viene letto dal poller
            var id = await _cat.QueryAsync("ID;", TimeSpan.FromMilliseconds(1000));
            ShowStatus($"Radio collegata su {port} · risposta {id}");
        }
        catch (TimeoutException)
        {
            ShowStatus("La radio non risponde a ID;  → verifica: Enhanced COM Port, baud = menu 031, " +
                       "opzione RTS coerente con il menu 033, nessun altro programma sulla porta.", true);
        }
        catch (Exception ex)
        {
            ShowStatus("Errore iniziale CAT: " + ex.Message, true);
        }
        finally
        {
            ConnectButton.IsEnabled = true;
        }

        if (_cat.IsConnected) StartPolling();
    }

    private void StartPolling()
    {
        _pollCts?.Cancel();
        var cts = new CancellationTokenSource();
        _pollCts = cts;
        var poller = new RadioPoller(_cat);
        poller.StateUpdated += s => Dispatcher.InvokeAsync(() => { if (!cts.IsCancellationRequested) Apply(s); });
        _ = Task.Run(() => poller.RunAsync(cts.Token));
    }

    private async Task DisconnectAsync()
    {
        _pollCts?.Cancel();
        _pollCts = null;
        if (_cat.IsConnected && _state?.Tx == true)
        {
            try { await _cat.SetAsync("TX0;").WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
        }
        await _cat.DisconnectAsync();
    }

    private void OnConnectionChanged(bool connected)
    {
        RadioPanel.IsEnabled = connected;
        ConnectButton.Content = connected ? "Disconnetti" : "Connetti";
        PortCombo.IsEnabled = BaudCombo.IsEnabled = RtsCombo.IsEnabled = !connected;
        CatStatus.Text = connected ? $"● CAT {_cat.PortName}" : "● DISCONNESSO";
        CatStatus.Foreground = connected ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("WarnBrush");
        if (!connected)
        {
            _pollCts?.Cancel();
            _pollCts = null;
            _state = null;
            TxBadge.Visibility = Visibility.Collapsed;
            PttButton.ClearValue(BackgroundProperty);
            if (!StatusText.Text.StartsWith("Errore", StringComparison.Ordinal)) ShowStatus("CAT disconnesso.");
        }
    }

    // ------------------------------------------------------------------ aggiornamento display

    private bool Recently(string key, int ms = 1500) =>
        _userTouched.TryGetValue(key, out var t) && (DateTime.UtcNow - t).TotalMilliseconds < ms;

    private void Apply(RadioState s)
    {
        _state = s;
        _updating = true;
        try
        {
            if (!Recently("FA", 800))
            {
                _shownVfoA = s.VfoA;
                VfoAText.Text = Ft991.FormatHz(s.VfoA);
            }
            VfoBText.Text = Ft991.FormatHz(s.VfoB);
            ModeText.Text = Ft991.ModeName(s.Mode);
            BandText.Text = Ft991.BandName(s.VfoA);

            TxBadge.Visibility = s.Tx ? Visibility.Visible : Visibility.Collapsed;
            if (s.Tx) PttButton.Background = (Brush)FindResource("TxBrush");
            else PttButton.ClearValue(BackgroundProperty);

            SBar.Value = s.Tx ? 0 : s.SMeter ?? 0;
            SText.Text = s.Tx ? "—" : Ft991.SMeterLabel(s.SMeter);
            PoBar.Value = s.PoRaw ?? 0;
            PoText.Text = s.Tx && s.PoRaw is int po ? $"≈{Ft991.PowerWatts(po):0} W" : "—";
            SwrBar.Value = s.Tx ? s.SwrRaw ?? 0 : 0;
            SwrText.Text = s.Tx && s.SwrRaw is int swr ? swr.ToString(CultureInfo.InvariantCulture) : "—";
            AlcBar.Value = s.AlcRaw ?? 0;
            AlcText.Text = s.Tx && s.AlcRaw is int alc ? alc.ToString(CultureInfo.InvariantCulture) : "—";

            SetSlider(AfSlider, s.AfGain);
            SetSlider(RfSlider, s.RfGain);
            SetSlider(SqlSlider, s.Squelch);
            SetSlider(MicSlider, s.MicGain);
            SetSlider(PwrSlider, s.Power);

            if (!Recently("NB0") && s.Nb is bool nb) NbToggle.IsChecked = nb;
            if (!Recently("NR0") && s.Nr is bool nr) NrToggle.IsChecked = nr;
            if (!Recently("RA0") && s.Att is bool att) AttToggle.IsChecked = att;
            if (!Recently("PA0") && s.Preamp is int pa && pa is >= 0 and <= 2) PreampCombo.SelectedIndex = pa;

            var problems = s.Timeouts + s.Errors;
            if (problems > 0 && !StatusText.Text.StartsWith("Errore", StringComparison.Ordinal))
                ShowStatus($"Ciclo {s.CycleMs:0} ms · timeout {s.Timeouts} · errori {s.Errors}  (dettagli in LOG / TEST)");
        }
        finally
        {
            _updating = false;
        }
    }

    private void SetSlider(Slider slider, int? value)
    {
        if (value is not int v || Recently((string)slider.Tag)) return;
        slider.Value = Math.Clamp(v, slider.Minimum, slider.Maximum);
    }

    private void ShowStatus(string text, bool error = false)
    {
        StatusText.Text = error ? "Errore: " + text : text;
        StatusText.Foreground = error ? (Brush)FindResource("WarnBrush") : (Brush)FindResource("DimBrush");
    }

    // ------------------------------------------------------------------ comandi

    private async void Send(string command)
    {
        if (!_cat.IsConnected) return;
        try { await _cat.SetAsync(command); }
        catch (Exception ex) { ShowStatus(ex.Message, true); }
    }

    /// <summary>Raggruppa le impostazioni rapide (slider, rotella) e invia solo l'ultimo valore.</summary>
    private void QueueSet(string key, string command)
    {
        _pendingSets[key] = command;
        _userTouched[key] = DateTime.UtcNow;
        _setTimer.Stop();
        _setTimer.Start();
    }

    private void SetTimer_Tick(object? sender, EventArgs e)
    {
        _setTimer.Stop();
        var commands = _pendingSets.Values.ToArray();
        _pendingSets.Clear();
        foreach (var c in commands) Send(c);
    }

    private void Level_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating || !IsLoaded || !_cat.IsConnected) return;
        var slider = (Slider)sender;
        var prefix = (string)slider.Tag;
        var v = (int)Math.Round(slider.Value);
        QueueSet(prefix, $"{prefix}{v:D3};");
    }

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        var t = (ToggleButton)sender;
        var prefix = (string)t.Tag;
        _userTouched[prefix] = DateTime.UtcNow;
        Send($"{prefix}{(t.IsChecked == true ? 1 : 0)};");
    }

    private void Preamp_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || !IsLoaded || PreampCombo.SelectedIndex < 0) return;
        _userTouched["PA0"] = DateTime.UtcNow;
        Send($"PA0{PreampCombo.SelectedIndex};");
    }

    private void Band_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not Ft991.Band band) return;
        if (band.BsCode is not null) Send($"BS{band.BsCode};");
        else SetVfoA(band.DefaultHz, immediate: true);
    }

    private void Mode_Click(object sender, RoutedEventArgs e) => Send($"MD0{(string)((Button)sender).Tag};");

    private void AtoB_Click(object sender, RoutedEventArgs e) => Send("AB;");

    private void Swap_Click(object sender, RoutedEventArgs e) => Send("SV;");

    private void Ptt_Click(object sender, RoutedEventArgs e) => Send(_state?.Tx == true ? "TX0;" : "TX1;");

    private void SetVfoA(long hz, bool immediate)
    {
        if (!Ft991.IsValidFrequency(hz)) { ShowStatus($"Frequenza fuori gamma: {hz} Hz", true); return; }
        _shownVfoA = hz;
        VfoAText.Text = Ft991.FormatHz(hz);
        _userTouched["FA"] = DateTime.UtcNow;
        var cmd = Ft991.SetFrequency('A', hz);
        if (immediate) Send(cmd); else QueueSet("FA", cmd);
    }

    private void VfoA_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_cat.IsConnected || (_shownVfoA ?? _state?.VfoA) is not long hz) return;
        long step = (Keyboard.Modifiers & ModifierKeys.Control) != 0 ? 1000
                  : (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 10 : 100;
        var dir = e.Delta > 0 ? 1 : -1;
        var next = (hz / step) * step + dir * step;
        SetVfoA(next, immediate: false);
        e.Handled = true;
    }

    private void FreqEntry_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var text = FreqEntry.Text.Trim().Replace(',', '.');
        if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var khz))
        {
            SetVfoA((long)Math.Round(khz * 1000m), immediate: true);
            FreqEntry.Clear();
        }
        else ShowStatus("Frequenza non valida: scrivi i kHz, es. 7074 o 144300.5", true);
    }

    // ------------------------------------------------------------------ finestre

    private void OpenCw_Click(object sender, RoutedEventArgs e)
    {
        if (_cw is null)
        {
            _cw = new CwWindow();           // finestra indipendente: non ha Owner, può stare su un altro monitor
            _cw.Closed += (_, _) => _cw = null;
            _cw.Show();
        }
        else { _cw.WindowState = WindowState.Normal; _cw.Activate(); }
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        if (_log is null)
        {
            _log = new LogWindow(_cat, _traffic) { Owner = this };
            _log.Closed += (_, _) => _log = null;
            _log.Show();
        }
        else { _log.WindowState = WindowState.Normal; _log.Activate(); }
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_closeReady) { base.OnClosing(e); return; }
        e.Cancel = true;
        try { await DisconnectAsync(); } catch { }
        _closeReady = true;
        _cw?.Close();
        Close();
    }
}
