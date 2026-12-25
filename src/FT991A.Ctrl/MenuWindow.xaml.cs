using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using FT991A.Ctrl.Cat;

namespace FT991A.Ctrl;

/// <summary>Riga della tabella menu.</summary>
public sealed class MenuRow : INotifyPropertyChanged
{
    public MenuRow(MenuItem item) => Item = item;

    public MenuItem Item { get; }
    public string NumberText => Item.Number.ToString("D3");
    public string Name => Item.Name;
    public string Values => Item.Values;

    private string? _raw, _previous;
    private bool _changed, _failed;

    public string? Raw { get => _raw; private set => Set(ref _raw, value); }
    public string? Previous { get => _previous; private set => Set(ref _previous, value); }
    public bool Changed { get => _changed; private set => Set(ref _changed, value); }
    public bool Failed { get => _failed; private set => Set(ref _failed, value); }
    public string Value => _failed ? Ui.Show(Lang.M(NoReply)) : Item.Decode(_raw);
    /// <summary>Valore per la tabella copiata o salvata: sempre in italiano, come le intestazioni.</summary>
    public string ValueIt => _failed ? NoReply : Item.Decode(_raw);
    private const string NoReply = "nessuna risposta";

    /// <summary>Registra una nuova lettura; null = nessuna risposta.</summary>
    public void Update(string? raw)
    {
        if (raw is null) { Failed = true; OnChanged(nameof(Value)); return; }
        var hadValue = _raw is not null;
        Previous = hadValue ? _raw : null;
        Changed = hadValue && _raw != raw;
        Failed = false;
        Raw = raw;
        OnChanged(nameof(Value));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));
    private void Set<T>(ref T field, T value, [CallerMemberName] string? n = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnChanged(n);
    }
}

/// <summary>Finestra di sola lettura dei menu EX001–153. Non invia mai comandi di scrittura EX.</summary>
public partial class MenuWindow : Window
{
    private static readonly TimeSpan ItemTimeout = TimeSpan.FromMilliseconds(500);
    private readonly CatController _cat;
    private readonly List<MenuRow> _rows = Ft991Menu.Items.Select(i => new MenuRow(i)).ToList();
    private readonly ICollectionView _view;
    private CancellationTokenSource? _cts;

    public MenuWindow(CatController cat)
    {
        InitializeComponent();
        Ui.Attach(this, () => _view?.Refresh());
        _cat = cat;
        _view = CollectionViewSource.GetDefaultView(_rows);
        _view.Filter = Matches;
        Grid.ItemsSource = _view;
        Closed += (_, _) => _cts?.Cancel();
    }

    private bool Matches(object o)
    {
        var r = (MenuRow)o;
        if (OnlyChanged.IsChecked == true && !r.Changed) return false;
        var f = FilterBox.Text.Trim();
        if (f.Length == 0) return true;
        return r.NumberText.Contains(f, StringComparison.OrdinalIgnoreCase)
            || r.Name.Contains(f, StringComparison.OrdinalIgnoreCase)
            || r.Value.Contains(f, StringComparison.OrdinalIgnoreCase)
            || r.Values.Contains(f, StringComparison.OrdinalIgnoreCase);
    }

    private void Filter_Changed(object sender, RoutedEventArgs e) => _view.Refresh();

    /// <summary>Lettura di una voce: valore grezzo, oppure null se la radio non risponde o rifiuta.</summary>
    private async Task<string?> ReadOneAsync(MenuItem item, CancellationToken ct)
    {
        try { return item.RawValue(await _cat.QueryAsync(item.ReadCommand, ItemTimeout, ct)); }
        catch (TimeoutException) { return null; }
        catch (CatException) when (_cat.IsConnected) { return null; }
    }

    private async void Read_Click(object sender, RoutedEventArgs e)
    {
        if (!_cat.IsConnected) { Ui.Set(Status, Lang.M("Radio non collegata.")); return; }
        _cts = new CancellationTokenSource();
        ReadButton.IsEnabled = false; StopButton.IsEnabled = true;
        int ok = 0, failed = 0, changed = 0;
        try
        {
            foreach (var row in _rows)
            {
                Ui.Set(Status, Lang.M("Lettura EX{0}… ({1}/153)", row.NumberText, row.Item.Number));
                var raw = await ReadOneAsync(row.Item, _cts.Token);
                row.Update(raw);
                if (raw is null) failed++; else ok++;
                if (row.Changed) changed++;
            }
            Ui.Set(Status, Lang.M("Letti {0}/153 · senza risposta {1} · cambiati {2} rispetto alla lettura precedente · {3:HH:mm:ss}", ok, failed, changed, DateTime.Now));
        }
        catch (OperationCanceledException) { Ui.Set(Status, Lang.M("Lettura interrotta ({0} letti).", ok)); }
        catch (Exception ex) { Ui.Set(Status, Lang.M("Lettura interrotta: {0}", ex)); }
        finally
        {
            ReadButton.IsEnabled = true; StopButton.IsEnabled = false;
            _cts.Dispose(); _cts = null;
            _view.Refresh();
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private async void Grid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Grid.SelectedItem is not MenuRow row || !_cat.IsConnected || _cts is not null) return;
        row.Update(await ReadOneAsync(row.Item, CancellationToken.None));
        var read = $"EX{row.NumberText} {row.Name}: {row.Value}";
        Ui.Set(Status, row.Changed ? Lang.M("{0} (prima {1})", read, row.Previous) : Lang.M("{0}", read));
    }

    private string Tsv()
    {
        var sb = new StringBuilder("N.\tVoce\tValore\tGrezzo\tPrima\tValori ammessi\r\n");
        foreach (MenuRow r in _view)
            sb.Append(r.NumberText).Append('\t').Append(r.Name).Append('\t').Append(r.ValueIt).Append('\t')
              .Append(r.Raw).Append('\t').Append(r.Previous).Append('\t').Append(r.Values).Append("\r\n");
        return sb.ToString();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(Tsv());
        Ui.Set(Status, Lang.M("Tabella copiata negli appunti."));
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"FT991A-menu-{DateTime.Now:yyyyMMdd-HHmm}.tsv",
            Filter = $"{Lang.T("Testo separato da tabulazioni")} (*.tsv)|*.tsv|{Lang.T("Tutti i file")}|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;
        File.WriteAllText(dlg.FileName, Tsv(), Encoding.UTF8);
        Ui.Set(Status, Lang.M("Salvato in {0}", dlg.FileName));
    }
}
