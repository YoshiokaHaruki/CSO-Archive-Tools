using System.Windows;
using System.Windows.Threading;

namespace Csopak.Wpf;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (!Environment.GetCommandLineArgs().Contains("--startup-smoke"))
            MessageBox.Show($"CSO PAK could not start or continue:\n\n{e.Exception}",
                "CSO PAK error", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
        Current.Shutdown(1);
    }
}
