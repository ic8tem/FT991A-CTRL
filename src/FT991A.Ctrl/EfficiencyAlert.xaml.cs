using System.Windows;
using FT991A.Ctrl.Cat;

namespace FT991A.Ctrl;

/// <summary>Avviso di efficienza del finale sotto il 20%. Finestra non modale: non blocca PTT e comandi.</summary>
public partial class EfficiencyAlert : Window
{
    public bool HistoryRequested { get; private set; }
    public bool Mute => MuteBox.IsChecked == true;

    public EfficiencyAlert(double percent, double watts)
    {
        InitializeComponent();
        Head.Text = $"Efficienza RF {percent:0}%";
        Body.Text = $"Il finale rende meno del {EfficiencyMeter.AlarmPercent:0}% con {watts:0} W in uscita (di solito sta fra il 30 e il 67%).\n\n" +
                    "Controlla ROS e antenna, tensione di alimentazione, banda e accordatore. " +
                    "Se si ripete con un carico fittizio, fai controllare il finale.";
    }

    private void History_Click(object sender, RoutedEventArgs e) { HistoryRequested = true; Close(); }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
