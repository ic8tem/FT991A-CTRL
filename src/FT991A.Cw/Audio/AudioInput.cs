// FT991A-CTRL — ingresso audio per il decoder CW (PortAudio: MME, WASAPI, WDM-KS)
// Copyright (C) 2026 IC8TEM
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using PortAudioSharp;

namespace FT991A.Ctrl.Cw;

/// <summary>Driver audio di Windows scelto dall'utente.</summary>
public enum AudioApi { Mme, Wasapi, WdmKs }

/// <summary>Un dispositivo di registrazione: indice PortAudio (vale fino al prossimo <see cref="AudioDevices.Refresh"/>), driver e nome.</summary>
public sealed record AudioDevice(int Index, AudioApi Api, string Name, int Channels, double DefaultRate, double Latency)
{
    public override string ToString() => Name;
}

/// <summary>Elenco dei dispositivi di registrazione, divisi per driver.</summary>
public static class AudioDevices
{
    private static readonly object Gate = new();
    private static bool _initialized;
    internal static int OpenStreams;

    // la DllImport di Pa_GetHostApiInfo qui sotto deve trovare la stessa portaudio.dll di PortAudioSharp,
    // anche nell'exe a file singolo (librerie native estratte all'avvio)
    static AudioDevices()
    {
        NativeLibrary.SetDllImportResolver(typeof(AudioDevices).Assembly, (name, _, path) =>
            name == "portaudio" && NativeLibrary.TryLoad(name, typeof(PortAudio).Assembly, path, out var h) ? h : IntPtr.Zero);
    }

    public static string Label(AudioApi api) => api switch
    {
        AudioApi.Mme => "MME",
        AudioApi.Wasapi => "WASAPI",
        AudioApi.WdmKs => "WDM-KS",
        _ => api.ToString()
    };

    public static void EnsureInitialized()
    {
        lock (Gate)
        {
            if (_initialized) return;
            PortAudio.Initialize();
            _initialized = true;
        }
    }

    /// <summary>
    /// Rilegge i dispositivi (una scheda USB collegata dopo l'avvio). PortAudio fotografa i dispositivi
    /// all'inizializzazione: si reinizializza solo se nessun flusso è aperto.
    /// </summary>
    public static bool Refresh()
    {
        lock (Gate)
        {
            if (!_initialized) { PortAudio.Initialize(); _initialized = true; return true; }
            if (Volatile.Read(ref OpenStreams) > 0) return false;
            PortAudio.Terminate();
            PortAudio.Initialize();
            return true;
        }
    }

    /// <summary>Dispositivi di registrazione dei tre driver (DirectSound e gli altri non si elencano).</summary>
    public static IReadOnlyList<AudioDevice> List()
    {
        EnsureInitialized();
        var list = new List<AudioDevice>();
        lock (Gate)
        {
            for (int i = 0; i < PortAudio.DeviceCount; i++)
            {
                var d = PortAudio.GetDeviceInfo(i);
                if (d.maxInputChannels <= 0) continue;
                var api = ApiOf(d.hostApi);
                if (api is null) continue;
                list.Add(new AudioDevice(i, api.Value, (d.name ?? "").Trim(), d.maxInputChannels, d.defaultSampleRate, d.defaultHighInputLatency));
            }
        }
        return list;
    }

    public static IReadOnlyList<AudioDevice> List(AudioApi api) => List().Where(d => d.Api == api).ToList();

    /// <summary>
    /// Il dispositivo salvato nelle impostazioni: stesso driver e stesso nome; se il nome non c'è più
    /// identico (MME lo taglia a 31 caratteri, Windows cambia il numero «5-» quando si ricollega il cavo USB),
    /// quello con lo stesso nome a meno di taglio e numero. <paramref name="prefer"/> (la scheda abbinata
    /// alla porta CAT) decide tra più schede con lo stesso nome; si chiama solo se serve.
    /// </summary>
    public static AudioDevice? Find(AudioApi api, string? name, Func<AudioDevice, bool>? prefer = null) =>
        Find(List(api), name, prefer);

