using System.Globalization;
using System.IO.Ports;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FT991A.Ctrl.Cat;
using FT991A.Ctrl.Cw;
using System.Windows.Threading;

namespace FT991A.Ctrl;

/// <summary>Impostazioni: radio, audio del decoder CW, server rigctld, ponti com0com. Con OK modifica l'oggetto AppSettings ricevuto.</summary>
public partial class SettingsWindow : Window
{
    private static readonly (BridgePttLine Line, string Text)[] PttChoices =
    {
        (BridgePttLine.None, "nessuno (solo PTT via CAT)"),
        (BridgePttLine.Rts, "RTS del programma"),
        (BridgePttLine.Dtr, "DTR del programma"),
    };

    private readonly AppSettings _settings;
    private readonly EfficiencyLog _log;

    public SettingsWindow(AppSettings settings, bool radioConnected, EfficiencyLog log, bool history = false)
    {
        InitializeComponent();
        _settings = settings;
        _log = log;
        NeedleBox.IsChecked = settings.Needle;
        EffAlarmBox.IsChecked = settings.EfficiencyAlarm;
        EffMinBox.Text = settings.EfficiencyMinWatts.ToString("0", CultureInfo.InvariantCulture);
        RxAmpsBox.Text = settings.RxAmps.ToString("0.##", CultureInfo.GetCultureInfo("it-IT"));
        LoadEfficiency();
        if (history) Pages.SelectedItem = EfficiencyPage;

        foreach (var baud in new[] { 4800, 9600, 19200, 38400 }) BaudCombo.Items.Add(baud);
        BaudCombo.SelectedItem = settings.Baud;
        if (BaudCombo.SelectedIndex < 0) BaudCombo.SelectedItem = 38400;
        RtsCombo.SelectedIndex = settings.RtsCts ? 1 : 0;
        PollBox.Text = settings.PollMs.ToString(CultureInfo.InvariantCulture);
        AutoConnectBox.IsChecked = settings.AutoConnect;
        AutoReconnectBox.IsChecked = settings.AutoReconnect;
        FileLogCombo.SelectedIndex = (int)settings.FileLog;
        ErrorLogBox.IsChecked = settings.ErrorLog;
        RefreshPorts();

        // con la radio collegata porta, velocità e handshake non si cambiano
        PortCombo.IsEnabled = BaudCombo.IsEnabled = RtsCombo.IsEnabled = !radioConnected;
        if (radioConnected) PortCombo.ToolTip = "Disconnetti la radio per cambiare porta, velocità o handshake";

        RigctlBox.IsChecked = settings.RigctlEnabled;
        RigctlPortBox.Text = settings.RigctlPort.ToString(CultureInfo.InvariantCulture);
        RigctlRemoteBox.IsChecked = settings.RigctlRemote;

        _audioLoading = true;
        AudioApiCombo.SelectedIndex = (int)settings.AudioApi;
        _audioLoading = false;
        LoadAudioDevices(settings.AudioDevice);
        Closed += (_, _) => StopAudioTest();

        Load(Bridge1Box, Bridge1Port, Bridge1Ptt, settings.Bridges[0]);
        Load(Bridge2Box, Bridge2Port, Bridge2Ptt, settings.Bridges[1]);
    }

    private static void Load(CheckBox box, ComboBox port, ComboBox ptt, BridgeSettings b)
    {
        box.IsChecked = b.Enabled;
        port.ItemsSource = PortNames();
        port.Text = b.Port ?? "";
        foreach (var (_, text) in PttChoices) ptt.Items.Add(text);
        ptt.SelectedIndex = Array.FindIndex(PttChoices, c => c.Line == b.PttLine);
    }

    private static string[] PortNames() => SerialPort.GetPortNames().Distinct()
        .OrderBy(p => p.Length).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();

    private void RefreshPorts()
    {
        var ports = PortNames();
        PortCombo.ItemsSource = ports;
        if (_settings.Port is not null && ports.Contains(_settings.Port)) PortCombo.SelectedItem = _settings.Port;
        else if (ports.Length > 0) PortCombo.SelectedIndex = 0;
    }

