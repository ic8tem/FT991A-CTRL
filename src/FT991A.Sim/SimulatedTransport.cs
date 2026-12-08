using System.Text;
using FT991A.Ctrl.Cat;

namespace FT991A.Sim;

/// <summary>Guasti iniettabili nel collegamento simulato, per riprodurre «dati incompleti o nessuna risposta».</summary>
public sealed class SimFaults
{
    /// <summary>Ritardo della risposta dopo il ';' del comando.</summary>
    public TimeSpan ResponseDelay { get; set; } = TimeSpan.FromMilliseconds(1);
    /// <summary>Se &gt; 0 la risposta arriva a pezzi di questa dimensione (framing).</summary>
    public int ChunkSize { get; set; }
    /// <summary>Pausa tra un pezzo e il successivo.</summary>
    public TimeSpan ChunkGap { get; set; } = TimeSpan.FromMilliseconds(2);
    /// <summary>La radio non risponde a nulla (es. menu 033 incoerente con l'handshake).</summary>
    public bool Mute { get; set; }
    /// <summary>Probabilità (0–1) che una singola risposta vada persa.</summary>
    public double DropProbability { get; set; }
    /// <summary>Scritture bloccate come con RTS/CTS senza consenso della radio: Write solleva TimeoutException.</summary>
    public bool WriteBlocked { get; set; }
    /// <summary>Frame non richiesti inviati prima della prossima risposta (es. Auto-Information "MD02;").</summary>
    public Queue<string> UnsolicitedBeforeNextReply { get; } = new();
    /// <summary>Byte spazzatura inviati prima della prossima risposta (es. baud rate errato).</summary>
    public Queue<byte[]> GarbageBeforeNextReply { get; } = new();
    /// <summary>Ritardo aggiuntivo per i comandi che iniziano con questo prefisso (risposta tardiva).</summary>
    public Dictionary<string, TimeSpan> ExtraDelayByPrefix { get; } = new();
    /// <summary>Simula lo scollegamento del cavo USB: Read e Write sollevano IOException.</summary>
    public bool Unplugged { get; set; }
}

/// <summary>
/// Trasporto in memoria che collega il CatController al <see cref="Ft991Simulator"/>.
/// Rispetta il contratto di <see cref="ICatTransport"/> (Read con timeout come SerialPort).
/// </summary>
public sealed class SimulatedTransport : ICatTransport
{
    private readonly object _lock = new();
    private readonly List<(long DueTicks, byte[] Data)> _outgoing = new();
    private readonly StringBuilder _incoming = new();
    private readonly Random _random;
    private byte[]? _partial;
    private int _partialOffset;
    private bool _open;
    private bool _disposed;

    public Ft991Simulator Radio { get; }
    public SimFaults Faults { get; } = new();
    public TimeSpan ReadTimeout { get; set; } = TimeSpan.FromMilliseconds(100);
    public string Name => "SIM";
    public string Description => "FT-991A simulato (nessuna radio collegata)";

    public SimulatedTransport(Ft991Simulator? radio = null, int seed = 991)
    {
        Radio = radio ?? new Ft991Simulator();
        _random = new Random(seed);
    }

    public void Open()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _open = true;
        }
    }

    public void DiscardBuffers()
    {
        lock (_lock)
        {
            _outgoing.Clear();
            _partial = null;
            _incoming.Clear();
        }
    }

    /// <summary>Invia alla "porta" dati non richiesti in qualsiasi momento (es. Auto-Information).</summary>
    public void Push(string text, TimeSpan? delay = null)
    {
        lock (_lock)
        {
            Schedule(Encoding.ASCII.GetBytes(text), Now() + (delay ?? TimeSpan.Zero).Ticks);
            Monitor.PulseAll(_lock);
        }
    }

    public void Write(byte[] buffer, int offset, int count)
    {
        lock (_lock)
        {
            EnsureOpen();
            if (Faults.Unplugged) throw new IOException("Il dispositivo non è collegato (simulato).");
            if (Faults.WriteBlocked) throw new TimeoutException("Scrittura bloccata (simulato: CTS basso).");

            for (var i = 0; i < count; i++)
            {
                var ch = (char)buffer[offset + i];
                _incoming.Append(ch);
                if (ch != ';') continue;

                var command = _incoming.ToString();
                _incoming.Clear();
                OnCommand(command);
            }
            Monitor.PulseAll(_lock);
        }
    }

    private void OnCommand(string command)
    {
        var reply = Radio.Process(command);
        if (Faults.Mute || reply is null) return;
        if (Faults.DropProbability > 0 && _random.NextDouble() < Faults.DropProbability) return;

        var due = Now() + Faults.ResponseDelay.Ticks;
        foreach (var (prefix, extra) in Faults.ExtraDelayByPrefix)
            if (command.StartsWith(prefix, StringComparison.Ordinal)) due += extra.Ticks;

        while (Faults.GarbageBeforeNextReply.TryDequeue(out var garbage)) Schedule(garbage, due);
        while (Faults.UnsolicitedBeforeNextReply.TryDequeue(out var frame)) Schedule(Encoding.ASCII.GetBytes(frame), due);

        var bytes = Encoding.ASCII.GetBytes(reply);
        if (Faults.ChunkSize <= 0)
        {
            Schedule(bytes, due);
            return;
        }
        for (var i = 0; i < bytes.Length; i += Faults.ChunkSize)
        {
            var len = Math.Min(Faults.ChunkSize, bytes.Length - i);
            Schedule(bytes.AsSpan(i, len).ToArray(), due);
            due += Faults.ChunkGap.Ticks;
        }
    }

    private void Schedule(byte[] data, long dueTicks)
    {
        // Ordine stabile: a parità di istante resta l'ordine di inserimento.
        var index = _outgoing.FindIndex(o => o.DueTicks > dueTicks);
        if (index < 0) _outgoing.Add((dueTicks, data));
        else _outgoing.Insert(index, (dueTicks, data));
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        var deadline = Now() + ReadTimeout.Ticks;
        lock (_lock)
        {
            while (true)
            {
                EnsureOpen();
                if (Faults.Unplugged) throw new IOException("Il dispositivo non è collegato (simulato).");

                if (_partial is null && _outgoing.Count > 0 && _outgoing[0].DueTicks <= Now())
                {
                    _partial = _outgoing[0].Data;
                    _partialOffset = 0;
                    _outgoing.RemoveAt(0);
                }

                if (_partial is not null)
                {
                    var n = Math.Min(count, _partial.Length - _partialOffset);
                    Array.Copy(_partial, _partialOffset, buffer, offset, n);
                    _partialOffset += n;
                    if (_partialOffset >= _partial.Length) _partial = null;
                    return n;
                }

                var now = Now();
                if (now >= deadline) throw new TimeoutException();
                var wait = deadline - now;
                if (_outgoing.Count > 0) wait = Math.Min(wait, Math.Max(0, _outgoing[0].DueTicks - now));
                Monitor.Wait(_lock, TimeSpan.FromTicks(Math.Max(wait, TimeSpan.TicksPerMillisecond)));
            }
        }
    }

    public void Close()
    {
        lock (_lock)
        {
            _open = false;
            Monitor.PulseAll(_lock);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _open = false;
            _disposed = true;
            Monitor.PulseAll(_lock);
        }
    }

    private void EnsureOpen()
    {
        // Come SerialPort: operazione su porta chiusa → InvalidOperationException.
        if (!_open) throw new InvalidOperationException("La porta è chiusa.");
    }

    private static long Now() => DateTime.UtcNow.Ticks;
}
