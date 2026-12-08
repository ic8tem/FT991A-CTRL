using System.IO;
using System.IO.Ports;
using System.Text;
using System.Threading.Channels;

namespace FT991A.Ctrl.Cat;

public enum CatTrafficKind { Tx, Rx, Info, Error }

public sealed record CatTraffic(DateTime Time, CatTrafficKind Kind, string Text);

/// <summary>Errore restituito dalla radio (risposta "?;") o connessione persa.</summary>
public sealed class CatException : Exception
{
    public CatException(string message) : base(message) { }
}

/// <summary>
/// Unico proprietario della porta seriale CAT.
/// - un thread dedicato legge i byte e ricompone i frame fino al ';'
/// - una sola coda serializza tutti i comandi (poller, interfaccia, test)
/// - ogni risposta viene accettata solo se inizia con il prefisso del comando
///   (es. "FA;" accetta solo "FA........;"), "?;" diventa un errore esplicito
/// - i frame non richiesti o arrivati in ritardo vengono scartati e registrati nel log
/// Gli eventi sono sollevati da thread secondari: l'interfaccia deve usare Dispatcher.BeginInvoke.
/// </summary>
public sealed class CatController : IAsyncDisposable
{
    private sealed record Request(string Command, string? ExpectedPrefix, TimeSpan Timeout,
        TaskCompletionSource<string> Completion, CancellationToken Token);

    /// <summary>Pausa dopo ogni scrittura (Hamlib ft991: post_write_delay = 2 ms).</summary>
    public int PostWriteDelayMs { get; set; } = 3;
    public TimeSpan DefaultTimeout { get; set; } = TimeSpan.FromMilliseconds(600);

    private readonly object _gate = new();
    private SerialPort? _port;
    private CancellationTokenSource? _cts;
    private Channel<Request>? _requests;
    private Task? _readerTask;
    private Task? _workerTask;

    public bool IsConnected { get { lock (_gate) return _port is not null; } }
    public string? PortName { get { lock (_gate) return _port?.PortName; } }

    public event Action<bool>? ConnectionChanged;
    public event Action<CatTraffic>? Traffic;

    /// <param name="rtsCts">true = handshake hardware RTS/CTS (menu 033 CAT RTS = ENABLE, default Hamlib);
    /// false = nessun handshake, RTS basso (menu 033 = DISABLE).</param>
    public void Connect(string portName, int baudRate, bool rtsCts)
    {
        lock (_gate)
        {
            if (_port is not null) throw new InvalidOperationException("CAT già connesso.");

            // FT-991A: 8 bit, nessuna parità, 2 stop bit (come Hamlib).
            var port = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.Two)
            {
                Handshake = rtsCts ? Handshake.RequestToSend : Handshake.None,
                ReadTimeout = 100,
                WriteTimeout = 1000,
                Encoding = Encoding.ASCII,
                DtrEnable = false,
            };
            if (!rtsCts) port.RtsEnable = false; // con handshake hardware RTS è gestito dal driver

            port.Open();
            port.DiscardInBuffer();
            port.DiscardOutBuffer();

            var cts = new CancellationTokenSource();
            var requests = Channel.CreateUnbounded<Request>(new UnboundedChannelOptions { SingleReader = true });
            var frames = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

            _port = port;
            _cts = cts;
            _requests = requests;
            _readerTask = Task.Factory.StartNew(() => ReadLoop(port, frames.Writer, cts.Token),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            _workerTask = Task.Run(() => WorkerLoop(port, requests.Reader, frames.Reader, cts.Token));
        }

        Emit(CatTrafficKind.Info, $"Porta {portName} aperta · {baudRate} baud · 8N2 · " +
                                  (rtsCts ? "handshake RTS/CTS" : "nessun handshake, RTS basso"));
        ConnectionChanged?.Invoke(true);
    }

    public async Task DisconnectAsync()
    {
        SerialPort? port;
        CancellationTokenSource? cts;
        Channel<Request>? requests;
        Task? reader, worker;
        lock (_gate)
        {
            port = _port; cts = _cts; requests = _requests; reader = _readerTask; worker = _workerTask;
            _port = null; _cts = null; _requests = null; _readerTask = null; _workerTask = null;
        }
        if (port is null) return;

        cts?.Cancel();
        requests?.Writer.TryComplete();
        try { port.Close(); } catch { /* porta già sparita (USB scollegata) */ }

        var tasks = new List<Task>();
        if (reader is not null) tasks.Add(reader);
        if (worker is not null) tasks.Add(worker);
        try { await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch { /* chiusura comunque */ }

        try { port.Dispose(); } catch { }
        cts?.Dispose();

        Emit(CatTrafficKind.Info, "Porta chiusa.");
        ConnectionChanged?.Invoke(false);
    }

    /// <summary>Comando di lettura: attende la risposta con lo stesso prefisso.</summary>
    public Task<string> QueryAsync(string command, TimeSpan? timeout = null, CancellationToken token = default)
        => Enqueue(command, expectReply: true, timeout ?? DefaultTimeout, token);

    /// <summary>Comando di impostazione: la radio non risponde (salvo "?;" in caso di errore).</summary>
    public Task SetAsync(string command, CancellationToken token = default)
        => Enqueue(command, expectReply: false, TimeSpan.Zero, token);

    private Task<string> Enqueue(string command, bool expectReply, TimeSpan timeout, CancellationToken token)
    {
        var cmd = Normalize(command);
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Channel<Request>? channel;
        lock (_gate) channel = _requests;
        var request = new Request(cmd, expectReply ? cmd[..^1] : null, timeout, tcs, token);
        if (channel is null || !channel.Writer.TryWrite(request))
            throw new InvalidOperationException("CAT non connesso.");
        return tcs.Task.WaitAsync(token);
    }

    private static string Normalize(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) throw new ArgumentException("Comando CAT vuoto.", nameof(command));
        var c = command.Trim().ToUpperInvariant();
        if (c.EndsWith(';')) c = c[..^1];
        if (c.Length < 2 || c.Contains(';'))
            throw new ArgumentException("Inviare un solo comando CAT per volta.", nameof(command));
        foreach (var ch in c)
            if (ch < 0x20 || ch > 0x7E)
                throw new ArgumentException("Il comando CAT deve contenere solo caratteri ASCII stampabili.", nameof(command));
        return c + ";";
    }

