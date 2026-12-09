using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace FT991A.Ctrl.Cat;

/// <summary>
/// Log verboso dei soli errori: un file al giorno (errori-aaaammgg.log), una voce per errore con
/// contesto (programma, porta, stato della radio), eccezione completa di stack e ultimi frame CAT.
/// Lo stesso errore ripetuto entro <see cref="RepeatWindow"/> viene solo contato e riportato nella voce successiva,
/// così la radio spenta non riempie il disco. Scrittura su thread dedicato: chi chiama non aspetta mai il disco.
/// </summary>
public sealed class ErrorFileWriter : IDisposable
{
    private readonly BlockingCollection<string> _queue = new(boundedCapacity: 2_000);
    private readonly Thread _thread;
    private readonly Func<DateTime> _now;
    private readonly object _lock = new();
    private readonly Dictionary<string, Repeat> _repeats = new();
    private StreamWriter? _writer;
    private DateTime _fileDay;
    private bool _headerWritten;

    private sealed class Repeat { public DateTime Written; public int Skipped; public string Source = ""; public string Message = ""; }

    public ErrorFileWriter(string directory, int keepDays = 30, Func<DateTime>? now = null)
    {
        Directory = directory;
        KeepDays = keepDays;
        _now = now ?? (() => DateTime.Now);
        System.IO.Directory.CreateDirectory(directory);
        Cleanup();
        _thread = new Thread(Run) { IsBackground = true, Name = "Log errori su file" };
        _thread.Start();
    }

    public string Directory { get; }
    public int KeepDays { get; }
    public bool Enabled { get; set; } = true;

    /// <summary>Intestazione scritta una volta per sessione, alla prima voce (versione, sistema, impostazioni).</summary>
    public Func<string>? Header { get; set; }
    /// <summary>Stato al momento dell'errore (porta, collegamento, frequenza, modo…). Chiamato dal thread che segnala.</summary>
    public Func<string>? Context { get; set; }
    /// <summary>Ultime righe del traffico CAT da allegare alla voce.</summary>
    public Func<IEnumerable<string>>? RecentTraffic { get; set; }

    public TimeSpan RepeatWindow { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Voci scritte e voci solo contate (ripetizioni) dall'avvio.</summary>
    public int Written { get; private set; }
    public int Suppressed { get; private set; }

    public string PathFor(DateTime day) => Path.Combine(Directory, $"errori-{day:yyyyMMdd}.log");

    /// <summary>Chiave delle ripetizioni: sorgente + testo con le cifre neutralizzate (tempi, contatori, frequenze).</summary>
    public static string KeyOf(string source, string message)
    {
        var sb = new StringBuilder(source.Length + 1 + Math.Min(message.Length, 80));
        sb.Append(source).Append('|');
        foreach (var c in message.Length > 80 ? message[..80] : message) sb.Append(char.IsDigit(c) ? '#' : c);
        return sb.ToString();
    }

    public void Report(string source, string message, Exception? ex = null)
    {
        if (!Enabled) return;
        var now = _now();
        var key = KeyOf(source, message + (ex is null ? "" : "|" + ex.GetType().FullName));
        int skipped;
        bool header;
        lock (_lock)
        {
            if (_repeats.TryGetValue(key, out var r) && now - r.Written < RepeatWindow)
            {
                r.Skipped++;
                Suppressed++;
                return;
            }
            r ??= _repeats[key] = new Repeat { Source = source, Message = message };
            skipped = r.Skipped;
            r.Skipped = 0;
            r.Written = now;
            header = !_headerWritten;
            _headerWritten = true;
            Written++;
            if (_repeats.Count > 500) Prune(now);
        }

        var sb = new StringBuilder(2048);
        if (header)
        {
            sb.Append("######## Sessione del ").Append(now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).AppendLine();
            AppendSafe(sb, Header);
            sb.AppendLine();
        }
        sb.Append("════ ").Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
          .Append(" · ").Append(source).AppendLine(" · ERRORE");
        sb.AppendLine(message);
        if (skipped > 0)
            sb.Append("(lo stesso errore si è ripetuto altre ").Append(skipped)
              .Append(" volte dalla voce precedente, non scritte)").AppendLine();
        sb.Append("Thread: ").Append(Thread.CurrentThread.Name ?? "#" + Environment.CurrentManagedThreadId).AppendLine();
        AppendSafe(sb, Context, "Contesto: ");
        if (ex is not null)
        {
            sb.AppendLine("Eccezione:");
            sb.AppendLine(ex.ToString());
        }
        if (RecentTraffic is { } traffic)
        {
            try
            {
                var lines = traffic().ToList();
                if (lines.Count > 0)
                {
                    sb.Append("Ultimi ").Append(lines.Count).AppendLine(" frame CAT:");
                    foreach (var l in lines) sb.Append("  ").AppendLine(l);
                }
            }
            catch (Exception e) { sb.Append("(traffico non disponibile: ").Append(e.Message).AppendLine(")"); }
        }
        sb.AppendLine();
        Enqueue(sb.ToString());
    }

    /// <summary>Scrive le ripetizioni ancora da contare (chiusura del programma).</summary>
    public void FlushRepeats()
    {
        var sb = new StringBuilder();
        lock (_lock)
        {
            foreach (var r in _repeats.Values.Where(r => r.Skipped > 0))
            {
                sb.Append("════ ").Append(_now().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
                  .Append(" · ").Append(r.Source).Append(" · ripetuto altre ").Append(r.Skipped)
                  .Append(" volte dopo l'ultima voce: ").AppendLine(r.Message);
                r.Skipped = 0;
            }
        }
        if (sb.Length > 0) Enqueue(sb.AppendLine().ToString());
    }

    private void Prune(DateTime now)
    {
        foreach (var k in _repeats.Where(p => p.Value.Skipped == 0 && now - p.Value.Written >= RepeatWindow).Select(p => p.Key).ToList())
            _repeats.Remove(k);
    }

    private static void AppendSafe(StringBuilder sb, Func<string>? f, string prefix = "")
    {
        if (f is null) return;
        try { var s = f(); if (!string.IsNullOrEmpty(s)) sb.Append(prefix).AppendLine(s); }
        catch (Exception e) { sb.Append(prefix).Append("(non disponibile: ").Append(e.Message).AppendLine(")"); }
    }

    private void Enqueue(string text)
    {
        if (_queue.IsAddingCompleted) return;
        try { _queue.TryAdd(text); } catch (InvalidOperationException) { }
    }

    private void Run()
    {
        foreach (var text in _queue.GetConsumingEnumerable())
        {
            try
            {
                var today = _now().Date;
                if (_writer is null || today != _fileDay)
                {
                    _writer?.Dispose();
                    _fileDay = today;
                    _writer = new StreamWriter(new FileStream(PathFor(today), FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
                        new UTF8Encoding(false));
                }
                _writer.Write(text.Replace("\r\n", "\n").Replace("\n", "\r\n"));
                _writer.Flush();    // gli errori vanno sul disco subito: possono precedere un crash
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        _writer?.Dispose();
        _writer = null;
    }

    private void Cleanup()
    {
        var limit = _now().Date.AddDays(-KeepDays);
        foreach (var file in System.IO.Directory.EnumerateFiles(Directory, "errori-*.log"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (DateTime.TryParseExact(name[7..], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                && day < limit)
            {
                try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }

    public void Dispose()
    {
        if (_queue.IsAddingCompleted) return;
        FlushRepeats();
        _queue.CompleteAdding();
        _thread.Join(TimeSpan.FromSeconds(3));
        _queue.Dispose();
    }
}
