using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace FT991A.Ctrl.Cat;

/// <summary>
/// Server compatibile con rigctld di Hamlib (protocollo testo, porta 4532 di default) per WSJT-X, JTDX, MSHV
/// e altri programmi: nel programma digitale si sceglie «Hamlib NET rigctl» con indirizzo 127.0.0.1:4532.
/// Ogni comando passa dalla coda unica del CatController, come quelli della finestra principale.
/// Basato sul server di NBMODES-IC8TEM (\dump_state protocollo 0, provato con Hamlib 4.7) e su quello di IP-TRX-CTRL
/// (split, modo, PTT, livelli).
/// </summary>
public sealed class RigctlServer : IAsyncDisposable
{
    private const string Ok = "RPRT 0\n";

    // \dump_state protocollo 0, accettato da Hamlib 3.x e 4.x (netrigctl). Gamme: 30 kHz–470 MHz.
    private const string DumpState =
        "0\n2\n1\n" +
        "30000.000000 470000000.000000 0x1ff -1 -1 0x10000003 0x3\n" +
        "0 0 0 0 0 0 0\n" +
        "1800000.000000 470000000.000000 0x1ff 5000 100000 0x10000003 0x3\n" +
        "0 0 0 0 0 0 0\n" +
        "0x1ff 1\n0x1ff 0\n0 0\n" +
        "0x1e 2400\n0x2 500\n0x1 8000\n0x1 2400\n0x20 15000\n0x20 8000\n0 0\n" +
        "9999\n9999\n10000\n0\n10 20\n12\n" +
        "0x3effffff\n0x3effffff\n0x7fffffff\n0x7fffffff\n0x7fffffff\n0x7fffffff\n";

    private static readonly HashSet<string> VfoNames = new(StringComparer.OrdinalIgnoreCase)
    { "VFOA", "VFOB", "VFOC", "currVFO", "VFO", "MEM", "Main", "Sub", "TX", "RX", "MainA", "MainB", "SubA", "SubB" };

    private static readonly Dictionary<string, string> LongNames = new(StringComparer.Ordinal)
    {
        ["get_freq"] = "f", ["set_freq"] = "F", ["get_mode"] = "m", ["set_mode"] = "M",
        ["get_ptt"] = "t", ["set_ptt"] = "T", ["get_split_vfo"] = "s", ["set_split_vfo"] = "S",
        ["get_split_freq"] = "i", ["set_split_freq"] = "I", ["get_split_mode"] = "x", ["set_split_mode"] = "X",
        ["get_level"] = "l", ["set_level"] = "L", ["get_func"] = "u", ["set_func"] = "U",
        ["get_vfo"] = "v", ["set_vfo"] = "V", ["vfo_op"] = "G", ["get_info"] = "_", ["quit"] = "q",
    };

    private readonly Ft991Rig _rig;
    private readonly ConcurrentDictionary<int, TcpClient> _clients = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private int _nextId;

    public RigctlServer(Ft991Rig rig) => _rig = rig;

    public int Port { get; private set; }
    public bool IsRunning => _listener is not null;
    public int ClientCount => _clients.Count;

    /// <summary>Messaggi per il log (connessioni, comandi rifiutati).</summary>
    public event Action<string>? Log;
    /// <summary>Numero di programmi collegati cambiato.</summary>
    public event Action<int>? ClientsChanged;

    /// <param name="port">0 = porta libera scelta dal sistema (test).</param>
    /// <param name="allowRemote">false = solo 127.0.0.1 (consigliato); true = tutte le interfacce.</param>
    public void Start(int port = 4532, bool allowRemote = false)
    {
        if (_listener is not null) throw new InvalidOperationException("Server rigctld già avviato.");
        var listener = new TcpListener(allowRemote ? IPAddress.Any : IPAddress.Loopback, port);
        listener.Start();
        _listener = listener;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _acceptTask = Task.Run(() => AcceptLoopAsync(listener, token));
        Log?.Invoke($"Server rigctld attivo su {(allowRemote ? "0.0.0.0" : "127.0.0.1")}:{Port}");
    }

