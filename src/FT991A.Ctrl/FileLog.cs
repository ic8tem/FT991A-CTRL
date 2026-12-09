using System.IO;
using FT991A.Ctrl.Cat;

namespace FT991A.Ctrl;

/// <summary>File di log del programma in %AppData%\FT991A-CTRL\logs.</summary>
public static class FileLog
{
    public static string Directory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FT991A-CTRL", "logs");

    /// <summary>Scrittore del traffico CAT, creato dalla finestra principale secondo le impostazioni.</summary>
    public static TrafficFileWriter? Shared { get; set; }

    /// <summary>Log verboso dei soli errori (errori-aaaammgg.log), indipendente dal livello del log CAT.</summary>
    public static ErrorFileWriter? Errors { get; set; }

    /// <summary>Segnala un errore al log degli errori (se attivo). source: CAT, Programma, Audio CW, DeepCW, Crash…</summary>
    public static void Error(string source, string message, Exception? ex = null) => Errors?.Report(source, message, ex);

    /// <summary>Salva un errore imprevisto in crash-aaaammgg-hhmmss.txt e restituisce il percorso.</summary>
    public static string Crash(Exception? ex)
    {
        var path = Path.Combine(Directory, $"crash-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            File.WriteAllText(path, $"FT991A-CTRL {AppVersion.Text}\r\n{DateTime.Now:yyyy-MM-dd HH:mm:ss}\r\n\r\n{ex}");
            Shared?.Note("ERRORE IMPREVISTO: " + ex?.Message + "  (dettagli in " + Path.GetFileName(path) + ")");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        try { Errors?.Report("Crash", "Errore imprevisto: " + ex?.Message + "  (anche in " + Path.GetFileName(path) + ")", ex); }
        catch (Exception) { /* il log degli errori non deve aggravare un crash */ }
        return path;
    }
}

/// <summary>Versione del programma (dal campo Version del progetto, o dal tag della release su GitHub).</summary>
public static class AppVersion
{
    public static string Text { get; } = Read();

    private static string Read()
    {
        var info = typeof(AppVersion).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
        if (string.IsNullOrEmpty(info)) return typeof(AppVersion).Assembly.GetName().Version?.ToString(3) ?? "?";
        var plus = info.IndexOf('+');          // "0.2.0+hash del commit": basta la versione
        return plus > 0 ? info[..plus] : info;
    }
}
