using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace Twindro;

public partial class App : Application
{
    Window? _window;

    /// <summary>The running main window; the second-launch hand-over (Program.cs) shows it.</summary>
    internal static MainWindow? Main { get; private set; }

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var win = new MainWindow();
        _window = win;
        Main = win;
        // Started by Windows at sign-in: only the notification area icon, no window.
        if (!StartedHidden()) win.Activate();
    }

    static bool StartedHidden()
    {
        try
        {
            if (AppInstance.GetCurrent().GetActivatedEventArgs().Kind == ExtendedActivationKind.StartupTask) return true;
        }
        catch { /* fall through to the command line */ }
        return Environment.GetCommandLineArgs().Skip(1).Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Another copy was started and handed over to this one (runs on a background thread).</summary>
    internal static void OnRedirectedActivation(object? sender, AppActivationArguments e) => Main?.OnRedirected(e);
}
