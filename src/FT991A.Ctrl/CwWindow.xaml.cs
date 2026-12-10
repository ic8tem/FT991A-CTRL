using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FT991A.Ctrl.Cat;
using FT991A.Ctrl.Cw;

namespace FT991A.Ctrl;

/// <summary>
/// Finestra CW indipendente (nessun Owner: può stare su un altro monitor): audio USB della radio, cascata
/// orizzontale, decoder classico e DeepCW (da CWKey). Lavora sull'audio, mai sulla porta CAT; il pitch arriva
/// dallo stato letto dal poller (KP) e il QSY con un clic passa dalla coda CAT del programma.
/// </summary>
public partial class CwWindow : Window
{
    private const int MaxText = 6000;
    private readonly AppSettings _settings;
    private readonly Func<long, Task<bool>> _setVfoA;
    private readonly DispatcherTimer _ui;
    private readonly ConcurrentQueue<(float[] row, double t)> _rows = new();
    private readonly ConcurrentQueue<Action> _actions = new();
    private readonly StringBuilder _final = new();
    private CwEngine? _engine;
    private bool _loading = true;
    private RadioState? _radio;
    private bool _connected;
    private int _pitchHz = 600;
    private string _pending = "";

    /// <summary>Il pulsante «Audio…»: la finestra principale apre le Impostazioni e poi chiama <see cref="ApplyAudioSettings"/>.</summary>
    public event Action? OpenSettingsRequested;

