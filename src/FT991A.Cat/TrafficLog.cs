namespace FT991A.Ctrl.Cat;

/// <summary>Memoria circolare del traffico CAT, consultabile dalla finestra Log anche dopo l'apertura.</summary>
public sealed class TrafficLog
{
    private readonly object _lock = new();
    private readonly Queue<CatTraffic> _items = new();
    public int Capacity { get; } = 5000;
    public event Action<CatTraffic>? Added;

    public void Add(CatTraffic item)
    {
        lock (_lock)
        {
            _items.Enqueue(item);
            while (_items.Count > Capacity) _items.Dequeue();
        }
        Added?.Invoke(item);
    }

    public CatTraffic[] Snapshot() { lock (_lock) return _items.ToArray(); }

    public void Clear() { lock (_lock) _items.Clear(); }

    public static string Format(CatTraffic t)
    {
        var tag = t.Kind switch
        {
            CatTrafficKind.Tx => "TX ",
            CatTrafficKind.Rx => "RX ",
            CatTrafficKind.Error => "ERR",
            _ => "---",
        };
        return $"{t.Time:HH:mm:ss.fff}  {tag}  {t.Text}";
    }
}