    public static AudioDevice? Find(IReadOnlyList<AudioDevice> all, string? name, Func<AudioDevice, bool>? prefer = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        name = name.Trim();
        var b = BaseName(name);
        var sameBase = all.Where(d => Similar(BaseName(d.Name), b)).ToList();
        if (sameBase.Count > 1 && prefer != null)
        {
            // più schede uguali a meno del numero (due radio, o numeri scambiati da Windows): quella della radio
            var radio = sameBase.Where(prefer).ToList();
            if (radio.Count == 1) return radio[0];
        }
        return all.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(d => Similar(d.Name, name))
            ?? sameBase.FirstOrDefault();
    }

    /// <summary>Il nome senza il numero che Windows mette davanti alle schede uguali: «Microfono (5- USB Audio CODEC)» → «Microfono (USB Audio CODEC)».</summary>
    public static string BaseName(string name) => Regex.Replace(name.Trim(), @"(^|\()\d+- ", "$1");

    // uguali, oppure uno contiene l'altro (MME taglia i nomi a 31 caratteri)
    private static bool Similar(string a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase)
        || a.Contains(b, StringComparison.OrdinalIgnoreCase) || b.Contains(a, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// La scheda audio USB della radio: quella abbinata alla porta CAT se <paramref name="prefer"/> la
    /// riconosce, altrimenti la prima «USB Audio CODEC».
    /// </summary>
    public static AudioDevice? SuggestRadio(IEnumerable<AudioDevice> devices, Func<AudioDevice, bool>? prefer = null)
    {
        var codecs = devices.Where(d => d.Name.Contains("CODEC", StringComparison.OrdinalIgnoreCase))
                            .OrderBy(d => d.Name.Contains("USB Audio CODEC", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                            .ToList();
        if (codecs.Count > 1 && prefer != null && codecs.Where(prefer).ToList() is { Count: 1 } radio) return radio[0];
        if (codecs.Count == 0 && prefer != null && devices.Where(prefer).ToList() is { Count: 1 } other) return other[0];
        return codecs.FirstOrDefault();
    }

    // Pa_GetHostApiInfo non è esposto da PortAudioSharp
    [StructLayout(LayoutKind.Sequential)]
    private struct PaHostApiInfo
    {
        public int structVersion;
        public int type;
        public IntPtr name;
        public int deviceCount;
        public int defaultInputDevice;
        public int defaultOutputDevice;
    }

    [DllImport("portaudio", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr Pa_GetHostApiInfo(int hostApi);

    // PaHostApiTypeId: 2 = MME, 13 = WASAPI, 11 = WDM-KS
    private static AudioApi? ApiOf(int hostApi)
    {
        var p = Pa_GetHostApiInfo(hostApi);
        if (p == IntPtr.Zero) return null;
        var info = Marshal.PtrToStructure<PaHostApiInfo>(p);
        return info.type switch
        {
            2 => AudioApi.Mme,
            13 => AudioApi.Wasapi,
            11 => AudioApi.WdmKs,
            _ => null
        };
    }
}

/// <summary>
/// Registrazione da un dispositivo con PortAudio. Il callback di PortAudio copia il primo canale in un blocco
/// e lo mette in coda; un thread dedicato lo passa a <see cref="Samples"/>, così il calcolo del decoder non
/// blocca mai l'audio. Se l'audio si ferma per 2 s (scheda scollegata, radio spenta) arriva <see cref="Stopped"/>.
/// </summary>
public sealed class AudioInput : IDisposable
{
    private readonly PortAudioSharp.Stream _stream;
    private readonly PortAudioSharp.Stream.Callback _callback;   // tenuto vivo: il codice nativo lo richiama
    private readonly BlockingCollection<float[]> _queue = new(new ConcurrentQueue<float[]>(), 400);
    private readonly Thread _worker;
    private readonly int _channels;
    private volatile bool _running;
    private bool _disposed, _started;
    private long _dropped;

    public AudioDevice Device { get; }
    public int SampleRate { get; }
    /// <summary>Blocco di audio mono (thread dell'audio, non quello dell'interfaccia).</summary>
    public event Action<float[], int>? Samples;
    /// <summary>L'audio si è fermato o non è mai partito: il chiamante chiude e riapre.</summary>
    public event Action<string>? Stopped;
    /// <summary>Eccezione nel decoder (chi riceve <see cref="Samples"/>): l'audio continua, l'errore va solo segnalato.</summary>
    public event Action<Exception>? ProcessingError;
    /// <summary>Picco dell'ultimo blocco in dBFS.</summary>
    public double PeakDb { get; private set; } = -120;
    public long Dropped => Interlocked.Read(ref _dropped);

    private AudioInput(AudioDevice device, int rate)
    {
        Device = device;
        SampleRate = rate;
        _channels = Math.Clamp(device.Channels, 1, 2);
        _callback = OnAudio;
        var input = new StreamParameters
        {
            device = device.Index,
            channelCount = _channels,
            sampleFormat = SampleFormat.Float32,
            suggestedLatency = device.Latency > 0 ? device.Latency : 0.1,
            hostApiSpecificStreamInfo = IntPtr.Zero,
        };
        _stream = new PortAudioSharp.Stream(input, null, rate, (uint)(rate / 50), StreamFlags.ClipOff, _callback, null);
        _worker = new Thread(Work) { IsBackground = true, Name = "Audio CW" };
    }

    /// <summary>Apre il dispositivo alla sua frequenza di campionamento (o a 48/44,1 kHz se quella non va).</summary>
    public static AudioInput Open(AudioDevice device)
    {
        AudioDevices.EnsureInitialized();
        Exception? last = null;
        foreach (var rate in new[] { (int)Math.Round(device.DefaultRate), 48000, 44100, 16000, 8000 }.Where(r => r >= 8000).Distinct())
        {
            try { return new AudioInput(device, rate); }
            catch (Exception ex) { last = ex; }
        }
        throw new InvalidOperationException(
            $"Il dispositivo «{device.Name}» ({AudioDevices.Label(device.Api)}) non si apre: {last?.Message}. Prova un altro driver.", last);
    }

    public void Start()
    {
        if (_running) return;
        _running = true;
        _started = true;
        Interlocked.Increment(ref AudioDevices.OpenStreams);
        _worker.Start();
        try { _stream.Start(); }
        catch
        {
            _running = false;
            _queue.CompleteAdding();
            throw;
        }
    }

    private StreamCallbackResult OnAudio(IntPtr input, IntPtr output, uint frames, ref StreamCallbackTimeInfo time,
        StreamCallbackFlags flags, IntPtr user)
    {
        if (!_running) return StreamCallbackResult.Complete;
        if (input == IntPtr.Zero || frames == 0) return StreamCallbackResult.Continue;
        int n = (int)frames;
        var block = new float[n];
        unsafe
        {
            float* p = (float*)input;
            for (int i = 0; i < n; i++) block[i] = p[i * _channels];
        }
        if (!_queue.TryAdd(block)) Interlocked.Increment(ref _dropped);
        return StreamCallbackResult.Continue;
    }

    private void Work()
    {
        var silentSince = DateTime.UtcNow;
        while (_running)
        {
            float[]? block;
            try
            {
                if (!_queue.TryTake(out block, 250)) block = null;
            }
            catch (InvalidOperationException) { break; }
            if (block is null)
            {
                if (_running && DateTime.UtcNow - silentSince > TimeSpan.FromSeconds(2))
                {
                    _running = false;
                    try { Stopped?.Invoke($"Nessun audio da «{Device.Name}» da 2 s"); } catch { }
                    break;
                }
                continue;
            }
            silentSince = DateTime.UtcNow;
            float peak = 0;
            foreach (var v in block) { float a = Math.Abs(v); if (a > peak) peak = a; }
            PeakDb = 20 * Math.Log10(Math.Max(1e-6, peak));
            try { Samples?.Invoke(block, block.Length); }
            catch (Exception ex)
            {
                // un errore del decoder non deve fermare l'audio: lo si segnala e si va avanti
                try { ProcessingError?.Invoke(ex); } catch { }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _running = false;
        try { _stream.Stop(); } catch { }
        try { _stream.Dispose(); } catch { }
        _queue.CompleteAdding();
        if (_worker.IsAlive && Thread.CurrentThread != _worker) _worker.Join(1000);
        if (_started) Interlocked.Decrement(ref AudioDevices.OpenStreams);
    }
}