    public CwWindow(AppSettings settings, Func<long, Task<bool>> setVfoA)
    {
        InitializeComponent();
        _settings = settings;
        _setVfoA = setVfoA;

        if (settings.CwWidth is double w && settings.CwHeight is double h) { Width = Math.Max(MinWidth, w); Height = Math.Max(MinHeight, h); }
        if (settings.CwLeft is double l && settings.CwTop is double t && OnScreen(l, t)) { Left = l; Top = t; }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;

        Waterfall.Seconds = settings.CwSeconds;
        Waterfall.Intensity = settings.CwIntensity;
        Waterfall.White = settings.CwWhite;
        Waterfall.ViewChanged += () =>
        {
            _settings.CwSeconds = Waterfall.Seconds;
            _settings.CwIntensity = Waterfall.Intensity;
            _settings.CwWhite = Waterfall.White;
        };
        Waterfall.FrequencyClicked += OnWaterfallClick;
        ModeCombo.SelectedIndex = settings.CwMode == CwDecoderMode.Classic ? 1 : 0;
        TrackBox.IsChecked = settings.CwAutoTrack;
        AudioText.Text = "Carico il modello DeepCW…";
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.Control) Clear(); };

        _ui = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
        _ui.Tick += (_, _) => Tick();
        Loaded += async (_, _) => await StartAsync();
        _loading = false;
    }

    private static bool OnScreen(double left, double top) =>
        left > SystemParameters.VirtualScreenLeft - 50 && left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 80 &&
        top > SystemParameters.VirtualScreenTop - 20 && top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 60;

    private async Task StartAsync()
    {
        // il modello (1,2 MB) e ONNX Runtime si caricano fuori dal thread dell'interfaccia
        DeepCwModel? model = null;
        string? modelError = null;
        try { model = await SharedModel.Value; }
        catch (Exception ex)
        {
            modelError = ex.Message;
            FileLog.Error("DeepCW", "Modello DeepCW / ONNX Runtime non caricato: " + ex.Message, ex);
        }
        if (model is null && modelError is null)
            FileLog.Error("DeepCW", "Modello DeepCW non trovato (né in «models» accanto all'exe né incorporato)");
        if (!IsLoaded) return;

        _engine = new CwEngine(model, _pitchHz);
        _engine.Error += (msg, ex) => FileLog.Error("Audio CW", msg, ex);
        _engine.LevelChanged += st =>
        {
            var dev = _engine?.Input?.Device;
            if (st != AudioLevelState.Ok)
                FileLog.Error("Audio CW", $"{LevelMonitor.Describe(st)} · «{dev?.Name}» ({(dev is null ? "-" : AudioDevices.Label(dev.Api))})");
            _actions.Enqueue(() => ShowLevel(st));
        };
        var rx = _engine.Receiver;
        rx.AutoTrack = _settings.CwAutoTrack;
        rx.UseDeep = _settings.CwMode == CwDecoderMode.DeepCw;
        rx.SpectrumRow += (row, t) => { if (_rows.Count < 200) _rows.Enqueue((row, t)); };
        rx.Decoder.Text += s =>
        {
            double t = rx.Seconds;
            _actions.Enqueue(() =>
            {
                if (!UsingDeep) { AppendFinal(s); Waterfall.AddChar(s, t); }
            });
        };
        if (rx.Deep is { } deep)
        {
            deep.Text += s => _actions.Enqueue(() => { if (UsingDeep) AppendFinal(s); });
            deep.CharsDecoded += chars => { var c = chars.ToList(); _actions.Enqueue(() => { if (UsingDeep) Waterfall.AddChars(c); }); };
            deep.PendingChanged += (text, chars) =>
            {
                var c = chars.ToList();
                _actions.Enqueue(() => { if (UsingDeep) { _pending = text; Waterfall.SetPending(c); } });
            };
        }
        else
        {
            ModeCombo.SelectedIndex = 1;
            ((ComboBoxItem)ModeCombo.Items[0]).IsEnabled = false;
            ModeCombo.ToolTip = "DeepCW non disponibile: " + (modelError ?? "modello non trovato");
        }
        _engine.StatusChanged += _ => _actions.Enqueue(() => AudioText.Text = _engine?.Status ?? "");
        _engine.Start(_settings.AudioApi, _settings.AudioDevice, _settings.Port);
        AudioText.Text = _engine.Status;
        _ui.Start();
    }

    // un solo modello per tutto il programma, anche se la finestra si chiude e si riapre
    private static readonly Lazy<Task<DeepCwModel?>> SharedModel = new(() => Task.Run(() => DeepCwModel.TryLoad()));

    private bool UsingDeep => ModeCombo.SelectedIndex == 0 && _engine?.HasDeep == true;

    /// <summary>Stato della radio dal poller (thread dell'interfaccia).</summary>
    public void UpdateRadio(RadioState? s, bool connected)
    {
        _radio = s;
        _connected = connected;
        UpdateView();
        if (s?.KeyPitch is int kp)
        {
            int hz = Ft991.CwPitchHz(kp);
            if (hz != _pitchHz)
            {
                _pitchHz = hz;
                _engine?.Receiver.SetPitch(hz);
            }
        }
    }

    /// <summary>Dopo le Impostazioni: riapre l'audio se driver o scheda sono cambiati.</summary>
    public void ApplyAudioSettings()
    {
        if (_engine is null) return;
        var cur = _engine.Input?.Device;
        if (cur is null || cur.Api != _settings.AudioApi || !string.Equals(cur.Name, _settings.AudioDevice, StringComparison.OrdinalIgnoreCase))
        {
            _engine.Start(_settings.AudioApi, _settings.AudioDevice, _settings.Port);
            ShowLevel(AudioLevelState.Ok);
        }
    }

    private void Tick()
    {
        while (_actions.TryDequeue(out var a)) a();
        bool rows = false;
        while (_rows.TryDequeue(out var r)) { Waterfall.Add(r.row, r.t); rows = true; }

        var rx = _engine?.Receiver;
        if (rx != null)
        {
            Waterfall.PitchHz = _pitchHz;
            Waterfall.DecodeHz = rx.DecodeHz;
            var d = rx.Decoder;
            SpeedText.Text = d.SpeedLocked || d.KeyDown
                ? $"{d.Wpm:0} WPM  {d.DashRatio.ToString("0.0", CultureInfo.CurrentCulture)}:1  peso {(d.Weight >= 0 ? "+" : "")}{(d.Weight * 100):0}%  S/N {d.SnrDb:0} dB"
                : "— WPM";
            PitchText.Text = Math.Abs(rx.DecodeHz - _pitchHz) >= 3
                ? $"Pitch {_pitchHz} Hz · decoder {rx.DecodeHz:0} Hz"
                : $"Pitch {_pitchHz} Hz";
            var input = _engine!.Input;
            LevelBar.Value = input is null ? -60 : Math.Clamp(input.PeakDb, -60, 0);
        }
        RadioText.Text = !_connected || _radio is null ? "CAT scollegato"
            : $"{Ft991.FormatHz(_radio.VfoA)}  {Ft991.ModeName(_radio.Mode)}";

        if (PendingRun.Text != (UsingDeep ? _pending : ""))
            PendingRun.Text = UsingDeep ? _pending : "";
        if (rows) Waterfall.InvalidateVisual();
    }

    private void ShowLevel(AudioLevelState st)
    {
        LevelWarn.Text = LevelMonitor.Describe(st);
        LevelWarn.Visibility = st == AudioLevelState.Ok ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Gamma della cascata: 200–1400 Hz in CW, 200–3000 Hz negli altri modi (DATA, SSB: FT8 sta fino a 3 kHz).</summary>
    private void UpdateView()
    {
        if (_radio?.Mode is not char m) return;   // modo sconosciuto (radio scollegata): resta com'è
        double max = Ft991.IsCwMode(m) ? CwWaterfall.NarrowHz : CwWaterfall.WideHz;
        if (Waterfall.ViewMaxHz != max) { Waterfall.ViewMaxHz = max; Waterfall.InvalidateVisual(); }
    }

    private void AppendFinal(string s)
    {
        bool atEnd = TextScroll.VerticalOffset >= TextScroll.ScrollableHeight - 4;
        _final.Append(s);
        if (_final.Length > MaxText) _final.Remove(0, _final.Length - MaxText * 3 / 4);
        FinalRun.Text = _final.ToString();
        if (atEnd) TextScroll.ScrollToEnd();
    }

    private async void OnWaterfallClick(double audioHz)
    {
        var s = _radio;
        if (!_connected || s?.VfoA is not long vfo) { AudioText.Text = "QSY: radio non collegata"; return; }
        if (!Ft991.IsCwMode(s.Mode)) { AudioText.Text = "QSY con un clic solo in CW o CW-R"; return; }
        long target = Ft991.CwQsy(vfo, s.Mode, audioHz, _pitchHz);
        if (!Ft991.IsValidFrequency(target)) return;
        if (await _setVfoA(target))
        {
            // il segnale ora suona al pitch: il decoder torna lì e ricomincia
            _engine?.Receiver.SetPitch(_pitchHz);
            AudioText.Text = $"QSY {Ft991.FormatHz(target)} (segnale a {audioHz:0} Hz)";
        }
    }

    private void Mode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _settings.CwMode = ModeCombo.SelectedIndex == 1 ? CwDecoderMode.Classic : CwDecoderMode.DeepCw;
        if (_engine != null) _engine.Receiver.UseDeep = _settings.CwMode == CwDecoderMode.DeepCw;
        _pending = "";
        Waterfall.ClearChars();
    }

    private void Track_Click(object sender, RoutedEventArgs e)
    {
        _settings.CwAutoTrack = TrackBox.IsChecked == true;
        if (_engine != null)
        {
            _engine.Receiver.AutoTrack = _settings.CwAutoTrack;
            if (!_settings.CwAutoTrack) _engine.Receiver.SetPitch(_pitchHz);
        }
    }

    private void Clear_Click(object sender, RoutedEventArgs e) => Clear();

    private void Clear()
    {
        _final.Clear();
        FinalRun.Text = "";
        _pending = "";
        PendingRun.Text = "";
        Waterfall.ClearChars();
        _engine?.ResetDecoders();
    }

    private void AudioSettings_Click(object sender, RoutedEventArgs e) => OpenSettingsRequested?.Invoke();

    protected override void OnClosed(EventArgs e)
    {
        _ui.Stop();
        if (WindowState == WindowState.Normal)
        {
            _settings.CwLeft = Left; _settings.CwTop = Top;
            _settings.CwWidth = Width; _settings.CwHeight = Height;
        }
        _settings.Save();
        var engine = _engine;
        _engine = null;
        if (engine != null) Task.Run(engine.Dispose);   // la chiusura dell'audio non blocca l'interfaccia
        base.OnClosed(e);
    }
}
