using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace FT991A.Ctrl.Cat;

/// <summary>Quanto traffico CAT finisce nel file di log.</summary>
public enum FileLogLevel
{
    /// <summary>Nessun file.</summary>
    Off = 0,
    /// <summary>Errori, eventi (porta aperta/chiusa, rigctld, ponti) e frame scartati: file piccoli.</summary>
    Events = 1,
    /// <summary>Tutto il traffico, compreso il polling (circa 7 MB l'ora): per le prove con la radio.</summary>
    All = 2,
}

/// <summary>
/// Scrive il traffico CAT in un file al giorno (cat-aaaammgg.log) da un thread dedicato:
/// chi chiama <see cref="Write"/> non aspetta mai il disco. I file più vecchi di <see cref="KeepDays"/> vengono cancellati.
/// </summary>
public sealed class TrafficFileWriter : IDisposable
{
    private readonly BlockingCollection<string> _queue = new(boundedCapacity: 20_000);
    private readonly Thread _thread;
    private readonly Func<DateTime> _now;
    private StreamWriter? _writer;
    private DateTime _fileDay;

    public TrafficFileWriter(string directory, FileLogLevel level, int keepDays = 14, Func<DateTime>? now = null)
    {
        Directory = directory;
        Level = level;
        KeepDays = keepDays;
        _now = now ?? (() => DateTime.Now);
        System.IO.Directory.CreateDirectory(directory);
        Cleanup();
        _thread = new Thread(Run) { IsBackground = true, Name = "Log CAT su file" };
        _thread.Start();
    }

    public string Directory { get; }
    public FileLogLevel Level { get; set; }
    public int KeepDays { get; }

    /// <summary>Righe perse perché la coda era piena (disco troppo lento).</summary>
    public long Dropped => Interlocked.Read(ref _dropped);
    private long _dropped;

    public string PathFor(DateTime day) => Path.Combine(Directory, $"cat-{day:yyyyMMdd}.log");

    public static bool IsEvent(CatTraffic t) =>
        t.Kind is CatTrafficKind.Error or CatTrafficKind.Info || t.Text.Contains("scartato", StringComparison.Ordinal);

    public void Write(CatTraffic t)
    {
        if (Level == FileLogLevel.Off || (Level == FileLogLevel.Events && !IsEvent(t))) return;
        Enqueue($"{t.Time:yyyy-MM-dd} {TrafficLog.Format(t)}");
    }

    /// <summary>Riga libera (avvio, versione, impostazioni), scritta a qualunque livello tranne Off.</summary>
    public void Note(string text)
    {
        if (Level == FileLogLevel.Off) return;
        Enqueue($"{_now():yyyy-MM-dd HH:mm:ss.fff}  ---  {text}");
    }

    private void Enqueue(string line)
    {
        if (_queue.IsAddingCompleted || !_queue.TryAdd(line)) Interlocked.Increment(ref _dropped);
    }

    private void Run()
    {
        foreach (var line in _queue.GetConsumingEnumerable())
        {
            try
            {
                var today = _now().Date;
                if (_writer is null || today != _fileDay)
                {
                    _writer?.Dispose();
                    _fileDay = today;
                    _writer = new StreamWriter(new FileStream(PathFor(today), FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
                        new UTF8Encoding(false)) { AutoFlush = false };
                }
                _writer.WriteLine(line);
                if (_queue.Count == 0) _writer.Flush();
            }
            catch (IOException) { Interlocked.Increment(ref _dropped); }
            catch (UnauthorizedAccessException) { Interlocked.Increment(ref _dropped); }
        }
        _writer?.Dispose();
        _writer = null;
    }

    private void Cleanup()
    {
        var limit = _now().Date.AddDays(-KeepDays);
        foreach (var file in System.IO.Directory.EnumerateFiles(Directory, "cat-*.log"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (DateTime.TryParseExact(name[4..], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                && day < limit)
            {
                try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>Svuota la coda sul disco e chiude il file.</summary>
    public void Dispose()
    {
        if (_queue.IsAddingCompleted) return;
        _queue.CompleteAdding();
        _thread.Join(TimeSpan.FromSeconds(3));
        _queue.Dispose();
    }
}
