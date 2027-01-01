using UpdateKit;

namespace Sample.WinForms;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var helperExit = Updater.TryRunHelper(args, SampleHost.CreateHelperConfig());
        if (helperExit is int exitCode) return exitCode;
        var helperConfig = SampleHost.CreateHelperConfig();
        Updater.MarkFirstStartIfRequested(args, helperConfig.SettingsDirectory);
        if (!Has(args, HelperArguments.FirstStartArg) && Updater.TryRollbackOnLaunch(helperConfig)) return 0;
        ApplicationConfiguration.Initialize();
        Application.Run(new MainWindow(LaunchOptions.Parse(args)));
        return 0;
    }

    private static bool Has(string[] args, string value)
    {
        foreach (var argument in args)
            if (string.Equals(argument, value, StringComparison.Ordinal)) return true;
        return false;
    }
}
