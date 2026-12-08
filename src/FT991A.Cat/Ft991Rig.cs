namespace FT991A.Ctrl.Cat;

/// <summary>Errore che il server rigctld traduce in un codice RPRT di Hamlib.</summary>
public sealed class RigException : Exception
{
    /// <summary>Codice Hamlib negativo (es. -1 EINVAL, -5 ETIMEOUT, -6 EIO, -9 ERJCTED).</summary>
    public int Code { get; }
    public RigException(int code, string message) : base(message) => Code = code;
}

/// <summary>
/// Operazioni di alto livello sul FT-991A, sempre attraverso la coda unica del <see cref="CatController"/>.
/// Usato dal server rigctld e dalla finestra principale (split).
/// </summary>
public sealed class Ft991Rig
{
    public const int EInval = -1, ETimeout = -5, EIo = -6, ERejected = -9, ENAvail = -11;

    private readonly CatController _cat;

    public Ft991Rig(CatController cat) => _cat = cat;

    public CatController Cat => _cat;

    public Task<long> GetFreqAsync(char vfo, CancellationToken ct = default) =>
        Read($"F{vfo};", r => Ft991.ParseLong(r, "F" + vfo), ct);

    public async Task SetFreqAsync(char vfo, long hz, CancellationToken ct = default)
    {
        if (!Ft991.IsValidFrequency(hz)) throw new RigException(EInval, $"Frequenza fuori gamma: {hz} Hz");
        await Write(Ft991.SetFrequency(vfo, hz), ct).ConfigureAwait(false);
    }

    public Task<char> GetModeAsync(CancellationToken ct = default) =>
        Read("MD0;", r => Ft991.ParseChar(r, "MD0"), ct);

    public Task SetModeAsync(char code, CancellationToken ct = default) => Write($"MD0{code};", ct);

    public async Task<bool> GetPttAsync(CancellationToken ct = default) =>
        await Read("TX;", r => Ft991.ParseInt(r, "TX", 1), ct).ConfigureAwait(false) != 0;

    public Task SetPttAsync(bool on, CancellationToken ct = default) => Write(on ? "TX1;" : "TX0;", ct);

    /// <summary>true se la radio trasmette sul VFO B (split attivo).</summary>
    public Task<bool> GetSplitAsync(CancellationToken ct = default) => Read("FT;", Ft991.ParseSplit, ct);

    public Task SetSplitAsync(bool on, CancellationToken ct = default) => Write(on ? Ft991.SplitOn : Ft991.SplitOff, ct);

    /// <summary>Lettura di un livello numerico, es. ("PC", 3) → 0-100.</summary>
    public Task<int> GetIntAsync(string readCommand, string prefix, int digits = 0, CancellationToken ct = default) =>
        Read(readCommand, r => Ft991.ParseInt(r, prefix, digits), ct);

    public Task SetRawAsync(string command, CancellationToken ct = default) => Write(command, ct);

    // ------------------------------------------------------------------

    private async Task<T> Read<T>(string command, Func<string, T?> parse, CancellationToken ct) where T : struct
    {
        string reply;
        try { reply = await _cat.QueryAsync(command, null, ct).ConfigureAwait(false); }
        catch (TimeoutException) { throw new RigException(ETimeout, $"Nessuna risposta a {command}"); }
        catch (CatException ex) { throw new RigException(_cat.IsConnected ? ERejected : EIo, ex.Message); }
        catch (InvalidOperationException) { throw new RigException(EIo, "CAT non connesso"); }
        return parse(reply) ?? throw new RigException(ERejected, $"Risposta non valida a {command}: {reply}");
    }

    private async Task Write(string command, CancellationToken ct)
    {
        try { await _cat.SetAsync(command, ct).ConfigureAwait(false); }
        catch (CatException ex) { throw new RigException(EIo, ex.Message); }
        catch (InvalidOperationException) { throw new RigException(EIo, "CAT non connesso"); }
    }
}
