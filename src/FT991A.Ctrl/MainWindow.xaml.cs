using System.ComponentModel;
using System.Globalization;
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
    private readonly Ft991Rig _rig;
    private readonly TrafficLog _traffic = new();
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly Dictionary<string, string> _pendingSets = new();
    private readonly Dictionary<string, DateTime> _userTouched = new();
    private readonly DispatcherTimer _setTimer;
    private readonly DispatcherTimer _clockTimer;

    // Controlli generici: Tag "PREFISSO|LARGHEZZA" (es. "AG0|3", "IS0|±4")
    private readonly Dictionary<string, Slider> _sliders = new();
    private readonly Dictionary<string, ToggleButton> _toggles = new();

    private CancellationTokenSource? _pollCts;
    private RadioState? _state;
    private long? _shownVfoA;
    private long? _shownVfoB;
    private bool _updating;
    private bool _noReply;     // il poller dice che la radio non risponde
    private bool _statusIsError;   // la riga di stato mostra un errore: non va coperta dai messaggi ordinari
    private bool _closeReady;
    private bool _closing;

    // Riconnessione automatica: _wantConnected = l'utente vuole la radio collegata (non ha premuto Disconnetti).
    private readonly DispatcherTimer _reconnectTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool _wantConnected;
    private int _reconnectAttempts;

    // Efficienza del finale: misura, storico su file e avviso sotto il 20%
    private readonly EfficiencyMeter _efficiency = new();
    private readonly EfficiencyLog _efficiencyLog = new(AppSettings.EfficiencyPath);
    private EfficiencyAlert? _efficiencyAlert;
    private bool _efficiencyMuted;

    private RadioPoller? _poller;
    private int _agcSlot;      // AGC a cui si riferisce lo slider del tempo: 1 FAST, 2 MID, 3 SLOW, 0 nessuno

    private CwWindow? _cw;
    private MultimeterWindow? _meter;
    private LogWindow? _log;
    private MenuWindow? _menu;

    private RigctlServer? _rigctl;
    private readonly List<CatBridge> _bridges = new();

    public MainWindow()
    {
        InitializeComponent();
        Ui.Attach(this, Needle.InvalidateVisual);
        _rig = new Ft991Rig(_cat);

        _setTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _setTimer.Tick += SetTimer_Tick;
        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _clockTimer.Tick += (_, _) => UpdateTitle();
        _clockTimer.Start();

        foreach (var band in Ft991.Bands)
        {
            var b = new Button { Content = band.Label, Tag = band, MinWidth = 36 };
            b.Click += Band_Click;
            BandPanel.Children.Add(b);
        }
        CollectControls(this);
        InitDials();
        WidthSlider.ValueChanged += (_, _) => ShowWidth();
        if (_toggles.TryGetValue("NA0", out var nar)) { nar.Checked += (_, _) => ShowWidth(); nar.Unchecked += (_, _) => ShowWidth(); }

        if (_settings.Left is double left && _settings.Top is double top
            && left >= SystemParameters.VirtualScreenLeft && top >= SystemParameters.VirtualScreenTop
            && left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100
            && top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left; Top = top;
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Tabs.SelectedIndex = Math.Clamp(_settings.Tab, 0, Tabs.Items.Count - 1);

        _cat.Traffic += _traffic.Add;
        _cat.ConnectionChanged += c => Dispatcher.InvokeAsync(() => OnConnectionChanged(c));
        _reconnectTimer.Tick += ReconnectTimer_Tick;

        // Log su file: tutto ciò che passa dal TrafficLog (CAT, rigctld, ponti) secondo il livello scelto.
        try
        {
            FileLog.Shared = new TrafficFileWriter(FileLog.Directory, _settings.FileLog);
            _traffic.Added += t => FileLog.Shared?.Write(t);
            FileLog.Shared.Note($"Avvio FT991A-CTRL {AppVersion.Text} · porta {_settings.Port ?? "-"} · {_settings.Baud} · " +
                                $"{(_settings.RtsCts ? "RTS/CTS" : "RTS off")} · poll {_settings.PollMs} ms · " +
                                $"{Environment.OSVersion.VersionString}");
        }
        catch (Exception ex) { ShowStatus(Lang.M("Log su file non disponibile: {0}", ex), true); }

        // Log verboso dei soli errori: contesto, eccezione con stack e ultimi frame CAT per ogni errore.
        try
        {
            FileLog.Errors = new ErrorFileWriter(FileLog.Directory)
            {
                Enabled = _settings.ErrorLog,
                Header = () => $"FT991A-CTRL {AppVersion.Text} · {Environment.OSVersion.VersionString} · .NET {Environment.Version} · " +
                               $"{(Environment.Is64BitProcess ? "64" : "32")} bit\n" +
                               $"Impostazioni: porta {_settings.Port ?? "-"} · {_settings.Baud} baud · {(_settings.RtsCts ? "RTS/CTS" : "RTS off")} · " +
                               $"poll {_settings.PollMs} ms · log CAT {_settings.FileLog} · audio CW {_settings.AudioApi} «{_settings.AudioDevice ?? "-"}»",
                Context = ErrorContext,
                RecentTraffic = () => _traffic.Snapshot().TakeLast(40).Select(TrafficLog.Format),
            };
            _traffic.Added += t => { if (t.Kind == CatTrafficKind.Error) FileLog.Error("CAT", t.Text); };
        }
        catch (Exception ex) { ShowStatus(Lang.M("Log degli errori non disponibile: {0}", ex), true); }

        _efficiency.Completed += r =>
        {
            try { _efficiencyLog.Append(r); }
            catch (Exception ex) { ShowStatus(Lang.M("Storico dell'efficienza non scritto: {0}", ex), true, ex); }
        };
        _efficiency.Low += ShowEfficiencyAlert;
        Needle.TxScaleChanged += v => { _settings.NeedleTx = v; Needle.Update(_state, _efficiency.Percent); };
        ApplyInstrumentSettings();

        UpdatePortInfo();
        UpdateTitle();
        Loaded += async (_, _) =>
        {
            await RestartServicesAsync();
            if (_settings.AutoConnect && _settings.Port is not null)
            {
                _wantConnected = true;
                if (!await ConnectAsync(automatic: true)) StartReconnect(Lang.M("Radio non trovata all'avvio"));
            }
        };
    }

    private void CollectControls(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if (child is Slider { Tag: string st } s && st.Contains('|')) _sliders[st.Split('|')[0]] = s;
            else if (child is ToggleButton { Tag: string tt } t && tt.Contains('|')) _toggles[tt.Split('|')[0]] = t;
            CollectControls(child);
        }
    }

    // ------------------------------------------------------------------ titolo e stato

    private void UpdateTitle()
    {
        var parts = new List<string> { $"FT-991A CTRL {AppVersion.Text}" };
        if (_state?.Power is int pwr) parts.Add($"PWR {pwr} W");
        if (_state?.KeySpeed is int wpm) parts.Add($"{wpm} WPM");
        if (_state?.Split == true) parts.Add("SPLIT");
        parts.Add($"{DateTime.UtcNow:HH:mm} UTC");
        Title = string.Join("  ·  ", parts);
    }

    private void UpdatePortInfo() =>
        Ui.Set(PortInfo, _settings.Port is null
            ? Lang.M("nessuna porta: apri ⚙ Impostazioni")
            : Lang.M("{0} · {1} · {2}", _settings.Port, _settings.Baud, _settings.RtsCts ? "RTS/CTS" : "RTS off"));

    private void UpdateServicesText()
    {
        var parts = Txt.Empty;
        void Add(Txt t) => parts = parts == Txt.Empty ? t : Lang.M("{0}  ·  {1}", parts, t);
        if (_rigctl is { IsRunning: true } r)
            Add(Lang.M("rigctld :{0}{1}", r.Port, r.ClientCount > 0 ? $" ({r.ClientCount})" : ""));
        foreach (var b in _bridges) Add(Lang.M("ponte {0}", b.Name));
        Ui.Set(ServicesText, parts);
    }

    // ------------------------------------------------------------------ servizi: rigctld e ponti com0com

    private async Task RestartServicesAsync()
    {
        await StopServicesAsync();

        if (_settings.RigctlEnabled)
        {
            var server = new RigctlServer(_rig);
            server.Log += m =>
            {
                _traffic.Add(new CatTraffic(DateTime.Now, CatTrafficKind.Info, m));
                if (m.Contains("→ errore", StringComparison.Ordinal) || m.Contains("non gestito", StringComparison.Ordinal))
                    FileLog.Error("rigctld", m);
            };
            server.ClientsChanged += _ => Dispatcher.BeginInvoke(UpdateServicesText);
            try { server.Start(_settings.RigctlPort, _settings.RigctlRemote); _rigctl = server; }
            catch (Exception ex) { ShowStatus(Lang.M("rigctld non avviato sulla porta {0}: {1} (porta già usata?)", _settings.RigctlPort, ex), true, ex); }
        }

        foreach (var b in _settings.Bridges.Where(b => b.Enabled && !string.IsNullOrWhiteSpace(b.Port)))
        {
            var bridge = new CatBridge(_cat, new BridgeSerialPort(b.Port!, _settings.Baud), b.PttLine);
            bridge.Log += m =>
            {
                _traffic.Add(new CatTraffic(DateTime.Now, CatTrafficKind.Info, m));
                // lettura interrotta, scrittura fallita, comando inoltrato con errore
                if (m.Contains("interrotta", StringComparison.Ordinal) || m.Contains("fallita", StringComparison.Ordinal) ||
                    m.Contains(" → ", StringComparison.Ordinal))
                    FileLog.Error("Ponte", m);
            };
            try { bridge.Start(); _bridges.Add(bridge); }
            catch (Exception ex) { ShowStatus(Lang.M("Ponte {0} non avviato: {1} (coppia com0com esistente? porta libera?)", b.Port, ex), true, ex); }
        }
        UpdateServicesText();
    }

    private async Task StopServicesAsync()
    {
        if (_rigctl is not null) { await _rigctl.StopAsync(); _rigctl = null; }
        foreach (var b in _bridges) await b.StopAsync();
        _bridges.Clear();
        UpdateServicesText();
    }

    // ------------------------------------------------------------------ collegamento

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (_reconnectTimer.IsEnabled)
        {
            // «Stop» durante la riconnessione
            StopReconnect();
            _wantConnected = false;
            ShowStatus(Lang.M("Riconnessione annullata."));
            return;
        }
        if (_cat.IsConnected)
        {
            _wantConnected = false;     // disconnessione voluta: niente riconnessione
            ConnectButton.IsEnabled = false;
            await DisconnectAsync();
            ConnectButton.IsEnabled = true;
            return;
        }
        if (await ConnectAsync()) _wantConnected = true;
    }

    /// <summary>Apre la porta e verifica la radio. automatic = tentativo di riconnessione: nessuna finestra, messaggi brevi.</summary>
    private async Task<bool> ConnectAsync(bool automatic = false)
    {
        if (_settings.Port is not string port)
        {
            ShowStatus(Lang.M("Nessuna porta CAT: scegli la Enhanced COM Port in ⚙ Impostazioni."), true);
            if (!automatic) OpenSettings_Click(this, new RoutedEventArgs());
            return false;
        }

        try { _cat.Connect(port, _settings.Baud, _settings.RtsCts); }
        catch (Exception ex)
        {
            if (!automatic) ShowStatus(Lang.M("Impossibile aprire {0}: {1}  (porta occupata da un altro programma?)", port, ex), true, ex);
            else
            {
                FileLog.Shared?.Note($"Riconnessione: {port} non si apre ({ex.Message})");
                FileLog.Error("Riconnessione", $"{port} non si apre: {ex.Message}", ex);
            }
            return false;
        }

        ConnectButton.IsEnabled = false;
        try
        {
            await _cat.SetAsync("AI0;");    // nessuna Auto-Information: lo stato viene letto dal poller
            var id = await _cat.QueryAsync("ID;", TimeSpan.FromMilliseconds(1000));
            ShowStatus(Lang.M("Radio collegata su {0} · risposta {1}", port, id));
        }
        catch (TimeoutException)
        {
            ShowStatus(Lang.M("La radio non risponde a ID;  → verifica: Enhanced COM Port, baud = menu 031, " +
                       "handshake coerente con il menu 033, nessun altro programma sulla porta."), true);
        }
        catch (Exception ex)
        {
            ShowStatus(Lang.M("Errore iniziale CAT: {0}", ex), true, ex);
        }
        finally
        {
            ConnectButton.IsEnabled = true;
        }

        if (!_cat.IsConnected) return false;
        StartPolling();
        return true;
    }

    // ------------------------------------------------------------------ riconnessione automatica

    private void StartReconnect(Txt reason)
    {
        if (!_settings.AutoReconnect || !_wantConnected || _closing || _reconnectTimer.IsEnabled) return;
        _reconnectAttempts = 0;
        FileLog.Shared?.Note($"{reason.It}: riconnessione automatica ogni 3 s");
        ShowStatus(Lang.M("{0}: riprovo ogni 3 s (premi Stop per annullare).", reason), true);
        Ui.Set(ConnectButton, Lang.M("Stop"));
        _reconnectTimer.Start();
    }

    private void StopReconnect()
    {
        _reconnectTimer.Stop();
        if (!_cat.IsConnected) Ui.Set(ConnectButton, Lang.M("Connetti"));
    }

    private async void ReconnectTimer_Tick(object? sender, EventArgs e)
    {
        _reconnectTimer.Stop();
        if (!_wantConnected || _closing || _cat.IsConnected) { StopReconnect(); return; }
        _reconnectAttempts++;

        // La porta del CP210x sparisce quando la radio si spegne o il cavo si stacca: si aspetta che ricompaia.
        var port = _settings.Port;
        if (port is null || !System.IO.Ports.SerialPort.GetPortNames().Contains(port, StringComparer.OrdinalIgnoreCase))
        {
            ShowStatus(Lang.M("In attesa di {0} (radio spenta o cavo staccato?) · tentativo {1}", port ?? (object)Lang.M("una porta"), _reconnectAttempts), true);
            _reconnectTimer.Start();
            return;
        }

        ShowStatus(Lang.M("Riconnessione a {0} · tentativo {1}…", port, _reconnectAttempts));
        if (await ConnectAsync(automatic: true))
        {
            FileLog.Shared?.Note($"Riconnesso a {port} dopo {_reconnectAttempts} tentativi");
            StopReconnect();
            return;
        }
        if (_wantConnected && !_closing) _reconnectTimer.Start();
        else StopReconnect();
    }

    private void StartPolling()
    {
        _pollCts?.Cancel();
        var cts = new CancellationTokenSource();
        _pollCts = cts;
        var poller = new RadioPoller(_cat) { Interval = TimeSpan.FromMilliseconds(_settings.PollMs) };
        _poller = poller;
        poller.StateUpdated += s => Dispatcher.InvokeAsync(() => { if (!cts.IsCancellationRequested) Apply(s); });
        _ = Task.Run(() => poller.RunAsync(cts.Token));
    }

    private async Task DisconnectAsync()
    {
        _pollCts?.Cancel();
        _pollCts = null;
        if (_cat.IsConnected && (_state?.Tx == true || _state?.Mox == true))
        {
            try { await _cat.SetAsync("TX0;").WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
        }
        await _cat.DisconnectAsync();
    }

    private void OnConnectionChanged(bool connected)
    {
        RadioPanel.IsEnabled = connected;
        Ui.Set(ConnectButton, connected ? Lang.M("Disconnetti") : Lang.M("Connetti"));
        Ui.Set(CatStatus, connected ? Lang.M("● CAT {0}", _cat.PortName) : Lang.M("● DISCONNESSO"));
        CatStatus.Foreground = connected ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("WarnBrush");
        if (!connected)
        {
            _pollCts?.Cancel();
            _pollCts = null;
            _state = null;
            CancelDials();
            ShowBandAndMode(null, null);
            WidthText.Text = "—";
            _cw?.UpdateRadio(null, false);
            _meter?.Update(null);
            TxBadge.Visibility = TxBBadge.Visibility = SwrAlarm.Visibility = Visibility.Collapsed;
            DcText.Text = "—";
            _efficiency.Reset();
            ShowEfficiency(false);
            Needle.Update(null);
            NeedleS.Text = NeedlePo.Text = NeedleSwr.Text = NeedleAlc.Text = "—";
            SetAgcSlot(0, null);
            PttButton.ClearValue(BackgroundProperty);
            UpdateTitle();
            if (!_statusIsError) ShowStatus(Lang.M("CAT disconnesso."));
            StartReconnect(Lang.M("Collegamento perso"));   // solo se non è stato l'utente a disconnettere
        }
    }

    // ------------------------------------------------------------------ aggiornamento display

    private bool Recently(string key, int ms = 1500) =>
        _userTouched.TryGetValue(key, out var t) && (DateTime.UtcNow - t).TotalMilliseconds < ms;

    private static Dictionary<string, int?> Values(RadioState s) => new()
    {
        ["AG0"] = s.AfGain, ["RG0"] = s.RfGain, ["SQ0"] = s.Squelch, ["MG"] = s.MicGain, ["PC"] = s.Power,
        ["NB0"] = B(s.Nb), ["NR0"] = B(s.Nr), ["RA0"] = B(s.Att), ["NA0"] = B(s.Nar),
        ["SH0"] = s.Width, ["IS0"] = s.Shift, ["NL0"] = s.NbLevel, ["RL0"] = s.DnrLevel,
        ["BC0"] = B(s.Dnf), ["BP00"] = B(s.Notch), ["BP01"] = s.NotchFreq,
        ["CO00"] = B(s.Contour), ["CO01"] = s.ContourFreq, ["CO02"] = B(s.Apf),
        ["ML0"] = B(s.Monitor), ["ML1"] = s.MonitorLevel, ["PR0"] = B(s.Proc), ["PR1"] = B(s.MicEq), ["PL"] = s.ProcLevel,
        ["VX"] = B(s.Vox), ["VG"] = s.VoxGain, ["VD"] = s.VoxDelay, ["MX"] = B(s.Mox), ["BI"] = B(s.BkIn),
        ["KR"] = B(s.Keyer), ["KS"] = s.KeySpeed, ["AC"] = s.Tuner, ["RT"] = B(s.Rit), ["XT"] = B(s.Xit),
    };

    private static int? B(bool? b) => b is bool v ? (v ? 1 : 0) : null;

    private void Apply(RadioState s)
    {
        _state = s;
        _cw?.UpdateRadio(s, _cat.IsConnected);
        _updating = true;
        try
        {
            if (!_dialA.Wheel.Active && !Recently("FA", 800))
            {
                _shownVfoA = s.VfoA;
                VfoAText.Text = Ft991.FormatHz(s.VfoA);
            }
            if (!_dialB.Wheel.Active && !Recently("FB", 800))
            {
                _shownVfoB = s.VfoB;
                VfoBText.Text = Ft991.FormatHz(s.VfoB);
            }
            ModeText.Text = Ft991.ModeName(s.Mode);
            BandText.Text = Ft991.BandName(s.VfoA);
            ShowBandAndMode(s.VfoA, s.Mode);
            WidthSlider.Maximum = Ft991.MaxWidthIndex(s.Mode);   // qui _updating è vero: niente comandi alla radio
            WidthSlider.IsEnabled = !Ft991.HasFixedWidth(s.Mode);

            var split = s.Split == true;
            if (!Recently("FT")) SplitToggle.IsChecked = split;
            TxBadge.Visibility = s.Tx && !split ? Visibility.Visible : Visibility.Collapsed;
            TxBBadge.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
            TxBBadge.Opacity = s.Tx ? 1.0 : 0.45;
            if (s.Tx) PttButton.Background = (Brush)FindResource("TxBrush");
            else PttButton.ClearValue(BackgroundProperty);

            SBar.Value = s.Tx ? 0 : s.SMeter ?? 0;
            SText.Text = s.Tx ? "—" : Ft991.SMeterLabel(s.SMeter);
            var watts = s.Tx && s.PoRaw is int po ? Math.Clamp(Ft991.PowerWatts(po), 0, 100) : 0;
            PoBar.Value = watts;
            PoText.Text = s.Tx && s.PoRaw is not null ? $"{watts:0} W" : "—";
            SwrBar.Value = s.Tx ? s.SwrRaw ?? 0 : 0;
            SwrText.Text = s.Tx && s.SwrRaw is int swr ? Ft991.SwrLabel(swr) : "—";
            if (s.Tx && s.SwrRaw is int swrRaw) Ui.Tip(SwrText, Lang.M("RM6 grezzo {0}", swrRaw)); else SwrText.ToolTip = null;
            AlcBar.Value = s.AlcRaw ?? 0;
            AlcText.Text = s.Tx && s.AlcRaw is int alc ? alc.ToString(CultureInfo.InvariantCulture) : "—";
            DcText.Text = Ft991.DcLabel(s.VddRaw, s.Tx ? s.IdRaw : null);
            _efficiency.Update(s, DateTime.UtcNow);
            ShowEfficiency(s.Tx);
            if (_settings.NeedlePanel)
            {
                Needle.Update(s, _efficiency.Percent);
                NeedleS.Text = SText.Text; NeedlePo.Text = PoText.Text; NeedleSwr.Text = SwrText.Text; NeedleAlc.Text = AlcText.Text;
            }
            _meter?.Update(s);      // dopo il calcolo dell'efficienza
            // Allarme indicativo: RM6 grezzo ≥ 100 ≈ ROS 2,2:1 con la tabella Hamlib (da verificare).
            SwrAlarm.Visibility = s.Tx && s.SwrRaw >= 100 ? Visibility.Visible : Visibility.Collapsed;

            foreach (var (key, value) in Values(s))
            {
                if (value is not int v || Recently(key)) continue;
                if (_sliders.TryGetValue(key, out var slider)) slider.Value = Math.Clamp(v, slider.Minimum, slider.Maximum);
                if (_toggles.TryGetValue(key, out var toggle)) toggle.IsChecked = v != 0;
            }
            ShowWidth();
            if (!Recently("PA0") && s.Preamp is int pa && pa is >= 0 and <= 2) PreampCombo.SelectedIndex = pa;
            if (!Recently("GT0") && s.Agc is int agc) AgcCombo.SelectedIndex = Math.Clamp(agc, 0, 4);
            // il tempo si mostra appena la radio risponde per l'AGC scelto, mai quello dell'AGC precedente
            if (!Recently("AGCT") && (s.AgcDelaySlot == AgcCombo.SelectedIndex || !Recently("GT0"))) SetAgcSlot(s.AgcDelaySlot, s.AgcDelay);
            if (s.ClarOffset is int clar) ClarText.Text = clar.ToString("+0;-0;0", CultureInfo.InvariantCulture);

            UpdateTitle();

            if (s.NoReply != _noReply)
            {
                _noReply = s.NoReply;
                if (_noReply)
                    FileLog.Error("CAT", $"La radio non risponde a FA; su {_settings.Port}: radio spenta, cavo, menu 031/033 o velocità? Riprovo ogni 2 s");
                else
                    FileLog.Shared?.Note("La radio risponde di nuovo");
            }
            var problems = s.Timeouts + s.Errors;
            if (s.NoReply)
            {
                Ui.Set(StatusText, Lang.M("La radio non risponde su {0} (spenta? velocità o menu 033 CAT RTS?): riprovo ogni 2 s", _settings.Port));
                _statusIsError = false;
                StatusText.Foreground = (Brush)FindResource("WarnBrush");
            }
            else if (problems > 0 && !_statusIsError)
                ShowStatus(Lang.M("Ciclo {0:0} ms · timeout {1} · errori {2}  (dettagli in LOG / TEST)", s.CycleMs, s.Timeouts, s.Errors));
        }
        finally
        {
            _updating = false;
        }
    }

    /// <summary>Stato del programma e della radio per il log degli errori. Chiamato da qualunque thread: non tocca i controlli.</summary>
    private string ErrorContext()
    {
        var parts = new List<string>
        {
            $"porta {_settings.Port ?? "-"} {_settings.Baud} {(_settings.RtsCts ? "RTS/CTS" : "RTS off")}",
            _cat.IsConnected ? "CAT collegato" : "CAT scollegato",
        };
        if (_wantConnected && !_cat.IsConnected) parts.Add($"riconnessione (tentativo {_reconnectAttempts})");
        if (_state is { } s)
        {
            if (s.VfoA is long a) parts.Add($"VFO A {a / 1000.0:0.000} kHz");
            if (s.VfoB is long b) parts.Add($"VFO B {b / 1000.0:0.000} kHz");
            parts.Add("modo " + Ft991.ModeName(s.Mode));
            parts.Add(s.Tx ? "TX" : "RX");
            if (s.NoReply) parts.Add("radio muta");
            if (s.Split == true) parts.Add("SPLIT");
            parts.Add($"ciclo {s.CycleMs:0} ms · timeout {s.Timeouts} · errori {s.Errors}");
        }
        parts.Add($"rigctld {(_rigctl is null ? "spento" : "attivo")} · ponti {_bridges.Count}");
        parts.Add(_cw is null ? "finestra CW chiusa" : "finestra CW aperta");
        return string.Join(" · ", parts);
    }

    /// <summary>Riga di stato nella lingua scelta; nei log su file il testo resta in italiano.</summary>
    private void ShowStatus(Txt text, bool error = false, Exception? ex = null)
    {
        _statusIsError = error;
        Ui.Set(StatusText, error ? Lang.M("Errore: {0}", text) : text);
        if (error)
        {
            FileLog.Shared?.Note("Errore: " + text.It);
            FileLog.Error("Programma", text.It, ex);
        }
        StatusText.Foreground = error ? (Brush)FindResource("WarnBrush") : (Brush)FindResource("DimBrush");
    }

    // ------------------------------------------------------------------ comandi

    private async void Send(string command)
    {
        if (!_cat.IsConnected) return;
        try { await _cat.SetAsync(command); }
        catch (Exception ex) { ShowStatus(Lang.E(ex), true, ex); }
    }

    /// <summary>Raggruppa le impostazioni rapide (slider) e invia solo l'ultimo valore.</summary>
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

    /// <summary>"AG0|3" + 80 → "AG0080;"; "IS0|±4" + -250 → "IS0-0250;".</summary>
    private static string Format(string tag, int value)
    {
        var parts = tag.Split('|');
        var prefix = parts[0];
        var spec = parts.Length > 1 ? parts[1] : "3";
        if (spec.StartsWith('±'))
        {
            var width = int.Parse(spec[1..], CultureInfo.InvariantCulture);
            return $"{prefix}{(value < 0 ? '-' : '+')}{Math.Abs(value).ToString("D" + width, CultureInfo.InvariantCulture)};";
        }
        return $"{prefix}{value.ToString("D" + int.Parse(spec, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)};";
    }

    private void Level_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating || !IsLoaded || !_cat.IsConnected) return;
        var slider = (Slider)sender;
        var tag = (string)slider.Tag;
        QueueSet(tag.Split('|')[0], Format(tag, (int)Math.Round(slider.Value)));
    }

    /// <summary>Larghezza del filtro in Hz (tabella SH del manuale) per il modo, il NAR e la posizione della barra.</summary>
    private void ShowWidth()
    {
        var narrow = _toggles.TryGetValue("NA0", out var t) && t.IsChecked == true;
        int? index = _state?.Width is null ? null : (int)Math.Round(WidthSlider.Value);
        WidthText.Text = Ft991.FilterWidthHz(_state?.Mode, narrow, index) is int hz ? $"{hz} Hz" : "—";
    }

    private void ResetSlider_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is Slider s) s.Value = 0;
    }

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        var t = (ToggleButton)sender;
        var tag = (string)t.Tag;
        _userTouched[tag.Split('|')[0]] = DateTime.UtcNow;
        Send(Format(tag, t.IsChecked == true ? 1 : 0));
    }

    private void Preamp_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || !IsLoaded || PreampCombo.SelectedIndex < 0) return;
        _userTouched["PA0"] = DateTime.UtcNow;
        Send($"PA0{PreampCombo.SelectedIndex};");
    }

    private void Agc_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || !IsLoaded || AgcCombo.SelectedIndex < 0) return;
        _userTouched["GT0"] = DateTime.UtcNow;
        SetAgcSlot(0, null);        // il tempo del nuovo AGC si legge dalla radio
        Send($"GT0{AgcCombo.SelectedIndex};");
        _poller?.RequestAgc();
    }

    // ------------------------------------------------------------------ tempo di intervento dell'AGC (EX001-003)

    /// <summary>Mostra il tempo dell'AGC in uso; senza un valore letto dalla radio lo slider resta spento.</summary>
    private void SetAgcSlot(int slot, int? ms)
    {
        var known = slot is >= 1 and <= 3 && ms is not null;
        _agcSlot = known ? slot : 0;
        AgcTimeSlider.IsEnabled = known;
        AgcTimeLabel.Text = known ? slot switch { 1 => "FAST", 2 => "MID", _ => "SLOW" } : "t";
        Ui.Tip(AgcTimeSlider, known
            ? Lang.M("Tempo di intervento dell'AGC {0} (menu {1:D3}): da 20 a 4000 ms. Resta memorizzato nella radio.", AgcTimeLabel.Text, slot)
            : Lang.M("Tempo di intervento: attivo con AGC FAST, MID o SLOW (con AGC OFF non c'è)"));
        var was = _updating;
        _updating = true;
        if (known) AgcTimeSlider.Value = Math.Clamp(ms!.Value, Ft991.AgcDelayMin, Ft991.AgcDelayMax);
        _updating = was;
        AgcTimeText.Text = known ? $"{ms} ms" : AgcCombo.SelectedIndex == 0 ? "OFF" : "—";
    }

    private void AgcTime_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating || !IsLoaded || !_cat.IsConnected || _agcSlot == 0) return;
        var ms = (int)Math.Round(e.NewValue);
        AgcTimeText.Text = $"{ms} ms";
        QueueSet("AGCT", Ft991.SetAgcDelay(_agcSlot, ms));
    }

    // ------------------------------------------------------------------ strumento a lancetta ed efficienza del finale

    private void ApplyInstrumentSettings()
    {
        _efficiency.CircuitAmps = _settings.CircuitAmps;
        _efficiency.IdqAmps = _settings.IdqAmps;
        _efficiency.AlarmMinWatts = _settings.EfficiencyMinWatts;
        Needle.TxScale = _settings.NeedleTx;
        NeedlePanel.Visibility = _settings.NeedlePanel ? Visibility.Visible : Visibility.Collapsed;
        BarsPanel.Visibility = _settings.NeedlePanel ? Visibility.Collapsed : Visibility.Visible;
        if (_settings.NeedlePanel) Needle.Update(_state, _efficiency.Percent);
        _meter?.Update(_state);
    }

    /// <summary>In trasmissione la misura in corso, in ricezione quella dell'ultima trasmissione (attenuata).</summary>
    private void ShowEfficiency(bool tx)
    {
        if (_efficiency.Percent is double p)
        {
            EffText.Text = $"{p:0}%";
            EffText.Foreground = EfficiencyColor.For(p);
            EffText.Opacity = tx ? 1 : 0.7;
        }
        else
        {
            EffText.Text = "—";
            EffText.Foreground = (Brush)FindResource("DimBrush");
            EffText.Opacity = 1;
        }
        var lines = Lang.M("Potenza RF divisa per la potenza assorbita dal solo finale:\nP RF ÷ (VDD × ID).\n" +
                    "Verde oltre 55%, giallo 45–55%, rosso sotto 45%. Clic: storico.");
        if (_efficiency.RxWatts is double rx) lines = Lang.M("{0}\nRicezione: {1:0.0} W", lines, rx);
        if (_efficiency.FinalWatts is double f) lines = Lang.M("{0} · finale: {1:0} W", lines, f);
        Ui.Tip(EffText, lines);
    }

    private void ShowEfficiencyAlert(double percent, double watts)
    {
        FileLog.Shared?.Note($"Efficienza del finale {percent:0}% con {watts:0} W");
        if (!_settings.EfficiencyAlarm || _efficiencyMuted || _efficiencyAlert is not null || _closing) return;
        var w = new EfficiencyAlert(percent, watts) { Owner = this };
        _efficiencyAlert = w;
        w.Closed += async (_, _) =>
        {
            _efficiencyAlert = null;
            _efficiencyMuted |= w.Mute;
            if (w.HistoryRequested) await OpenSettingsAsync(this, history: true);
        };
        w.Show();
    }

    private async void Efficiency_Click(object sender, MouseButtonEventArgs e) => await OpenSettingsAsync(this, history: true);

    private void Band_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not Ft991.Band band) return;
        CancelDials();
        if (band.BsCode is not null) Send($"BS{band.BsCode};");
        else SetVfo('A', band.DefaultHz);
    }

    private void Mode_Click(object sender, RoutedEventArgs e) => Send($"MD0{(string)((Button)sender).Tag};");
    private void AtoB_Click(object sender, RoutedEventArgs e) { CancelDials(); Send("AB;"); }
    private void BtoA_Click(object sender, RoutedEventArgs e) { CancelDials(); Send("BA;"); }
    private void Swap_Click(object sender, RoutedEventArgs e) { CancelDials(); Send("SV;"); }
    private void Ptt_Click(object sender, RoutedEventArgs e) => Send(_state?.Tx == true ? "TX0;" : "TX1;");
    private void Tune_Click(object sender, RoutedEventArgs e) => Send("AC002;");
    private void ZeroIn_Click(object sender, RoutedEventArgs e) => Send("ZI;");
    private void Raw_Click(object sender, RoutedEventArgs e) => Send((string)((Button)sender).Tag);
    private void Message_Click(object sender, RoutedEventArgs e) => Send($"PB0{(string)((Button)sender).Tag};");
    private void FilterReset_Click(object sender, RoutedEventArgs e) { _updating = true; ShiftSlider.Value = 0; _updating = false; Send("IS0+0000;"); }
    private void ClarClear_Click(object sender, RoutedEventArgs e) { ClarText.Text = "0"; Send("RC;"); }

    private void Clar_Click(object sender, RoutedEventArgs e)
    {
        var step = int.Parse((string)((Button)sender).Tag, CultureInfo.InvariantCulture);
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) step *= 10;
        if (int.TryParse(ClarText.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var cur))
            ClarText.Text = Math.Clamp(cur + step, -9999, 9999).ToString("+0;-0;0", CultureInfo.InvariantCulture);
        Send($"{(step > 0 ? "RU" : "RD")}{Math.Abs(step):D4};");
    }

    // ------------------------------------------------------------------ SPLIT

    private void Split_Click(object sender, RoutedEventArgs e)
    {
        _userTouched["FT"] = DateTime.UtcNow;
        Send(SplitToggle.IsChecked == true ? Ft991.SplitOn : Ft991.SplitOff);
    }

    /// <summary>UP 1 / UP 5: trasmissione su VFO A + offset, ascolto invariato su VFO A.</summary>
    private void SplitUp_Click(object sender, RoutedEventArgs e)
    {
        if ((_shownVfoA ?? _state?.VfoA) is not long a) return;
        var offset = long.Parse((string)((Button)sender).Tag, CultureInfo.InvariantCulture);
        SetVfo('B', a + offset);
        _userTouched["FT"] = DateTime.UtcNow;
        SplitToggle.IsChecked = true;
        Send(Ft991.SplitOn);
    }

    // ------------------------------------------------------------------ sintonia

    private void SetVfo(char vfo, long hz)
    {
        if (!Ft991.IsValidFrequency(hz)) { ShowStatus(Lang.M("Frequenza fuori gamma: {0} Hz", hz), true); return; }
        var key = "F" + vfo;
        if (vfo == 'A') { _shownVfoA = hz; VfoAText.Text = Ft991.FormatHz(hz); }
        else { _shownVfoB = hz; VfoBText.Text = Ft991.FormatHz(hz); }
        _userTouched[key] = DateTime.UtcNow;
        var cmd = Ft991.SetFrequency(vfo, hz);
        (vfo == 'A' ? _dialA : _dialB).Wheel.Cancel();   // vale l'ultima scelta, non la rotella di prima
        Send(cmd);
    }

    private void FreqEntry_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var text = FreqEntry.Text.Trim().Replace(',', '.');
        if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var khz))
        {
            var vfo = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 'B' : 'A';
            SetVfo(vfo, (long)Math.Round(khz * 1000m));
            FreqEntry.Clear();
        }
        else ShowStatus(Lang.M("Frequenza non valida: scrivi i kHz, es. 7074 o 144300.5"), true);
    }

    // ------------------------------------------------------------------ finestre

    /// <summary>Pulsanti GitHub e Ko-fi: aprono nel browser l'indirizzo scritto nel Tag.</summary>
    private void OpenLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string url }) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    private async void OpenSettings_Click(object sender, RoutedEventArgs e) => await OpenSettingsAsync(this);

    private async Task OpenSettingsAsync(Window owner, bool history = false)
    {
        var w = new SettingsWindow(_settings, _cat.IsConnected, _efficiencyLog, history) { Owner = owner };
        if (w.ShowDialog() != true) return;
        if (FileLog.Shared is { } log) log.Level = _settings.FileLog;
        if (FileLog.Errors is { } errors) errors.Enabled = _settings.ErrorLog;
        if (!_settings.AutoReconnect && _reconnectTimer.IsEnabled) { StopReconnect(); ShowStatus(Lang.M("Riconnessione automatica disattivata.")); }
        ApplyInstrumentSettings();
        UpdatePortInfo();
        await RestartServicesAsync();
        if (_cat.IsConnected) StartPolling();   // nuovo intervallo di lettura
        _cw?.ApplyAudioSettings();
    }

    private void OpenCw_Click(object sender, RoutedEventArgs e)
    {
        if (_cw is null)
        {
            _cw = new CwWindow(_settings, SetVfoAFromCwAsync);   // finestra indipendente: non ha Owner, può stare su un altro monitor
            _cw.Closed += (_, _) => _cw = null;
            _cw.OpenSettingsRequested += async () => { if (_cw is { } cw) await OpenSettingsAsync(cw); };
            _cw.UpdateRadio(_state, _cat.IsConnected);
            _cw.Show();
        }
        else { _cw.WindowState = WindowState.Normal; _cw.Activate(); }
    }

    private void OpenMeter_Click(object sender, RoutedEventArgs e)
    {
        if (_meter is null)
        {
            _meter = new MultimeterWindow(_settings, _efficiency);   // indipendente come la finestra CW
            _meter.Closed += (_, _) => _meter = null;
            _meter.Update(_state);
            _meter.Show();
        }
        else { _meter.WindowState = WindowState.Normal; _meter.Activate(); }
    }

    /// <summary>QSY dalla finestra CW (clic sulla cascata): passa dalla coda CAT come ogni altro comando.</summary>
    private async Task<bool> SetVfoAFromCwAsync(long hz)
    {
        if (!_cat.IsConnected) return false;
        _dialA.Wheel.Cancel();
        try { await _cat.SetAsync(Ft991.SetFrequency('A', hz)); return true; }
        catch (Exception ex) { ShowStatus(Lang.M("QSY dalla finestra CW: {0}", ex), true, ex); return false; }
    }

    private void OpenMenu_Click(object sender, RoutedEventArgs e)
    {
        if (_menu is null)
        {
            _menu = new MenuWindow(_cat) { Owner = this };
            _menu.Closed += (_, _) => _menu = null;
            _menu.Show();
        }
        else { _menu.WindowState = WindowState.Normal; _menu.Activate(); }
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

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source == Tabs) _settings.Tab = Tabs.SelectedIndex;
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_closeReady) { base.OnClosing(e); return; }
        e.Cancel = true;
        if (_closing) return;   // chiusura già in corso
        _closing = true;
        _wantConnected = false;
        _reconnectTimer.Stop();
        FileLog.Shared?.Note("Chiusura del programma");
        _settings.Left = Left; _settings.Top = Top;
        _settings.Save();
        try { await StopServicesAsync(); } catch { }
        try { await DisconnectAsync(); } catch { }
        _closeReady = true;
        _cw?.Close();
        _meter?.Close();
        Close();
    }
}