    private void RefreshPorts_Click(object sender, RoutedEventArgs e)
    {
        RefreshPorts();
        Bridge1Port.ItemsSource = Bridge2Port.ItemsSource = PortNames();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(PollBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var poll) || poll is < 50 or > 2000)
        { ErrorText.Text = "Lettura stato: da 50 a 2000 ms"; return; }
        if (!int.TryParse(RigctlPortBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var rport) || rport is < 1024 or > 65535)
        { ErrorText.Text = "Porta rigctld: da 1024 a 65535"; return; }

        if (!int.TryParse(EffMinBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var effMin) || effMin is < 5 or > 100)
        { ErrorText.Text = "Avviso di efficienza: da 5 a 100 W"; return; }
        if (!double.TryParse(RxAmpsBox.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rxAmps) || rxAmps > 5)
        { ErrorText.Text = "Corrente in ricezione: da 0 a 5 A"; return; }

        var b1 = Bridge1Port.Text.Trim().ToUpperInvariant();
        var b2 = Bridge2Port.Text.Trim().ToUpperInvariant();
        var radioPort = PortCombo.SelectedItem as string ?? _settings.Port;
        bool on1 = Bridge1Box.IsChecked == true, on2 = Bridge2Box.IsChecked == true;
        if ((on1 && b1.Length == 0) || (on2 && b2.Length == 0)) { ErrorText.Text = "Scegli la porta del ponte attivo"; return; }
        if (on1 && on2 && b1 == b2) { ErrorText.Text = "I due ponti devono usare porte diverse"; return; }
        if ((on1 && b1 == radioPort) || (on2 && b2 == radioPort)) { ErrorText.Text = "Un ponte non può usare la porta della radio"; return; }

