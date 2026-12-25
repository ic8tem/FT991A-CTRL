using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace FT991A.Ctrl;

public partial class App : Application
{
    // Un'istanza per utente: due copie si contenderebbero la COM, la porta rigctld e i ponti com0com.
    private const string MutexName = @"Local\FT991A-CTRL.single-instance";
    private Mutex? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        Lang.Load(Lang.Resolve(AppSettings.Load().Language));
        _instance = new Mutex(initiallyOwned: true, MutexName, out var first);
        if (!first)
        {
            _instance.Dispose();
            _instance = null;
            MessageBox.Show(Ui.Show(Lang.M("È già aperta una sessione di FT991A-CTRL: mi chiudo.")), "FT991A-CTRL",
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(1);
            return;
        }

        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, a) => FileLog.Crash(a.ExceptionObject as Exception);

        base.OnStartup(e);
        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var path = FileLog.Crash(e.Exception);
        MessageBox.Show(Ui.Show(Lang.M("Errore imprevisto: {0}\n\nDettagli salvati in:\n{1}", e.Exception, path)), "FT991A-CTRL",
            MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        FileLog.Shared?.Dispose();
        FileLog.Errors?.Dispose();
        if (_instance is not null) { _instance.ReleaseMutex(); _instance.Dispose(); }
        base.OnExit(e);
    }
}
