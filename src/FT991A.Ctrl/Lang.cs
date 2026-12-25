using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace FT991A.Ctrl;

/// <summary>
/// Traduzione dell'interfaccia (logica ripresa da YA-PING). L'italiano è la lingua di partenza: le chiavi sono i testi italiani.
/// File lingue/&lt;codice&gt;.txt incorporati nell'exe (UTF-8): una voce per riga, &lt;chiave italiana&gt;&lt;TAB&gt;&lt;traduzione&gt;,
/// «\n» letterale per l'a capo, # = commento. Voce o file mancante: si mostra il testo italiano.
/// La traduzione avviene solo al momento di mostrare: log su file, CSV, comandi CAT e rigctld restano in italiano.
/// Questo file non usa WPF: lo compilano anche i test.
/// </summary>
public static class Lang
{
    /// <summary>Codice, nome nella lingua stessa, cultura per numeri e date.</summary>
    public static readonly (string Code, string Name, string Culture)[] Languages =
    {
        ("it", "Italiano", "it-IT"), ("en", "English", "en-GB"), ("de", "Deutsch", "de-DE"), ("fr", "Français", "fr-FR"),
        ("es", "Español", "es-ES"), ("pt", "Português (Portugal)", "pt-PT"), ("pt-br", "Português (Brasil)", "pt-BR"),
        ("nl", "Nederlands", "nl-NL"), ("sv", "Svenska", "sv-SE"), ("nb", "Norsk (bokmål)", "nb-NO"), ("da", "Dansk", "da-DK"),
        ("is", "Íslenska", "is-IS"), ("et", "Eesti", "et-EE"), ("lv", "Latviešu", "lv-LV"), ("lt", "Lietuvių", "lt-LT"),
        ("pl", "Polski", "pl-PL"), ("cs", "Čeština", "cs-CZ"), ("hu", "Magyar", "hu-HU"), ("ro", "Română", "ro-RO"),
        ("el", "Ελληνικά", "el-GR"), ("ru", "Русский", "ru-RU"), ("uk", "Українська", "uk-UA"), ("tr", "Türkçe", "tr-TR"),
        ("af", "Afrikaans", "af-ZA"), ("ar", "العربية", "ar-EG"), ("he", "עברית", "he-IL"), ("ur", "اردو", "ur-PK"),
        ("hi", "हिन्दी", "hi-IN"), ("bn", "বাংলা", "bn-BD"), ("th", "ไทย", "th-TH"), ("id", "Bahasa Indonesia", "id-ID"),
        ("tl", "Tagalog", "fil-PH"), ("zh", "中文 (简体)", "zh-CN"), ("zh-tw", "中文 (繁體)", "zh-TW"), ("ja", "日本語", "ja-JP"),
        ("ko", "한국어", "ko-KR"), ("sk", "Slovenčina", "sk-SK"), ("sl", "Slovenščina", "sl-SI"),
    };

    // il dizionario viene sostituito per intero (lettura sicura anche dai thread secondari)
    private static Dictionary<string, string> _map = new(StringComparer.Ordinal);
    private static CultureInfo? _culture;

    public static string Code { get; private set; } = "it";

    /// <summary>Lingue che si scrivono da destra a sinistra (la finestra non viene specchiata).</summary>
    public static bool IsRtl => Code is "ar" or "he" or "ur";

    /// <summary>Cultura per i numeri dei testi mostrati. In italiano resta quella di Windows, come prima delle traduzioni.
    /// La cultura del programma non si cambia: da quella dipendono nomi dei file, log e comandi.</summary>
    public static CultureInfo Culture => _culture ?? CultureInfo.CurrentCulture;

    /// <summary>La lingua è cambiata: le finestre aperte riscrivono i loro testi.</summary>
    public static event Action? Changed;

    /// <summary>Lingua salvata; al primo avvio quella del sistema, se prevista; altrimenti l'italiano.</summary>
    public static string Resolve(string? saved, CultureInfo? system = null)
    {
        if (Canonical(saved?.Trim()) is string s) return s;
        var ui = system ?? CultureInfo.CurrentUICulture;
        string name = ui.Name, os = ui.TwoLetterISOLanguageName;
        if (name.StartsWith("pt-BR", StringComparison.OrdinalIgnoreCase)) os = "pt-br";
        else if (os == "zh" && (name.Contains("TW") || name.Contains("HK") || name.Contains("MO") || name.Contains("Hant"))) os = "zh-tw";
        else if (os == "fil") os = "tl";
        else if (os is "no" or "nn") os = "nb";
        return Canonical(os) ?? "it";
    }

