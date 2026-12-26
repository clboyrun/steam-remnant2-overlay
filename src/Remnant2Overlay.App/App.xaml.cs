using System.IO;
using System.Windows;
using Remnant2Overlay.SaveReader;

namespace Remnant2Overlay.App;

public partial class App : Application
{
    private static string ErrorLog => Path.Combine(Settings.DataDir, "error.log");

    private readonly HashSet<string> _shownErrors = [];
    private EventWaitHandle? _showRequest;

    public App()
    {
        DispatcherUnhandledException += (_, e) =>
        {
            e.Handled = true;
            Report(e.Exception);
            // Without a window there's nothing left to use, and the process would keep running unseen.
            if (MainWindow is not { IsLoaded: true }) Shutdown(1);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log((Exception)e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => Log(e.Exception);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // Starting it while a copy is running brings that copy's window up instead of opening a second one.
        _showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, "Remnant2Overlay.Show", out bool first);
        if (!first)
        {
            _showRequest.Set();
            Environment.Exit(0);
        }
        ThreadPool.RegisterWaitForSingleObject(_showRequest,
            (_, _) => Dispatcher.BeginInvoke(() => (MainWindow as MainWindow)?.BringUp()), null, Timeout.Infinite, executeOnlyOnce: false);
        base.OnStartup(e);
    }

    /// <summary>Logs an error and shows it, once for each error so a repeating one doesn't fill the screen.</summary>
    private void Report(Exception e)
    {
        Log(e);
        string message = e.GetBaseException().Message;
        if (_shownErrors.Add(message))
            MessageBox.Show($"Something went wrong:\n\n{message}\n\nThe details are in:\n{ErrorLog}",
                "Remnant 2 Overlay", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private static void Log(Exception e)
    {
        try
        {
            Directory.CreateDirectory(Settings.DataDir);
            File.AppendAllText(ErrorLog, $"{DateTime.Now:u} {e}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception logError)
        {
            System.Diagnostics.Debug.WriteLine($"Could not write {ErrorLog}: {logError.Message}");
        }
    }

    public static string CategoryLabel(ItemCategory? category) => category switch
    {
        ItemCategory.Weapon => "Weapon",
        ItemCategory.WeaponMod => "Mod",
        ItemCategory.Head => "Helm",
        ItemCategory.Body => "Chest",
        ItemCategory.Gloves => "Gloves",
        ItemCategory.Legs => "Legs",
        ItemCategory.Ring => "Ring",
        ItemCategory.Amulet => "Amulet",
        ItemCategory.Mutator => "Mutator",
        ItemCategory.RelicFragment => "Relic fragment",
        ItemCategory.Relic => "Relic",
        ItemCategory.Archetype => "Archetype",
        ItemCategory.Trait => "Trait",
        _ => "Other",
    };
}
