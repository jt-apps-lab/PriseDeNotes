using System.Windows;

namespace PriseDeNotes.Wpf;

public partial class App : Application
{
    private Mutex? _instance;
    private EventWaitHandle? _activate;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // --data <dossier> : travailler sur un autre dossier de notes (essais, clé USB…).
        int option = Array.IndexOf(e.Args, "--data");
        var root = option >= 0 && option + 1 < e.Args.Length ? Path.GetFullPath(e.Args[option + 1])
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PriseDeNotes2");

        // Une seule fenêtre par dossier : deux instances écraseraient mutuellement leurs notes.
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(root.ToUpperInvariant())))[..16];
        _instance = new Mutex(true, @"Local\PriseDeNotes2." + key, out bool first);
        _activate = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PriseDeNotes2.Activer." + key);
        if (!first) { _activate.Set(); Shutdown(); return; }

        DispatcherUnhandledException += (_, x) =>
        {
            Log(root, x.Exception);
            MessageBox.Show("Une erreur inattendue s'est produite :\n" + x.Exception.Message
                + "\n\nL'application continue. Le détail est dans :\n" + Path.Combine(root, "erreurs.log"),
                "Prise de notes", MessageBoxButton.OK, MessageBoxImage.Error);
            x.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, x) => Log(root, x.ExceptionObject);

        MainWindow window;
        try { window = new MainWindow(new NoteStore(root)); }
        catch (Exception x) when (NoteStore.IsIo(x))
        {
            MessageBox.Show("Le dossier des notes est inaccessible :\n" + x.Message, "Prise de notes", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }
        ThreadPool.RegisterWaitForSingleObject(_activate, (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (window.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(window);
            window.Activate();
        }), null, Timeout.Infinite, executeOnlyOnce: false);
        MainWindow = window;
        window.Show();
    }

    private static void Log(string root, object error)
    {
        try
        {
            var log = Path.Combine(root, "erreurs.log");
            if (File.Exists(log) && new FileInfo(log).Length > 1024 * 1024) File.Move(log, log + ".old", overwrite: true);
            File.AppendAllText(log, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {error}\n\n");
        }
        catch (Exception e) when (NoteStore.IsIo(e)) { }
    }
}
