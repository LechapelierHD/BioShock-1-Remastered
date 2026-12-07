using System.Windows;

namespace Bs1.AP.Client;

public partial class App : Application
{
    Mutex? _mutex;

    public static string[] LaunchArgs { get; private set; } = [];

    void OnStart(object sender, StartupEventArgs e)
    {
        LaunchArgs = e.Args;
        /* Les plantages du client sont notés pour le prochain rapport de bug (sans les masquer). */
        DispatcherUnhandledException += (_, args) => ReportStore.LogCrash(args.Exception);
        Lang.Use(Prefs.Load().Language);
        _mutex = new Mutex(true, @"Local\Bs1.AP.Client", out var created);
        if (!created)
        {
            _mutex.Dispose();
            _mutex = null;
            MessageBox.Show(
                Lang.T("Le client BioShock Remastered est déjà ouvert."),
                "BioShock Remastered",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        new MainWindow().Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_mutex != null)
        {
            _mutex.ReleaseMutex();
            _mutex.Dispose();
        }
        base.OnExit(e);
    }
}