        _settings.Needle = NeedleBox.IsChecked == true;
        _settings.EfficiencyAlarm = EffAlarmBox.IsChecked == true;
        _settings.EfficiencyMinWatts = effMin;
        _settings.RxAmps = rxAmps;
        _settings.Port = radioPort;
        _settings.Baud = BaudCombo.SelectedItem is int baud ? baud : 38400;
        _settings.RtsCts = RtsCombo.SelectedIndex == 1;
        _settings.PollMs = poll;
        _settings.AutoConnect = AutoConnectBox.IsChecked == true;
        _settings.AutoReconnect = AutoReconnectBox.IsChecked == true;
        _settings.FileLog = (FileLogLevel)Math.Max(0, FileLogCombo.SelectedIndex);
        _settings.ErrorLog = ErrorLogBox.IsChecked == true;
        _settings.RigctlEnabled = RigctlBox.IsChecked == true;
        _settings.RigctlPort = rport;
        _settings.RigctlRemote = RigctlRemoteBox.IsChecked == true;
        _settings.AudioApi = (AudioApi)Math.Max(0, AudioApiCombo.SelectedIndex);
        _settings.AudioDevice = (AudioDeviceCombo.SelectedItem as AudioDevice)?.Name ?? _settings.AudioDevice;
        Store(_settings.Bridges[0], on1, b1, Bridge1Ptt);
        Store(_settings.Bridges[1], on2, b2, Bridge2Ptt);
        _settings.Save();
        DialogResult = true;
    }

    // ---- Efficienza del finale -------------------------------------------------------------------------

    /// <summary>Riga della tabella dello storico.</summary>
    public sealed record EfficiencyRow(EfficiencyRecord Record)
    {
        public string When => Record.Utc.ToString("dd/MM/yy HH:mm:ss", CultureInfo.InvariantCulture);
        public string Band => Ft991.BandName(Record.Hz);
        public string Mode => Ft991.ModeName(Record.Mode);
        public string Rf => $"{Record.RfWatts:0}";
        public string Final => $"{Record.FinalWatts:0}";
        public string Volts => $"{Record.Volts:0.0}";
        public string Amps => $"{Record.Amps:0.0}";
        public string Swr => Record.Swr is double s ? $"{s:0.0}" : "—";
        public string Eff => $"{Record.Percent:0}%";
        public Brush Color => EfficiencyColor.For(Record.Percent);
    }

    private void LoadEfficiency()
    {
        try
        {
            var data = _log.Load();
            EffPlot.Show(data);
            EffGrid.ItemsSource = data.Reverse().Select(r => new EfficiencyRow(r)).ToList();
            EffFileButton.IsEnabled = data.Count > 0;
            if (data.Count == 0) { EffSummary.Text = "Nessuna trasmissione misurata finora."; return; }
            var month = data.Where(r => r.Utc > DateTime.UtcNow.AddDays(-30)).ToList();
            EffSummary.Text = $"{data.Count} trasmissioni · media {data.Average(r => r.Percent):0}%" +
                (month.Count > 0 ? $" · ultimi 30 giorni {month.Average(r => r.Percent):0}%" : "") +
                $" · minima {data.Min(r => r.Percent):0}%";
        }
        catch (Exception ex) { EffSummary.Text = "Storico non leggibile: " + ex.Message; }
    }

    private void EffFile_Click(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_log.FilePath) { UseShellExecute = true }); }
        catch (Exception ex) { ErrorText.Text = ex.Message; }
    }

    private void EffClear_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Cancellare tutto lo storico dell'efficienza? Non si può recuperare.", Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try { _log.Clear(); } catch (Exception ex) { ErrorText.Text = ex.Message; }
        LoadEfficiency();
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        System.IO.Directory.CreateDirectory(FileLog.Directory);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(FileLog.Directory) { UseShellExecute = true });
    }

    private static void Store(BridgeSettings b, bool enabled, string port, ComboBox ptt)
    {
        b.Enabled = enabled;
        b.Port = port.Length > 0 ? port : null;
        b.PttLine = ptt.SelectedIndex >= 0 ? PttChoices[ptt.SelectedIndex].Line : BridgePttLine.None;
    }

    // ---- Audio ----------------------------------------------------------------------------------------
    private bool _audioLoading;
    private AudioInput? _test;
    private DispatcherTimer? _testTimer;
    private DateTime _testEnd;
    private double _testPeak = -120;

    private AudioApi SelectedApi => (AudioApi)Math.Max(0, AudioApiCombo.SelectedIndex);

    /// <summary>Elenca le schede del driver scelto e seleziona quella salvata, altrimenti la «USB Audio CODEC».</summary>
    private void LoadAudioDevices(string? wanted)
    {
        AudioDeviceCombo.ItemsSource = null;
        try
        {
            var list = AudioDevices.List(SelectedApi);
            AudioDeviceCombo.ItemsSource = list;
            var port = RadioPortChoice;
            _paired = RadioAudio.PairedWith(list, port);
            Func<AudioDevice, bool>? prefer = _paired.Count == 1 ? d => d == _paired[0] : null;
            var pick = AudioDevices.Find(list, wanted, prefer) ?? AudioDevices.SuggestRadio(list, prefer);
            AudioDeviceCombo.SelectedItem = pick;
            AudioLevelText.Text = list.Count == 0 ? $"nessuna scheda di registrazione con {AudioDevices.Label(SelectedApi)}" : "";
            ShowPairing();
        }
        catch (Exception ex)
        {
            AudioLevelText.Text = "PortAudio non disponibile: " + ex.Message;
            FileLog.Error("Audio CW", $"Elenco schede {AudioDevices.Label(SelectedApi)}: PortAudio non disponibile: {ex.Message}", ex);
        }
    }

    private IReadOnlyList<AudioDevice> _paired = Array.Empty<AudioDevice>();

    private string? RadioPortChoice => PortCombo.SelectedItem as string ?? _settings.Port;

    /// <summary>Dice quale scheda è sullo stesso cavo USB della porta CAT e avvisa se quella scelta è un'altra.</summary>
    private void ShowPairing()
    {
        var port = RadioPortChoice;
        var chosen = AudioDeviceCombo.SelectedItem as AudioDevice;
        RadioAudioButton.IsEnabled = _paired.Count == 1 && chosen != _paired[0];
        AudioPairText.Foreground = (Brush)FindResource("DimBrush");
        if (port is null) { AudioPairText.Text = "Scegli la porta della radio per riconoscere la sua scheda audio"; return; }
        if (_paired.Count == 0)
        {
            AudioPairText.Text = $"Nessuna scheda di registrazione riconosciuta sullo stesso cavo USB di {port}";
            return;
        }
        if (_paired.Count > 1)
        {
            AudioPairText.Text = $"Più schede sullo stesso cavo USB di {port}: " + string.Join(", ", _paired.Select(d => $"«{d.Name}»"));
            return;
        }
        if (chosen == _paired[0]) AudioPairText.Text = $"✓ È la scheda della radio su {port}";
        else
        {
            AudioPairText.Text = $"⚠ La scheda della radio su {port} è «{_paired[0].Name}», non quella scelta";
            AudioPairText.Foreground = (Brush)FindResource("WarnBrush");
        }
    }

    private void RadioAudio_Click(object sender, RoutedEventArgs e)
    {
        if (_paired.Count != 1) return;
        StopAudioTest();
        AudioDeviceCombo.SelectedItem = _paired[0];
        ShowPairing();
    }

    private void AudioDevice_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || AudioDeviceCombo.ItemsSource is null) return;
        ShowPairing();
    }

    // altra porta della radio: si rifà l'abbinamento senza cambiare la scheda scelta
    private void Port_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized || AudioDeviceCombo.ItemsSource is not IEnumerable<AudioDevice> list) return;
        _paired = RadioAudio.PairedWith(list, RadioPortChoice);
        ShowPairing();
    }

    private void AudioApi_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_audioLoading || !IsInitialized) return;
        StopAudioTest();
        LoadAudioDevices((AudioDeviceCombo.SelectedItem as AudioDevice)?.Name ?? _settings.AudioDevice);
    }

    private void RefreshAudio_Click(object sender, RoutedEventArgs e)
    {
        StopAudioTest();
        if (!AudioDevices.Refresh()) AudioLevelText.Text = "audio in uso dalla finestra CW: elenco non riletto";
        LoadAudioDevices((AudioDeviceCombo.SelectedItem as AudioDevice)?.Name ?? _settings.AudioDevice);
    }

    private void AudioTest_Click(object sender, RoutedEventArgs e)
    {
        if (_test != null) { StopAudioTest(); return; }
        if (AudioDeviceCombo.SelectedItem is not AudioDevice dev) { AudioLevelText.Text = "scegli una scheda"; return; }
        try
        {
            _test = AudioInput.Open(dev);
            _test.Samples += (block, n) =>
            {
                float peak = 0;
                for (int i = 0; i < n; i++) peak = Math.Max(peak, Math.Abs(block[i]));
                double db = 20 * Math.Log10(Math.Max(1e-6, peak));
                if (db > _testPeak) _testPeak = db;
            };
            _test.Start();
        }
        catch (Exception ex)
        {
            _test?.Dispose(); _test = null;
            AudioLevelText.Text = ex.Message;
            FileLog.Error("Audio CW", $"Prova 5 s su «{dev.Name}» ({AudioDevices.Label(dev.Api)}): {ex.Message}", ex);
            return;
        }
        _testPeak = -120;
        _testEnd = DateTime.UtcNow.AddSeconds(5);
        AudioTestButton.Content = "Ferma";
        _testTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _testTimer.Tick += (_, _) =>
        {
            if (_test is null) return;
            double peak = _testPeak;
            _testPeak = -120;
            AudioLevelBar.Value = Math.Clamp(peak, -60, 0);
            AudioLevelText.Text = peak <= -119 ? "nessun audio" :
                $"{peak:0} dBFS · {_test.SampleRate} Hz" + (peak > -1 ? " · SATURA: abbassa DATA OUT LEVEL" : peak < -45 ? " · molto basso" : "");
            if (DateTime.UtcNow >= _testEnd) StopAudioTest();
        };
        _testTimer.Start();
    }

    private void StopAudioTest()
    {
        _testTimer?.Stop();
        _testTimer = null;
        _test?.Dispose();
        _test = null;
        if (IsInitialized) AudioTestButton.Content = "Prova 5 s";
    }
}