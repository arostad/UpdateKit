namespace UpdateKit;

/// <summary>
/// Helper entry points. The full check-and-prompt updater is built on top of these.
/// Helper mode never acquires &lt;App&gt;.Running and never writes update-healthy.txt.
/// </summary>
public sealed class Updater
{
    private Updater()
    {
    }

    public static bool IsHelperProcess { get; private set; }

    internal static void EnterHelperMode() => IsHelperProcess = true;

    /// <summary>
    /// Call first in Main. Returns an exit code when this process is the helper, otherwise null.
    /// </summary>
    public static int? TryRunHelper(string[] args, HelperRuntimeConfig config) =>
        UpdateHelper.TryRun(args, config);

    /// <summary>
    /// When the new version was launched with <c>--updatekit-first-start</c>, mark the pending
    /// record started before the rest of startup. Does nothing when there is no pending record.
    /// </summary>
    public static void MarkFirstStartIfRequested(string[] args, string settingsDirectory)
    {
        if (args is null || string.IsNullOrWhiteSpace(settingsDirectory))
        {
            return;
        }

        foreach (var argument in args)
        {
            if (!string.Equals(argument, HelperArguments.FirstStartArg, StringComparison.Ordinal))
            {
                continue;
            }

            UpdateMarkers.MarkStarted(settingsDirectory);
            return;
        }
    }

    /// <summary>
    /// Writes update-healthy.txt after the main window is up. No-op in the helper process.
    /// </summary>
    public static void NotifyStartupHealthy(string settingsDirectory, AppVersion runningVersion)
    {
        if (IsHelperProcess || string.IsNullOrWhiteSpace(settingsDirectory))
        {
            return;
        }

        UpdateMarkers.WriteHealthy(settingsDirectory, runningVersion);
    }

    /// <summary>
    /// Rolls back a started update that never wrote a matching healthy marker.
    /// Returns true when this process must exit because the previous version was relaunched
    /// or startup must not continue.
    /// </summary>
    public static bool TryRollbackOnLaunch(HelperRuntimeConfig config) =>
        RollbackOnLaunch.TryRecover(config);
}
