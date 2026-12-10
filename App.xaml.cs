using System.Windows;
using PoE2Modpack.Services;

namespace PoE2Modpack;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        AppLifecycle.WaitForPrevious(e.Args);          // a restarted copy waits here for the old one to finish exiting
        AppLifecycle.ApplyPendingWebDataReset();       // "sign out of all sites" takes effect here, before any browser starts
        base.OnStartup(e);
    }
}
