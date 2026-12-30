using System.Windows;

namespace FT991A.Ctrl;

/// <summary>Frequenza scritta a mano: clic accanto alle cifre, come in NBMODES.</summary>
public partial class FrequencyDialog : Window
{
    public string Value => Box.Text.Trim();

    public FrequencyDialog(string current)
    {
        InitializeComponent();
        Ui.Attach(this);
        Box.Text = current;
        Loaded += (_, _) => { Box.Focus(); Box.SelectAll(); };
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
