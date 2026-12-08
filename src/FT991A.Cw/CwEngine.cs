// FT991A-CTRL — motore della finestra CW: audio, ricevitore (decoder classico e DeepCW), riconnessione
// Copyright (C) 2026 IC8TEM
// SPDX-License-Identifier: GPL-3.0-or-later

namespace FT991A.Ctrl.Cw;

/// <summary>
/// Collega l'ingresso audio al <see cref="CwReceiver"/>. Se la scheda manca o l'audio si ferma (radio spenta,
/// cavo USB staccato) riprova ogni 3 s, rileggendo i dispositivi, finché non la ritrova. Gli eventi arrivano
/// dal thread dell'audio: l'interfaccia li riporta sul suo thread.
/// </summary>
public sealed class CwEngine : IDisposable
{
    private readonly object _sync = new();
    private readonly Timer _retry;
    private AudioInput? _input;
    private AudioApi _api;
    private string? _device;
    private bool _wanted, _disposed;

    public CwReceiver Receiver { get; }
    public bool HasDeep => Receiver.Deep != null;
    /// <summary>Dispositivo aperto in questo momento (null se l'audio non c'è).</summary>
    public AudioInput? Input => _input;
    public string Status { get; private set; } = "Audio non collegato";
    public bool Running => _input != null;
    public event Action<string>? StatusChanged;

    public CwEngine(DeepCwModel? model, double pitchHz = 600)
    {
        Receiver = new CwReceiver(pitchHz, 100, model);
        _retry = new Timer(_ => TryOpen(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Apre (o riapre) il dispositivo scelto; se non c'è ancora, continua a cercarlo.</summary>
    public void Start(AudioApi api, string? device)
    {
        AudioInput? old;
        lock (_sync)
        {
            if (_disposed) return;
            old = DetachInput();
            _api = api;
            _device = device;
            _wanted = true;
        }
        old?.Dispose();
        TryOpen();
    }

    public void Stop()
    {
        AudioInput? old;
        lock (_sync)
        {
            _wanted = false;
            _retry.Change(Timeout.Infinite, Timeout.Infinite);
            old = DetachInput();
        }
        old?.Dispose();
        SetStatus("Audio fermo");
    }

    private void TryOpen()
    {
        AudioInput? opened = null;
        string status;
        lock (_sync)
        {
            if (!_wanted || _disposed || _input != null) return;
            if (string.IsNullOrWhiteSpace(_device))
            {
                SetStatusLocked("Scegli la scheda audio nelle Impostazioni");
                return;
            }
            try
            {
                AudioDevices.Refresh();
                var dev = AudioDevices.Find(_api, _device);
                if (dev is null)
                {
                    status = $"«{_device}» ({AudioDevices.Label(_api)}) non trovata: riprovo ogni 3 s";
                    _retry.Change(3000, Timeout.Infinite);
                    SetStatusLocked(status);
                    return;
                }
                opened = AudioInput.Open(dev);
                opened.Samples += OnSamples;
                opened.Stopped += OnStopped;
                opened.Start();
                _input = opened;
                status = $"{AudioDevices.Label(dev.Api)} · {dev.Name} · {opened.SampleRate} Hz";
            }
            catch (Exception ex)
            {
                opened?.Dispose();
                _input = null;
                status = ex.Message + " (riprovo ogni 3 s)";
                _retry.Change(3000, Timeout.Infinite);
            }
            SetStatusLocked(status);
        }
    }

    private void OnSamples(float[] block, int count)
    {
        var input = _input;
        if (input is null) return;
        lock (_sync)
        {
            if (!ReferenceEquals(_input, input)) return;
            Receiver.Process(block, count, input.SampleRate);
        }
    }

    private void OnStopped(string reason)
    {
        // dal thread dell'audio: si chiude fuori da quel thread
        ThreadPool.QueueUserWorkItem(_ =>
        {
            AudioInput? old;
            lock (_sync)
            {
                old = DetachInput();
                if (_wanted && !_disposed)
                {
                    SetStatusLocked(reason + ": riprovo ogni 3 s");
                    _retry.Change(3000, Timeout.Infinite);
                }
            }
            old?.Dispose();
        });
    }

    /// <summary>Svuota decoder classico e DeepCW (tasto Pulisci): dallo stesso lucchetto dell'audio.</summary>
    public void ResetDecoders()
    {
        lock (_sync)
        {
            Receiver.Decoder.Reset();
            Receiver.Deep?.Reset();
        }
    }

    /// <summary>Stacca il dispositivo aperto (sotto il lucchetto); va chiuso con Dispose fuori dal lucchetto.</summary>
    private AudioInput? DetachInput()
    {
        var i = _input;
        _input = null;
        if (i is null) return null;
        i.Samples -= OnSamples;
        i.Stopped -= OnStopped;
        return i;
    }

    private void SetStatus(string s) { lock (_sync) SetStatusLocked(s); }

    private void SetStatusLocked(string s)
    {
        Status = s;
        var h = StatusChanged;
        if (h != null) ThreadPool.QueueUserWorkItem(_ => { try { h(s); } catch { } });
    }

    public void Dispose()
    {
        AudioInput? old;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _wanted = false;
            _retry.Dispose();
            old = DetachInput();
        }
        old?.Dispose();
    }
}
