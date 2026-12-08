using System.Windows;

namespace FT991A.Ctrl;

/// <summary>Finestra CW indipendente (segnaposto): audio USB, waterfall e decoder arriveranno
/// dal decoder di IP-TRX-CTRL. Lavorerà sull'audio, mai sulla porta CAT; il QSY passerà dal CatController.</summary>
public partial class CwWindow : Window
{
    public CwWindow() => InitializeComponent();

    private void AudioSettings_Click(object sender, RoutedEventArgs e) =>
        MessageBox.Show(this, "La selezione del dispositivo audio USB della FT-991A arriverà nella prossima fase.", "Audio CW");
}
