using System.IO.Ports;
using System.Text;

namespace FT991A.Ctrl.Cat;

/// <summary>
/// Canale di byte verso la radio. In produzione è la porta seriale (<see cref="SerialPortTransport"/>);
/// nei test è il simulatore del FT-991A. Il CatController ne è l'unico utilizzatore.
/// Contratto, uguale a quello di <see cref="SerialPort"/>:
/// - <see cref="Read"/> blocca al massimo per il ReadTimeout e poi solleva <see cref="TimeoutException"/>;
///   restituisce almeno 1 byte; solleva IOException/InvalidOperationException se il canale è chiuso o perso.
/// - <see cref="Write"/> solleva <see cref="TimeoutException"/> se la scrittura resta bloccata (handshake).
/// </summary>
public interface ICatTransport : IDisposable
{
    /// <summary>Nome breve (es. "COM5" o "SIM").</summary>
    string Name { get; }
    /// <summary>Descrizione per il log (baud, framing, handshake).</summary>
    string Description { get; }
    void Open();
    void DiscardBuffers();
    int Read(byte[] buffer, int offset, int count);
    void Write(byte[] buffer, int offset, int count);
    void Close();
}

/// <summary>Porta seriale reale verso il FT-991A (8N2, come Hamlib).</summary>
public sealed class SerialPortTransport : ICatTransport
{
    private readonly SerialPort _port;
    private readonly bool _rtsCts;

    /// <param name="rtsCts">true = handshake hardware RTS/CTS (menu 033 CAT RTS = ENABLE, default Hamlib);
    /// false = nessun handshake, RTS basso (menu 033 = DISABLE).</param>
    public SerialPortTransport(string portName, int baudRate, bool rtsCts)
    {
        _rtsCts = rtsCts;
        _port = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.Two)
        {
            Handshake = rtsCts ? Handshake.RequestToSend : Handshake.None,
            ReadTimeout = 100,
            WriteTimeout = 1000,
            Encoding = Encoding.ASCII,
            DtrEnable = false,
        };
        // Senza handshake RTS resta basso già all'apertura; con RTS/CTS la linea è gestita dal driver.
        if (!rtsCts) _port.RtsEnable = false;
    }

    public string Name => _port.PortName;

    public string Description => $"{_port.PortName} · {_port.BaudRate} baud · 8N2 · " +
                                 (_rtsCts ? "handshake RTS/CTS" : "nessun handshake, RTS basso");

    public void Open() => _port.Open();

    public void DiscardBuffers()
    {
        _port.DiscardInBuffer();
        _port.DiscardOutBuffer();
    }

    public int Read(byte[] buffer, int offset, int count) => _port.Read(buffer, offset, count);

    public void Write(byte[] buffer, int offset, int count) => _port.Write(buffer, offset, count);

    public void Close() => _port.Close();

    public void Dispose() => _port.Dispose();
}
