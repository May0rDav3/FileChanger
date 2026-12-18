using System.Windows;
using System.Windows.Threading;

namespace Dv3.FileChanger.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnUnhandled;
        base.OnStartup(e);
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        try
        {
            Services.Dialogs.Error("Unexpected error", e.Exception.Message, e.Exception.ToString());
        }
        catch (Exception inner)
        {
            // The themed dialog itself failed – fall back to the system message box rather than closing the app.
            MessageBox.Show($"{e.Exception.Message}\n\n(The error dialog could not be shown: {inner.Message})",
                "Dv3 FileChanger – unexpected error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
