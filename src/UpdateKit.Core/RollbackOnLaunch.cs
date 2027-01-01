namespace UpdateKit;

/// <summary>
/// Runs in the application, not the helper. If the helper is gone and a started update never
/// became healthy, restore the backup under the updater lock and relaunch the previous version.
/// A matching healthy marker is never overwritten. User data is not rolled back.
/// </summary>
public static class RollbackOnLaunch
{
    public static bool TryRecover(HelperRuntimeConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (Updater.IsHelperProcess)
        {
            return false;
        }

        HelperLauncher.CleanupOldHelpers(config.StagingDirectory);
        var pending = UpdateMarkers.ReadPending(config.SettingsDirectory);
        if (pending is null)
        {
            return false;
        }

        if (HealthyMatches(config.SettingsDirectory, pending.Value.NewVersion))
        {
            FinishSuccessfulCleanup(config, pending.Value);
            return false;
        }

        if (!pending.Value.Started)
        {
            return false;
        }

        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath) || HelperLauncher.IsHelperFileName(Path.GetFileName(exePath)))
        {
            return false;
        }

        var folder = Path.GetDirectoryName(exePath);
        if (string.IsNullOrEmpty(folder))
        {
            return false;
        }

        using var held = UpdaterLock.Acquire(
            config.RunningMutexName,
            TimeSpan.FromMilliseconds(HelperTiming.LockWaitMilliseconds));
        if (held is null)
        {
            return false;
        }

        pending = UpdateMarkers.ReadPending(config.SettingsDirectory);
        if (pending is null || !pending.Value.Started)
        {
            return false;
        }

        if (HealthyMatches(config.SettingsDirectory, pending.Value.NewVersion))
        {
            FinishSuccessfulCleanup(config, pending.Value);
            return false;
        }

        if (!UpdateMarkers.TryResolveBackupPath(config.StagingDirectory, pending.Value.BackupFileName, out var backupPath))
        {
            UpdateMarkers.WriteError(
                config.SettingsDirectory,
                "The update did not finish starting. The previous version could not be restored because the backup was not usable. The backup was kept.");
            return true;
        }

        var recorded = pending.Value.Previous;
        var ceiling = config.RunningVersion.CompareTo(recorded) >= 0 ? config.RunningVersion : recorded;
        var check = InstallBackup.VerifyAt(backupPath, config.ApplicationExecutableName, recorded, ceiling, recorded);
        if (!check.Accepted)
        {
            UpdateMarkers.WriteError(
                config.SettingsDirectory,
                "The update did not finish starting. The previous version could not be restored ("
                + (check.Reason ?? "refused")
                + "). The backup was kept.");
            return true;
        }

        try
        {
            InstallBackup.RestoreFromPath(
                backupPath,
                folder,
                config.ApplicationExecutableName,
                config.UserDataRelativePaths,
                config.SettingsDirectory,
                config.StagingDirectory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            UpdateMarkers.WriteError(
                config.SettingsDirectory,
                "The update did not finish starting. The previous version could not be restored. The backup was kept.");
            return true;
        }

        UpdateMarkers.DeleteSuccess(config.SettingsDirectory);
        UpdateMarkers.DeletePending(config.SettingsDirectory);
        var restored = Path.Combine(folder, config.ApplicationExecutableName);
        var launched = BackupVerifier.Verify(restored, recorded, ceiling, recorded);
        if (!launched.Accepted)
        {
            UpdateMarkers.WriteError(
                config.SettingsDirectory,
                "The update did not finish starting. The previous files were restored, but the program could not be started. The backup was kept.");
            return true;
        }

        UpdateMarkers.WriteError(
            config.SettingsDirectory,
            "The update did not finish starting. The previous version is still in place.");
        LaunchSafety.Start(restored, []);
        return true;
    }

    private static bool HealthyMatches(string settingsDirectory, AppVersion version)
    {
        var healthy = UpdateMarkers.ReadHealthy(settingsDirectory);
        return healthy is not null && healthy.Value == version;
    }

    private static void FinishSuccessfulCleanup(HelperRuntimeConfig config, PendingMarker pending)
    {
        if (UpdateMarkers.TryResolveBackupPath(config.StagingDirectory, pending.BackupFileName, out var backupPath))
        {
            FileReplace.TryDelete(backupPath);
        }

        UpdateMarkers.DeletePending(config.SettingsDirectory);
    }
}