    // ---------------------------------------------------------------- lettura

    private void ReadLoop(SerialPort port, ChannelWriter<string> frames, CancellationToken ct)
    {
        var buffer = new byte[512];
        var frame = new StringBuilder(64);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int n;
                try { n = port.Read(buffer, 0, buffer.Length); }
                catch (TimeoutException) { continue; }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException)
                {
                    if (!ct.IsCancellationRequested) Fault("Lettura seriale interrotta: " + ex.Message);
                    break;
                }

                var invalid = false;
                for (var i = 0; i < n; i++)
                {
                    var b = buffer[i];
                    if (b == (byte)';')
                    {
                        frame.Append(';');
                        frames.TryWrite(frame.ToString());
                        frame.Clear();
                    }
                    else if (b >= 0x20 && b <= 0x7E)
                    {
                        if (frame.Length < 256) frame.Append((char)b);
                        else { frame.Clear(); invalid = true; }
                    }
                    else if (b != 0x0D && b != 0x0A)
                    {
                        invalid = true;
                    }
                }
                if (invalid)
                    Emit(CatTrafficKind.Error, "RX byte non validi: " + Convert.ToHexString(buffer, 0, n) +
                                               "  (baud rate diverso dal menu 031?)");
            }
        }
        finally
        {
            frames.TryComplete();
        }
    }

    // ---------------------------------------------------------------- coda comandi

    private async Task WorkerLoop(SerialPort port, ChannelReader<Request> requests, ChannelReader<string> frames, CancellationToken ct)
    {
        Request? current = null;
        try
        {
            await foreach (var req in requests.ReadAllAsync(ct).ConfigureAwait(false))
            {
                current = req;
                if (req.Token.IsCancellationRequested)
                {
                    req.Completion.TrySetCanceled(req.Token);
                    current = null;
                    continue;
                }

                // Tutto ciò che è arrivato senza essere richiesto viene scartato prima del nuovo comando.
                while (frames.TryRead(out var stale))
                    Emit(stale == "?;" ? CatTrafficKind.Error : CatTrafficKind.Rx,
                         stale == "?;" ? "?;  (comando precedente rifiutato dalla radio)" : stale + "  (non richiesto, scartato)");

                try
                {
                    var bytes = Encoding.ASCII.GetBytes(req.Command);
                    port.Write(bytes, 0, bytes.Length);
                    Emit(CatTrafficKind.Tx, req.Command);
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or UnauthorizedAccessException)
                {
                    var msg = ex is TimeoutException
                        ? $"Scrittura di {req.Command} bloccata: con handshake RTS/CTS la radio non dà il consenso (menu 033?)."
                        : "Scrittura seriale fallita: " + ex.Message;
                    req.Completion.TrySetException(new CatException(msg));
                    current = null;
                    if (ex is TimeoutException) { Emit(CatTrafficKind.Error, msg); continue; }
                    Fault(msg);
                    break;
                }

                if (PostWriteDelayMs > 0) await Task.Delay(PostWriteDelayMs, ct).ConfigureAwait(false);

                if (req.ExpectedPrefix is null)
                {
                    req.Completion.TrySetResult(string.Empty);
                    current = null;
                    continue;
                }

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(req.Timeout);
                try
                {
                    while (true)
                    {
                        var frame = await frames.ReadAsync(timeoutCts.Token).ConfigureAwait(false);
                        if (frame == "?;")
                        {
                            Emit(CatTrafficKind.Error, $"?;  (la radio ha rifiutato {req.Command})");
                            req.Completion.TrySetException(new CatException($"La radio ha rifiutato {req.Command}"));
                            break;
                        }
                        if (frame.StartsWith(req.ExpectedPrefix, StringComparison.Ordinal))
                        {
                            Emit(CatTrafficKind.Rx, frame);
                            req.Completion.TrySetResult(frame);
                            break;
                        }
                        Emit(CatTrafficKind.Rx, $"{frame}  (inatteso per {req.Command}, scartato)");
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    Emit(CatTrafficKind.Error, $"Timeout: nessuna risposta a {req.Command} entro {req.Timeout.TotalMilliseconds:0} ms");
                    req.Completion.TrySetException(new TimeoutException($"Nessuna risposta a {req.Command}"));
                }
                current = null;
            }
        }
        catch (OperationCanceledException) { }
        catch (ChannelClosedException) { }
        catch (Exception ex)
        {
            Fault("Errore interno CAT: " + ex.Message);
        }
        finally
        {
            current?.Completion.TrySetException(new CatException("CAT disconnesso."));
            while (requests.TryRead(out var pending))
                pending.Completion.TrySetException(new CatException("CAT disconnesso."));
        }
    }

    private void Fault(string message)
    {
        Emit(CatTrafficKind.Error, message);
        _ = Task.Run(DisconnectAsync);
    }

    private void Emit(CatTrafficKind kind, string text)
    {
        try { Traffic?.Invoke(new CatTraffic(DateTime.Now, kind, text)); } catch { }
    }

    public async ValueTask DisposeAsync() => await DisconnectAsync().ConfigureAwait(false);
}
