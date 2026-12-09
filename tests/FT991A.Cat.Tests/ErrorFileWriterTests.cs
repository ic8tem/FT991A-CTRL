using FT991A.Ctrl.Cat;
using Xunit;

namespace FT991A.Cat.Tests;

public class ErrorFileWriterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ft991a-errtest-" + Guid.NewGuid().ToString("N"));
    private DateTime _now = new(2026, 12, 9, 10, 0, 0);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private ErrorFileWriter Make() => new(_dir, keepDays: 30, now: () => _now)
    {
        Header = () => "FT991A-CTRL prova",
        Context = () => "porta COM5 38400",
        RecentTraffic = () => new[] { "10:00:00.000  TX   FA;", "10:00:00.500  ERR  Timeout" },
    };

    private string Text() => File.ReadAllText(Path.Combine(_dir, "errori-20261209.log"));

    [Fact]
    public void Scrive_contesto_eccezione_e_traffico()
    {
        using (var w = Make())
        {
            try { throw new InvalidOperationException("porta chiusa"); }
            catch (Exception ex) { w.Report("CAT", "Errore di prova", ex); }
        }
        var t = Text();
        Assert.Contains("######## Sessione", t);
        Assert.Contains("FT991A-CTRL prova", t);
        Assert.Contains("· CAT · ERRORE", t);
        Assert.Contains("Errore di prova", t);
        Assert.Contains("Contesto: porta COM5 38400", t);
        Assert.Contains("System.InvalidOperationException: porta chiusa", t);
        Assert.Contains("Scrive_contesto_eccezione_e_traffico", t);   // stack
        Assert.Contains("Ultimi 2 frame CAT:", t);
        Assert.Contains("TX   FA;", t);
    }

    [Fact]
    public void Le_ripetizioni_vengono_contate_non_scritte()
    {
        using (var w = Make())
        {
            for (int i = 0; i < 50; i++) { _now = _now.AddMilliseconds(150); w.Report("CAT", $"Timeout: nessuna risposta a FA; entro {500 + i} ms"); }
            Assert.Equal(1, w.Written);
            Assert.Equal(49, w.Suppressed);
            _now = _now.AddSeconds(61);
            w.Report("CAT", "Timeout: nessuna risposta a FA; entro 500 ms");
            Assert.Equal(2, w.Written);
        }
        var t = Text();
        Assert.Contains("si è ripetuto altre 49 volte", t);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(t, "######## Sessione"));
    }

    [Fact]
    public void Alla_chiusura_scrive_le_ripetizioni_pendenti()
    {
        using (var w = Make())
        {
            w.Report("Audio CW", "Nessun audio");
            w.Report("Audio CW", "Nessun audio");
            w.Report("Audio CW", "Nessun audio");
        }
        Assert.Contains("ripetuto altre 2 volte dopo l'ultima voce: Nessun audio", Text());
    }

    [Fact]
    public void Spento_non_scrive_nulla()
    {
        using (var w = Make()) { w.Enabled = false; w.Report("CAT", "x"); }
        Assert.False(File.Exists(Path.Combine(_dir, "errori-20261209.log")));
    }

    [Fact]
    public void Cancella_i_file_piu_vecchi_di_30_giorni()
    {
        Directory.CreateDirectory(_dir);
        var old = Path.Combine(_dir, "errori-20261001.log");
        var recent = Path.Combine(_dir, "errori-20261201.log");
        File.WriteAllText(old, "x");
        File.WriteAllText(recent, "x");
        using (Make()) { }
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
    }

    [Fact]
    public void La_chiave_ignora_le_cifre()
    {
        Assert.Equal(ErrorFileWriter.KeyOf("CAT", "entro 500 ms"), ErrorFileWriter.KeyOf("CAT", "entro 750 ms"));
        Assert.NotEqual(ErrorFileWriter.KeyOf("CAT", "x"), ErrorFileWriter.KeyOf("Audio CW", "x"));
    }
}