    private static string? Canonical(string? code)
    {
        foreach (var l in Languages) if (string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase)) return l.Code;
        return null;
    }

    public static void Load(string? code)
    {
        var c = Canonical(code) ?? "it";
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (c != "it")
        {
            using var stream = typeof(Lang).Assembly.GetManifestResourceStream($"lingue.{c}.txt");
            if (stream is not null) map = Parse(new StreamReader(stream, Encoding.UTF8).ReadToEnd());
        }
        _map = map;
        _culture = c == "it" ? null : CultureOf(c);
        Code = c;
        Changed?.Invoke();
    }

    private static CultureInfo? CultureOf(string code)
    {
        try
        {
            var ci = (CultureInfo)CultureInfo.GetCultureInfo(Languages.First(l => l.Code == code).Culture).Clone();
            // .NET scrive le cifre 0-9 in ogni lingua: in arabo i separatori arabi in mezzo a quelle cifre non si leggono
            if (code is "ar" or "ur") ci.NumberFormat = (NumberFormatInfo)CultureInfo.InvariantCulture.NumberFormat.Clone();
            return ci;
        }
        catch (CultureNotFoundException) { return null; }
    }

    public static Dictionary<string, string> Parse(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in text.Split('\n'))
        {
            var l = raw.TrimEnd('\r').TrimStart('\uFEFF');
            if (l.Length == 0 || l[0] == '#') continue;
            var tab = l.IndexOf('\t');
            if (tab <= 0) continue;
            var value = Unescape(l[(tab + 1)..]);
            if (value.Trim().Length > 0) map[Unescape(l[..tab])] = value;   // traduzione vuota: resta l'italiano
        }
        return map;
    }

    private static string Unescape(string s) => s.Replace("\\n", "\n");

    /// <summary>Testo tradotto, o l'italiano se manca la traduzione.</summary>
    public static string T(string it) => _map.TryGetValue(it, out var t) ? t : it;

    /// <summary>Messaggio da mostrare: chiave italiana con segnaposto {0}, {1:0}…; si legge in italiano (log) o nella lingua scelta.</summary>
    public static Txt M(string key, params object?[] args) => new(key, args);

    /// <summary>Messaggio di un'eccezione: in italiano così com'è, nella lingua scelta se è uno di quelli delle librerie FT991A.</summary>
    public static Txt E(Exception ex) => new("{0}", ex);

    /// <summary>Testo già composto da FT991A.Cat o FT991A.Cw (stato, evento): in italiano per il log, tradotto per lo schermo.</summary>
    public static Txt L(string it) => new("{0}", new LibraryMessage(it));

    internal sealed record LibraryMessage(string It);

    // ------------------------------------------------------------------ messaggi delle librerie FT991A.Cat e FT991A.Cw

    /// <summary>Messaggi composti dalle librerie, che non conoscono le lingue. Dal più specifico al più generico.</summary>
    public static readonly string[] LibraryMessages =
    {
        "CAT già connesso.",
        "CAT non connesso.",
        "CAT disconnesso.",
        "Comando CAT vuoto.",
        "Inviare un solo comando CAT per volta.",
        "Il comando CAT deve contenere solo caratteri ASCII stampabili.",
        "Lettura seriale interrotta: {0}",
        "RX byte non validi: {0}  (baud rate diverso dal menu 031?)",
        "?;  (comando precedente rifiutato dalla radio)",
        "?;  (la radio ha rifiutato {0})",
        "{0}  (non richiesto, scartato)",
        "{0}  (inatteso per {1}, scartato)",
        "Scrittura di {0} bloccata: con handshake RTS/CTS la radio non dà il consenso (menu 033?).",
        "Scrittura seriale fallita: {0}",
        "La radio ha rifiutato {0}",
        "Timeout: nessuna risposta a {0} entro {1} ms",
        "Nessuna risposta a {0}",
        "Errore interno CAT: {0}",
        "Frequenza fuori gamma: {0} Hz",
        "Risposta non valida a {0}: {1}",
        "Porta aperta: {0}",
        "{0} · nessun handshake, RTS basso",
        "Porta chiusa.",
        "Ponte CAT attivo su {0} · PTT da {1}",
        "Ponte CAT attivo su {0}",
        "Ponte CAT su {0} fermato",
        "Ponte {0}: lettura interrotta ({1})",
        "Ponte {0}: scrittura fallita ({1})",
        "Ponte {0}: PTT {1} da {2}",
        "Ponte {0}: {1} → {2}",
        "Server rigctld attivo su {0}",
        "Server rigctld fermato",
        "rigctld: collegato {0}",
        "rigctld: scollegato",
        "rigctld: comando non gestito «{0}»",
        "rigctld: «{0}» → errore {1}: {2}",
        "CONFRONTO ISTANTANEE:\n{0}",
        "Nessuna differenza: il valore modificato non è leggibile con EX001-153 né con i livelli interrogati.",
        "Audio non collegato",
        "Audio fermo",
        "Scegli la scheda audio nelle Impostazioni",
        "«{0}» ({1}) non trovata: riprovo ogni 3 s",
        "Il dispositivo «{0}» ({1}) non si apre: {2}. Prova un altro driver.",
        "Nessun audio da «{0}» da 2 s",
        "{0} (riprovo ogni 3 s)",
        "{0}: riprovo ogni 3 s",
        "Audio SATURO: abbassa il menu 073 DATA OUT LEVEL",
        "Audio muto (solo zeri): scheda sbagliata o microfono bloccato dalla privacy di Windows",
        "Audio molto basso (sotto −50 dBFS): alza il menu 073 DATA OUT LEVEL o controlla la scheda",
    };

    private static readonly Lazy<(string Key, Regex Pattern)[]> Patterns = new(() => LibraryMessages
        .Where(k => k.Contains("{0}", StringComparison.Ordinal))
        .Select(k => (k, new Regex("^" + Regex.Replace(Regex.Escape(k), @"\\\{\d+}", "(.*?)") + "$",
            RegexOptions.Singleline | RegexOptions.CultureInvariant))).ToArray());

    /// <summary>Traduce un testo italiano già composto da una libreria (stato dell'audio, eccezione CAT, riga del log).
    /// Un testo sconosciuto, per esempio un errore di Windows, resta com'è.</summary>
    public static string Message(string? it)
    {
        if (string.IsNullOrEmpty(it) || Code == "it") return it ?? "";
        if (_map.TryGetValue(it, out var whole)) return whole;
        var param = it.IndexOf(" (Parameter '", StringComparison.Ordinal);     // aggiunta di .NET ad ArgumentException
        if (param > 0) return Message(it[..param]);
        foreach (var (key, pattern) in Patterns.Value)
        {
            var m = pattern.Match(it);
            if (!m.Success) continue;
            // i pezzi possono essere a loro volta messaggi («Nessun audio…: riprovo ogni 3 s»)
            return M(key, m.Groups.Cast<Group>().Skip(1).Select(g => (object?)Message(g.Value)).ToArray()).Local;
        }
        return it;
    }
}

