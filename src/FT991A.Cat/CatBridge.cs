using System.IO.Ports;
using System.Text;

namespace FT991A.Ctrl.Cat;

/// <summary>Come la porta virtuale comanda il PTT tramite le linee di controllo.</summary>
public enum BridgePttLine
{
    /// <summary>Nessun PTT da linee: solo PTT via CAT (TX1;/TX0;).</summary>
    None,
    /// <summary>Il programma alza RTS sulla sua porta; con com0com arriva come CTS su questa.</summary>
    Rts,
    /// <summary>Il programma alza DTR sulla sua porta; con com0com arriva come DSR su questa.</summary>
    Dtr,
}

/// <summary>Trasporto che segnala anche le linee CTS/DSR (porte com0com).</summary>
public interface IControlLines
{
    bool CtsHolding { get; }
    bool DsrHolding { get; }
    event Action? LinesChanged;
}

/// <summary>Porta seriale di un ponte com0com: lato «radio» della coppia virtuale.</summary>
public sealed class BridgeSerialPort : ICatTransport, IControlLines
{
    private readonly SerialPort _port;

    public BridgeSerialPort(string portName, int baudRate = 38400)
    {
        // com0com ignora baud e framing (salvo emulazione attiva): 8N2 come la radio, nessun handshake.
        _port = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.Two)
        {
            Handshake = Handshake.None,
            ReadTimeout = 100,
            WriteTimeout = 500,
            Encoding = Encoding.ASCII,
            // le nostre linee: il programma all'altro capo vede CTS/DSR alti, come con la radio vera
            RtsEnable = true,
            DtrEnable = true,
        };
        _port.PinChanged += (_, e) =>
        {
            if (e.EventType is SerialPinChange.CtsChanged or SerialPinChange.DsrChanged) LinesChanged?.Invoke();
        };
    }

    public string Name => _port.PortName;
    public string Description => $"{_port.PortName} (ponte com0com)";
    public bool CtsHolding { get { try { return _port.IsOpen && _port.CtsHolding; } catch { return false; } } }
    public bool DsrHolding { get { try { return _port.IsOpen && _port.DsrHolding; } catch { return false; } } }
    public event Action? LinesChanged;

    public void Open() => _port.Open();
    public void DiscardBuffers() { _port.DiscardInBuffer(); _port.DiscardOutBuffer(); }
    public int Read(byte[] buffer, int offset, int count) => _port.Read(buffer, offset, count);
    public void Write(byte[] buffer, int offset, int count) => _port.Write(buffer, offset, count);
    public void Close() => _port.Close();
    public void Dispose() => _port.Dispose();
}

/// <summary>
/// Ponte CAT: un altro programma (WSJT-X, JTDX, MSHV, log…) apre l'altro capo di una coppia com0com
/// come se fosse il FT-991A. Ogni comando ricevuto passa dalla coda unica del CatController e la risposta
/// della radio torna al programma. La porta reale resta del solo FT991A-CTRL.
/// - letture (FA;, MD0;, IF;…) → QueryAsync, risposta inoltrata; rifiuto → "?;"; timeout → nessuna risposta (come la radio);
/// - impostazioni → SetAsync, senza risposta;
/// - AI: la lettura risponde AI0;, l'impostazione è ignorata (l'Auto-Information romperebbe la coda unica);
/// - PTT opzionale dalle linee RTS/DTR del programma.
/// </summary>
public sealed class CatBridge : IAsyncDisposable
{
    private readonly CatController _cat;
    private readonly ICatTransport _port;
    private readonly BridgePttLine _pttLine;
    private CancellationTokenSource? _cts;
    private Task? _task;
    private bool _pttFromLine;

    public CatBridge(CatController cat, ICatTransport port, BridgePttLine pttLine = BridgePttLine.None)
    {
        _cat = cat;
        _port = port;
        _pttLine = pttLine;
    }

    public string Name => _port.Name;
    public bool IsRunning => _task is { IsCompleted: false };

    /// <summary>Comandi inoltrati (per l'indicatore di attività).</summary>
    public long Forwarded => Interlocked.Read(ref _forwarded);
    private long _forwarded;

