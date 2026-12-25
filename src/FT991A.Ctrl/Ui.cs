using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace FT991A.Ctrl;

/// <summary>
/// Testi delle finestre nella lingua scelta. Lo XAML resta in italiano: <see cref="Attach"/> lo percorre dopo InitializeComponent,
/// ricorda l'originale e mostra la traduzione. I testi messi dal codice passano da <see cref="Set"/>. Quando la lingua cambia
/// le finestre aperte si riscrivono da sole, tranne ciò che nel frattempo il codice ha sostituito con un dato.
/// </summary>
public static class Ui
{
    private sealed class Texts : Dictionary<DependencyProperty, (Txt Text, string Shown)> { }

    private static readonly DependencyProperty TextsProperty =
        DependencyProperty.RegisterAttached("Texts", typeof(Texts), typeof(Ui));

    /// <summary>Da chiamare subito dopo InitializeComponent. changed: ciò che la finestra deve rifare in più quando cambia la lingua.</summary>
    public static void Attach(Window window, Action? changed = null)
    {
        Walk(window, Collect);
        SetFontLanguage(window);
        void OnChanged()
        {
            Walk(window, Refresh);
            SetFontLanguage(window);
            changed?.Invoke();
        }
        Lang.Changed += OnChanged;
        window.Closed += (_, _) => Lang.Changed -= OnChanged;
    }

    public static void Set(TextBlock block, Txt text) => Put(block, TextBlock.TextProperty, text);
    public static void Set(ContentControl control, Txt text) => Put(control, ContentControl.ContentProperty, text);
    public static void Tip(FrameworkElement element, Txt text) => Put(element, FrameworkElement.ToolTipProperty, text);

    /// <summary>Testo per MessageBox, disegni e celle.</summary>
    public static string Show(Txt text) => Show(text.Local);

    /// <summary>Arabo, ebraico e urdu: la finestra non è specchiata, ma ogni riga si legge da destra a sinistra (RLE…PDF).</summary>
    public static string Show(string s) =>
        Lang.IsRtl && s.Any(c => c is >= '\u0590' and <= '\u08FF')
            ? string.Join("\n", s.Split('\n').Select(l => "\u202B" + l + "\u202C"))
            : s;

    // ------------------------------------------------------------------

    private static void Put(DependencyObject o, DependencyProperty p, Txt text)
    {
        if (o.GetValue(TextsProperty) is not Texts texts) o.SetValue(TextsProperty, texts = new Texts());
        var shown = Show(text);
        texts[p] = (text, shown);
        if (!Equals(o.GetValue(p), shown)) o.SetValue(p, shown);
    }

    private static void Collect(DependencyObject o)
    {
        var known = o.GetValue(TextsProperty) as Texts;     // già messo dal codice (per esempio nel costruttore di un controllo)
        foreach (var p in PropertiesOf(o))
            if (known?.ContainsKey(p) != true && o.ReadLocalValue(p) is string s && s.Any(char.IsLetter)) Put(o, p, new Txt(s));
    }

    private static void Refresh(DependencyObject o)
    {
        if (o.GetValue(TextsProperty) is not Texts texts) return;
        foreach (var (p, (text, shown)) in texts.ToArray())
            if (Equals(o.GetValue(p), shown)) Put(o, p, text);
    }

    private static IEnumerable<DependencyProperty> PropertiesOf(DependencyObject o)
    {
        if (o is Window) yield return Window.TitleProperty;
        else if (o is ContentControl) yield return ContentControl.ContentProperty;
        if (o is HeaderedContentControl) yield return HeaderedContentControl.HeaderProperty;
        if (o is TextBlock) yield return TextBlock.TextProperty;
        if (o is DataGridColumn) yield return DataGridColumn.HeaderProperty;
        if (o is FrameworkElement) yield return FrameworkElement.ToolTipProperty;
    }

    private static void Walk(DependencyObject o, Action<DependencyObject> visit)
    {
        visit(o);
        if (o is DataGrid grid) foreach (var c in grid.Columns) visit(c);      // le colonne non stanno nell'albero logico
        foreach (var child in LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>().ToArray()) Walk(child, visit);
    }

    // Gli ideogrammi comuni a cinese e giapponese hanno forme diverse: Windows sceglie il carattere secondo la lingua dell'elemento.
    private static void SetFontLanguage(Window w)
    {
        if (Lang.Code is "zh" or "zh-tw" or "ja" or "ko")
            w.Language = XmlLanguage.GetLanguage(Lang.Languages.First(l => l.Code == Lang.Code).Culture);
        else w.ClearValue(FrameworkElement.LanguageProperty);
    }
}