/// <summary>Testo dell'interfaccia: chiave italiana più valori. Gli argomenti possono essere altri Txt o eccezioni.</summary>
public sealed class Txt
{
    public static readonly Txt Empty = new("");

    private readonly object?[] _args;
    public string Key { get; }

    public Txt(string key, params object?[] args) { Key = key; _args = args; }

    /// <summary>In italiano, per i log.</summary>
    public string It => Compose(Key, CultureInfo.CurrentCulture, a => a switch { Txt t => t.It, Exception e => e.Message, Lang.LibraryMessage l => l.It, _ => a })!;

    /// <summary>Nella lingua scelta, per lo schermo.</summary>
    public string Local =>
        Compose(Lang.T(Key), Lang.Culture, LocalArg)
        ?? Compose(Key, Lang.Culture, LocalArg)!;       // traduzione con segnaposto sbagliati: si usa l'italiano

    public override string ToString() => Local;

    private static object? LocalArg(object? a) => a switch
    {
        Txt t => t.Local,
        Exception e => Lang.Message(e.Message),
        Lang.LibraryMessage l => Lang.Message(l.It),
        _ => a,
    };

    private string? Compose(string format, CultureInfo culture, Func<object?, object?> arg)
    {
        if (_args.Length == 0) return format;
        try { return string.Format(culture, format, _args.Select(arg).ToArray()); }
        catch (FormatException) when (!ReferenceEquals(format, Key)) { return null; }
    }
}
