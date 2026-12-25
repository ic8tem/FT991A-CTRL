using System.Globalization;
using System.Text.RegularExpressions;
using FT991A.Ctrl;
using FT991A.Ctrl.Cat;
using FT991A.Ctrl.Cw;

namespace FT991A.Cat.Tests;

/// <summary>Traduzioni: file incorporati, ricaduta sull'italiano, messaggi delle librerie tradotti solo a schermo.</summary>
public sealed class LangTests : IDisposable
{
    public LangTests() => Lang.Load("it");
    public void Dispose() => Lang.Load("it");

    public static IEnumerable<object[]> Codes() => Lang.Languages.Where(l => l.Code != "it").Select(l => new object[] { l.Code });

    private static Dictionary<string, string> File(string code)
    {
        using var s = typeof(Lang).Assembly.GetManifestResourceStream($"lingue.{code}.txt");
        Assert.NotNull(s);
        return Lang.Parse(new StreamReader(s!).ReadToEnd());
    }

    [Fact]
    public void TrentottoLingueDistinte()
    {
        Assert.Equal(38, Lang.Languages.Length);
        Assert.Equal(38, Lang.Languages.Select(l => l.Code).Distinct().Count());
        Assert.Equal("it", Lang.Languages[0].Code);
    }

    [Theory, MemberData(nameof(Codes))]
    public void OgniLinguaHaIlFileConSegnapostoValidi(string code)
    {
        var map = File(code);
        Assert.True(map.Count > 300, $"{code}: {map.Count} voci");
        var args = Enumerable.Repeat<object>(1, 10).ToArray();
        foreach (var (key, value) in map)
        {
            if (!key.Contains("{0")) continue;
            Assert.Equal(Slots(key), Slots(value));
            if (!key.Contains("HH:mm")) string.Format(CultureInfo.InvariantCulture, value, args);
        }
        Lang.Load(code);
        Assert.Equal(code, Lang.Code);
        Assert.NotEqual("Impostazioni", Lang.T("FT-991A CTRL — Impostazioni"));
        // ogni messaggio delle librerie viene riconosciuto anche dopo che i valori sono stati inseriti
        foreach (var key in Lang.LibraryMessages.Where(k => k.Contains("{0}")))
        {
            var it = string.Format(key, "FA;", "COM9", "XYZ");
            var shown = Lang.Message(it);
            if (Lang.T(key) != key) Assert.NotEqual(it, shown);     // «Ponte» in portoghese è uguale
            Assert.Contains("FA;", shown);
        }
    }

    private static string Slots(string s) => string.Join(" ", Regex.Matches(s, @"\{\d+(:[^}]*)?\}").Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal));

    [Fact]
    public void TestoNuovoNonTradottoRestaInItaliano()
    {
        Lang.Load("de");
        Assert.Equal("Testo aggiunto domani", Lang.T("Testo aggiunto domani"));
        Assert.Equal("Testo domani con 3 pezzi", Lang.M("Testo domani con {0} pezzi", 3).Local);
        Assert.Equal("Errore di Windows sconosciuto", Lang.Message("Errore di Windows sconosciuto"));
    }

    [Fact]
    public void InItalianoITestiNonCambiano()
    {
        var ex = new InvalidOperationException("La radio ha rifiutato ZZ;");
        var text = Lang.M("Impossibile aprire {0}: {1}  (porta occupata da un altro programma?)", "COM5", ex);
        Assert.Equal("Impossibile aprire COM5: La radio ha rifiutato ZZ;  (porta occupata da un altro programma?)", text.Local);
        Assert.Equal(text.It, text.Local);
        foreach (var m in Lang.LibraryMessages) Assert.Equal(m, Lang.Message(m));
    }

    [Fact]
    public void ISchermiCambianoILogNo()
    {
        Lang.Load("en");
        var ex = new InvalidOperationException("La radio ha rifiutato ZZ;");
        var status = Lang.M("Errore: {0}", Lang.M("Impossibile aprire {0}: {1}  (porta occupata da un altro programma?)", "COM5", ex));
        Assert.Equal("Errore: Impossibile aprire COM5: La radio ha rifiutato ZZ;  (porta occupata da un altro programma?)", status.It);
        Assert.Equal("Error: Cannot open COM5: The radio rejected ZZ;  (port in use by another program?)", status.Local);
    }

    [Fact]
    public async Task MessaggiVeriDelleLibrerie()
    {
        Lang.Load("en");
        await using var cat = new CatController();
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => cat.QueryAsync("FA;"));
        Assert.Equal("CAT non connesso.", ex.Message);
        Assert.Equal("CAT not connected.", Lang.E(ex).Local);
        var empty = await Assert.ThrowsAnyAsync<Exception>(() => cat.QueryAsync(" "));
        Assert.DoesNotContain("vuoto", Lang.E(empty).Local);
        foreach (var level in new[] { AudioLevelState.Clipping, AudioLevelState.Silent, AudioLevelState.Low })
            Assert.StartsWith("Audio ", Lang.Message(LevelMonitor.Describe(level)));
        Assert.Equal("No audio from “USB Audio CODEC” for 2 s: retrying every 3 s",
            Lang.L("Nessun audio da «USB Audio CODEC» da 2 s: riprovo ogni 3 s").Local);
        Assert.Equal("MME · USB Audio CODEC · 48000 Hz", Lang.Message("MME · USB Audio CODEC · 48000 Hz"));
    }

    [Theory]
    [InlineData("sl", "de-DE", "sl")]        // vale la lingua salvata
    [InlineData("PT-BR", "de-DE", "pt-br")]
    [InlineData(null, "sl-SI", "sl")]        // prima volta: quella di Windows
    [InlineData(null, "pt-BR", "pt-br")]
    [InlineData(null, "zh-TW", "zh-tw")]
    [InlineData(null, "zh-CN", "zh")]
    [InlineData(null, "nn-NO", "nb")]
    [InlineData(null, "fil-PH", "tl")]
    [InlineData("xx", "fi-FI", "it")]        // lingua non prevista: italiano
    public void SceltaDellaLingua(string? saved, string system, string expected) =>
        Assert.Equal(expected, Lang.Resolve(saved, CultureInfo.GetCultureInfo(system)));

    [Fact]
    public void LaCulturaDelProgrammaNonCambia()
    {
        var before = CultureInfo.CurrentCulture;
        Lang.Load("th");        // calendario buddista: nei nomi dei file di log cambierebbe l'anno
        Assert.Same(before, CultureInfo.CurrentCulture);
        Lang.Load("ar");
        Assert.Equal("1.5", Lang.M("{0:0.0}", 1.5).Local);
        Lang.Load("de");
        Assert.Equal("1,5", Lang.M("{0:0.0}", 1.5).Local);
    }

    [Fact]
    public void LetturaDelFile()
    {
        var map = Lang.Parse("\uFEFF# commento\r\nCiao\\nmondo\tHello\\nworld\r\nVuota\t \r\nsenza tab\r\n");
        Assert.Equal("Hello\nworld", Assert.Single(map).Value);
        Assert.True(map.ContainsKey("Ciao\nmondo"));
    }
}
