using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using UpdateKit;

namespace Sample.WinUI;

public static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
#if UPDATEKIT_TEST
        AuthenticodeVerifier.AllowUnsignedForTests = true;
#endif
        var helperExit = Updater.TryRunHelper(args, SampleHost.CreateHelperConfig());
        if (helperExit is int exitCode)
        {
            return exitCode;
        }

        var helperConfig = SampleHost.CreateHelperConfig();
        Updater.MarkFirstStartIfRequested(args, helperConfig.SettingsDirectory);
        if (!Has(args, HelperArguments.FirstStartArg) && Updater.TryRollbackOnLaunch(helperConfig))
        {
            return 0;
        }

        var options = LaunchOptions.Parse(args);
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            new App(options);
        });
        return 0;
    }

    private static bool Has(string[] args, string value)
    {
        foreach (var argument in args)
        {
            if (string.Equals(argument, value, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