    public async Task StopAsync()
    {
        var listener = _listener;
        if (listener is null) return;
        _listener = null;
        _cts?.Cancel();
        try { listener.Stop(); } catch { }
        foreach (var c in _clients.Values) { try { c.Dispose(); } catch { } }
        if (_acceptTask is not null)
        {
            try { await _acceptTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
        }
        _cts?.Dispose();
        _cts = null;
        Log?.Invoke("Server rigctld fermato");
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch { break; }
            tcp.NoDelay = true;
            var id = Interlocked.Increment(ref _nextId);
            _clients[id] = tcp;
            Log?.Invoke($"rigctld: collegato {tcp.Client.RemoteEndPoint}");
            ClientsChanged?.Invoke(_clients.Count);
            _ = Task.Run(() => ServeAsync(id, tcp, ct));
        }
    }

    private async Task ServeAsync(int id, TcpClient tcp, CancellationToken ct)
    {
        try
        {
            var stream = tcp.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null) break;
                var reply = await AnswerAsync(line, ct).ConfigureAwait(false);
                if (reply is null) break;            // quit
                if (reply.Length == 0) continue;
                var bytes = Encoding.ASCII.GetBytes(reply);
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
            }
        }
        catch { /* client scollegato o server fermato */ }
        finally
        {
            _clients.TryRemove(id, out _);
            try { tcp.Dispose(); } catch { }
            Log?.Invoke("rigctld: scollegato");
            ClientsChanged?.Invoke(_clients.Count);
        }
    }

    /// <summary>Risposta nel formato rigctld; null = chiudere la connessione; "" = nessuna risposta.</summary>
    public async Task<string?> AnswerAsync(string rawLine, CancellationToken ct = default)
    {
        var line = rawLine.Trim();
        if (line.Length == 0) return "";
        // risposta estesa (+, ;, |, ,): rispondiamo nel formato normale, come NBMODES
        if (line[0] is '+' or ';' or '|' or ',') line = line[1..].Trim();
        if (line.Length == 0) return "";

        var tok = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var cmd = tok[0];
        if (cmd.StartsWith('\\')) cmd = cmd[1..];
        if (LongNames.TryGetValue(cmd, out var shortName)) cmd = shortName;
        tok.RemoveAt(0);

        // con «--vfo» i programmi mettono il VFO come primo argomento
        var vfoArg = tok.Count > 0 && VfoNames.Contains(tok[0])
                     && (cmd is "f" or "F" or "m" or "M" or "t" or "T" or "s" or "i" or "I" or "x" or "X" or "l" or "L" or "u" or "U" or "G"
                         || (cmd == "S" && tok.Count == 3));
        string? vfo = null;
        if (vfoArg) { vfo = tok[0]; tok.RemoveAt(0); }
        string A(int i) => i < tok.Count ? tok[i] : "";

        try
        {
            switch (cmd)
            {
                case "q": case "Q": return null;
                case "dump_state": return DumpState;
                case "chk_vfo": return "0\n";
                case "get_powerstat": return "1\n";
                case "set_powerstat": return Ok;
                case "_": return "Yaesu FT-991A (FT991A-CTRL)\n";
                case "v": return "VFOA\n";
                case "V": return Ok;
                case "get_lock_mode": return "0\n";
                case "set_lock_mode": return Ok;

                case "f":
                    return Inv(await _rig.GetFreqAsync(IsVfoB(vfo) ? 'B' : 'A', ct).ConfigureAwait(false)) + "\n";
                case "F":
                    if (!TryHz(A(0), out var hz)) return Rprt(Ft991Rig.EInval);
                    await _rig.SetFreqAsync(IsVfoB(vfo) ? 'B' : 'A', hz, ct).ConfigureAwait(false);
                    return Ok;

                case "m":
                case "x":
                    return Ft991.ToHamlibMode(await _rig.GetModeAsync(ct).ConfigureAwait(false)) + "\n3000\n";
                case "M":
                case "X":
                {
                    if (A(0) == "?") return "USB LSB CW CWR AM FM RTTY RTTYR PKTLSB PKTUSB PKTFM FMN AMN C4FM\n";
                    var code = Ft991.FromHamlibMode(A(0));
                    if (code is not char c) return Rprt(Ft991Rig.EInval);
                    // il modo vale per il VFO in uso: evitiamo scritture inutili, che sul FT-991A resettano il filtro
                    var current = await _rig.GetModeAsync(ct).ConfigureAwait(false);
                    if (current != c) await _rig.SetModeAsync(c, ct).ConfigureAwait(false);
                    return Ok;
                }

                case "t": return (await _rig.GetPttAsync(ct).ConfigureAwait(false) ? "1" : "0") + "\n";
                case "T":
                    await _rig.SetPttAsync(A(0) is "1" or "2" or "3", ct).ConfigureAwait(false);
                    return Ok;

                case "s":
                    return await _rig.GetSplitAsync(ct).ConfigureAwait(false) ? "1\nVFOB\n" : "0\nVFOA\n";
                case "S":
                    await _rig.SetSplitAsync(A(0) == "1", ct).ConfigureAwait(false);
                    return Ok;
                case "i":
                    return Inv(await _rig.GetFreqAsync('B', ct).ConfigureAwait(false)) + "\n";
                case "I":
                    if (!TryHz(A(0), out var tx)) return Rprt(Ft991Rig.EInval);
                    await _rig.SetFreqAsync('B', tx, ct).ConfigureAwait(false);
                    return Ok;

                case "G":
                    switch (A(0).ToUpperInvariant())
                    {
                        case "CPY": await _rig.SetRawAsync("AB;", ct).ConfigureAwait(false); return Ok;
                        case "XCHG": case "TOGGLE": await _rig.SetRawAsync("SV;", ct).ConfigureAwait(false); return Ok;
                        default: return Rprt(Ft991Rig.ENAvail);
                    }

                case "l": return await GetLevelAsync(A(0).ToUpperInvariant(), ct).ConfigureAwait(false);
                case "L": return await SetLevelAsync(A(0).ToUpperInvariant(), A(1), ct).ConfigureAwait(false);

                case "u":
                    return A(0).ToUpperInvariant() switch
                    {
                        "NB" => await _rig.GetIntAsync("NB0;", "NB0", 1, ct).ConfigureAwait(false) + "\n",
                        "NR" => await _rig.GetIntAsync("NR0;", "NR0", 1, ct).ConfigureAwait(false) + "\n",
                        _ => Rprt(Ft991Rig.ENAvail),
                    };
                case "U":
                {
                    var on = A(1) == "1" ? 1 : 0;
                    switch (A(0).ToUpperInvariant())
                    {
                        case "NB": await _rig.SetRawAsync($"NB0{on};", ct).ConfigureAwait(false); return Ok;
                        case "NR": await _rig.SetRawAsync($"NR0{on};", ct).ConfigureAwait(false); return Ok;
                        default: return Rprt(Ft991Rig.ENAvail);
                    }
                }

                default:
                    Log?.Invoke($"rigctld: comando non gestito «{line}»");
                    return Rprt(-4);   // RIG_ENIMPL
            }
        }
        catch (RigException ex)
        {
            Log?.Invoke($"rigctld: «{line}» → errore {ex.Code}: {ex.Message}");
            return Rprt(ex.Code);
        }
    }

    private async Task<string> GetLevelAsync(string level, CancellationToken ct)
    {
        switch (level)
        {
            case "STRENGTH":
                return Ft991.SMeterDb(await _rig.GetIntAsync("SM0;", "SM0", 3, ct).ConfigureAwait(false)) + "\n";
            case "RAWSTR":
                return await _rig.GetIntAsync("SM0;", "SM0", 3, ct).ConfigureAwait(false) + "\n";
            case "RFPOWER":
                return Inv(await _rig.GetIntAsync("PC;", "PC", 3, ct).ConfigureAwait(false) / 100.0) + "\n";
            case "RFPOWER_METER":
                return Inv(await _rig.GetIntAsync("RM5;", "RM5", 3, ct).ConfigureAwait(false) / 255.0) + "\n";
            case "RFPOWER_METER_WATTS":
                return Inv(Math.Round(Ft991.PowerWatts(await _rig.GetIntAsync("RM5;", "RM5", 3, ct).ConfigureAwait(false)), 1)) + "\n";
            case "SWR":
                return Inv(Math.Round(Ft991.SwrRatio(await _rig.GetIntAsync("RM6;", "RM6", 3, ct).ConfigureAwait(false)), 2)) + "\n";
            case "ALC":
                return Inv(await _rig.GetIntAsync("RM4;", "RM4", 3, ct).ConfigureAwait(false) / 255.0) + "\n";
            case "AF":
                return Inv(await _rig.GetIntAsync("AG0;", "AG0", 0, ct).ConfigureAwait(false) / 255.0) + "\n";
            case "RF":
                return Inv(await _rig.GetIntAsync("RG0;", "RG0", 0, ct).ConfigureAwait(false) / 255.0) + "\n";
            case "SQL":
                return Inv(await _rig.GetIntAsync("SQ0;", "SQ0", 0, ct).ConfigureAwait(false) / 100.0) + "\n";
            case "MICGAIN":
                return Inv(await _rig.GetIntAsync("MG;", "MG", 0, ct).ConfigureAwait(false) / 100.0) + "\n";
            case "KEYSPD":
                return await _rig.GetIntAsync("KS;", "KS", 0, ct).ConfigureAwait(false) + "\n";
            default:
                return Rprt(Ft991Rig.ENAvail);
        }
    }

    private async Task<string> SetLevelAsync(string level, string value, CancellationToken ct)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return Rprt(Ft991Rig.EInval);
        string? command = level switch
        {
            "RFPOWER" => $"PC{Math.Clamp((int)Math.Round(v * 100), 5, 100):D3};",
            "AF" => $"AG0{Math.Clamp((int)Math.Round(v * 255), 0, 255):D3};",
            "RF" => $"RG0{Math.Clamp((int)Math.Round(v * 255), 0, 255):D3};",
            "SQL" => $"SQ0{Math.Clamp((int)Math.Round(v * 100), 0, 100):D3};",
            "MICGAIN" => $"MG{Math.Clamp((int)Math.Round(v * 100), 0, 100):D3};",
            "KEYSPD" => $"KS{Math.Clamp((int)Math.Round(v), 4, 60):D3};",
            _ => null,
        };
        if (command is null) return Rprt(Ft991Rig.ENAvail);
        await _rig.SetRawAsync(command, ct).ConfigureAwait(false);
        return Ok;
    }

    private static bool IsVfoB(string? vfo) =>
        vfo is not null && (vfo.Equals("VFOB", StringComparison.OrdinalIgnoreCase) || vfo.Equals("Sub", StringComparison.OrdinalIgnoreCase)
                            || vfo.Equals("TX", StringComparison.OrdinalIgnoreCase) || vfo.Equals("MainB", StringComparison.OrdinalIgnoreCase));

    private static bool TryHz(string text, out long hz)
    {
        hz = 0;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) || f <= 0) return false;
        hz = (long)Math.Round(f);
        return true;
    }

    private static string Rprt(int code) => $"RPRT {code}\n";
    private static string Inv(double v) => v.ToString(CultureInfo.InvariantCulture);
    private static string Inv(long v) => v.ToString(CultureInfo.InvariantCulture);
}
