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
        Services.Dialogs.Error("Unexpected error", e.Exception.Message, e.Exception.ToString());
        e.Handled = true;
    }
}