    public event Action<string>? Log;

    public void Start()
    {
        if (_task is not null) throw new InvalidOperationException("Ponte già avviato.");
        _port.Open();
        _port.DiscardBuffers();
        if (_port is IControlLines lines && _pttLine != BridgePttLine.None) lines.LinesChanged += OnLinesChanged;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _task = Task.Factory.StartNew(() => Run(ct), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Log?.Invoke($"Ponte CAT attivo su {_port.Name}" +
                    (_pttLine == BridgePttLine.None ? "" : $" · PTT da {(_pttLine == BridgePttLine.Rts ? "RTS" : "DTR")}"));
    }

    public async Task StopAsync()
    {
        if (_task is null) return;
        _cts?.Cancel();
        if (_port is IControlLines lines) lines.LinesChanged -= OnLinesChanged;
        if (_pttFromLine) await SafeSet("TX0;").ConfigureAwait(false);
        _pttFromLine = false;
        try { _port.Close(); } catch { }
        try { await _task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
        try { _port.Dispose(); } catch { }
        _task = null;
        _cts?.Dispose();
        _cts = null;
        Log?.Invoke($"Ponte CAT su {_port.Name} fermato");
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private void Run(CancellationToken ct)
    {
        var buffer = new byte[256];
        var frame = new StringBuilder(64);
        while (!ct.IsCancellationRequested)
        {
            int n;
            try { n = _port.Read(buffer, 0, buffer.Length); }
            catch (TimeoutException) { continue; }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) Log?.Invoke($"Ponte {_port.Name}: lettura interrotta ({ex.Message})");
                break;
            }
            for (var i = 0; i < n; i++)
            {
                var b = buffer[i];
                if (b == (byte)';')
                {
                    frame.Append(';');
                    var command = frame.ToString().Trim().ToUpperInvariant();
                    frame.Clear();
                    if (command.Length >= 3) Handle(command, ct);
                }
                else if (b >= 0x20 && b <= 0x7E && frame.Length < 128) frame.Append((char)b);
            }
        }
    }

    // Eseguito in ordine sul thread del ponte: il programma esterno aspetta la risposta prima del comando successivo.
    private void Handle(string command, CancellationToken ct)
    {
        Interlocked.Increment(ref _forwarded);
        try
        {
            if (command.StartsWith("AI", StringComparison.Ordinal))
            {
                if (command == "AI;") Reply("AI0;");
                return;
            }
            if (Ft991.IsReadCommand(command))
            {
                string reply;
                try { reply = _cat.QueryAsync(command, null, ct).GetAwaiter().GetResult(); }
                catch (CatException) { reply = _cat.IsConnected ? "?;" : ""; }
                catch (TimeoutException) { reply = ""; }
                if (reply.Length > 0) Reply(reply);
            }
            else
            {
                _cat.SetAsync(command, ct).GetAwaiter().GetResult();
            }
        }
        catch (InvalidOperationException) { /* radio non collegata: come una radio spenta, nessuna risposta */ }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log?.Invoke($"Ponte {_port.Name}: {command} → {ex.Message}"); }
    }

    private void Reply(string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        try { _port.Write(bytes, 0, bytes.Length); }
        catch (Exception ex) { Log?.Invoke($"Ponte {_port.Name}: scrittura fallita ({ex.Message})"); }
    }

    private void OnLinesChanged()
    {
        if (_port is not IControlLines lines) return;
        var on = _pttLine == BridgePttLine.Rts ? lines.CtsHolding : lines.DsrHolding;
        if (on == _pttFromLine) return;
        _pttFromLine = on;
        Log?.Invoke($"Ponte {_port.Name}: PTT {(on ? "ON" : "OFF")} da {(_pttLine == BridgePttLine.Rts ? "RTS" : "DTR")}");
        _ = SafeSet(on ? "TX1;" : "TX0;");
    }

    private async Task SafeSet(string command)
    {
        try { await _cat.SetAsync(command).ConfigureAwait(false); } catch { }
    }
}
