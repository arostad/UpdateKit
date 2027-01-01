namespace UpdateKit.Tests;

public class UpdateMarkers_Files
{
    [Fact]
    public void PendingHealthyAndSuccess_RoundTrip()
    {
        var settings = TestPaths.NewDirectory();
        var staging = TestPaths.NewDirectory();
        var backup = "backup-" + Guid.NewGuid().ToString("N") + ".exe";
        var previous = AppVersion.Parse("1.2.3");
        var next = AppVersion.Parse("1.3.0b");
        UpdateMarkers.WritePending(settings, new PendingMarker(previous, next, InstallMode.Portable, false, backup));
        UpdateMarkers.WriteHealthy(settings, previous);
        UpdateMarkers.WriteSuccess(settings, next);

        var pending = UpdateMarkers.ReadPending(settings);
        Assert.Equal(previous, pending!.Value.Previous);
        Assert.Equal(next, pending.Value.NewVersion);
        Assert.Equal(InstallMode.Portable, pending.Value.Mode);
        Assert.False(pending.Value.Started);
        Assert.Equal(backup, pending.Value.BackupFileName);
        Assert.Equal(previous, UpdateMarkers.ReadHealthy(settings));
        Assert.Equal(next, UpdateMarkers.ReadSuccess(settings));
        Assert.Empty(Directory.GetFiles(settings, "*.tmp"));

        Assert.True(UpdateMarkers.TryResolveBackupPath(staging, backup, out var full));
        Assert.Equal(Path.GetFullPath(Path.Combine(staging, backup)), full);
        Assert.False(full.Contains("..", StringComparison.Ordinal));
    }

    [Fact]
    public void SecondWrite_ReplacesTheWholeMarker()
    {
        var settings = TestPaths.NewDirectory();
        var firstBackup = "backup-" + Guid.NewGuid().ToString("N");
        var secondBackup = "backup-" + Guid.NewGuid().ToString("N") + ".exe";
        UpdateMarkers.WritePending(
            settings,
            new PendingMarker(AppVersion.Parse("1.0.0"), AppVersion.Parse("1.1.0"), InstallMode.Portable, false, firstBackup));
        UpdateMarkers.WritePending(
            settings,
            new PendingMarker(AppVersion.Parse("1.1.0"), AppVersion.Parse("1.2.0"), InstallMode.Installed, true, secondBackup));

        var pending = UpdateMarkers.ReadPending(settings)!.Value;
        Assert.Equal(AppVersion.Parse("1.1.0"), pending.Previous);
        Assert.Equal(AppVersion.Parse("1.2.0"), pending.NewVersion);
        Assert.Equal(InstallMode.Installed, pending.Mode);
        Assert.True(pending.Started);
        Assert.Equal(secondBackup, pending.BackupFileName);
        Assert.Empty(Directory.GetFiles(settings, "*.tmp"));
    }

    [Fact]
    public void SymlinkMarker_IsIgnoredAndNotDeleted()
    {
        var settings = TestPaths.NewDirectory();
        var real = Path.Combine(settings, "real-pending.txt");
        File.WriteAllText(real, "previous=9.9.9\nnew=9.9.9\nmode=Portable\nstarted=1\nbackup=backup-" + new string('a', 32) + ".exe\n");
        var link = Path.Combine(settings, UpdateMarkers.PendingFileName);
        File.CreateSymbolicLink(link, real);

        Assert.Null(UpdateMarkers.ReadPending(settings));
        UpdateMarkers.DeletePending(settings);
        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
        Assert.Contains("previous=9.9.9", File.ReadAllText(real), StringComparison.Ordinal);
        Assert.Throws<IOException>(() => UpdateMarkers.WritePending(
            settings,
            new PendingMarker(
                AppVersion.Parse("1.0.0"),
                AppVersion.Parse("1.1.0"),
                InstallMode.Portable,
                false,
                "backup-" + new string('c', 32) + ".exe")));
        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
    }

    [Fact]
    public void ErrorSymlink_IsNotReadOrDeleted()
    {
        var settings = TestPaths.NewDirectory();
        var real = Path.Combine(settings, "real-error.txt");
        File.WriteAllText(real, "do not follow");
        var link = Path.Combine(settings, UpdateMarkers.ErrorFileName);
        File.CreateSymbolicLink(link, real);

        Assert.Null(UpdateMarkers.ReadAndDeleteError(settings, null));
        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
        Assert.Equal("do not follow", File.ReadAllText(real));
    }

    [Fact]
    public void LegacyError_IsReadAndDeleted()
    {
        var settings = TestPaths.NewDirectory();
        var legacy = Path.Combine(settings, "legacy-error.txt");
        File.WriteAllText(legacy, "legacy problem");
        UpdateMarkers.WriteError(settings, "new problem");

        var text = UpdateMarkers.ReadAndDeleteError(settings, [legacy]);
        Assert.NotNull(text);
        Assert.Contains("new problem", text, StringComparison.Ordinal);
        Assert.Contains("legacy problem", text, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(settings, UpdateMarkers.ErrorFileName)));
        Assert.False(File.Exists(legacy));
        Assert.Null(UpdateMarkers.ReadAndDeleteError(settings, [legacy]));
    }

    [Fact]
    public void LegacyErrorSymlink_IsLeftAlone()
    {
        var settings = TestPaths.NewDirectory();
        var real = Path.Combine(TestPaths.NewDirectory(), "outside-error.txt");
        File.WriteAllText(real, "outside");
        var link = Path.Combine(settings, "legacy-link.txt");
        File.CreateSymbolicLink(link, real);
        UpdateMarkers.WriteError(settings, "primary");

        var text = UpdateMarkers.ReadAndDeleteError(settings, [link]);
        Assert.Equal("primary", text);
        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
        Assert.Equal("outside", File.ReadAllText(real));
    }

    [Fact]
    public void PathInsideMarker_IsNotOpened()
    {
        var settings = TestPaths.NewDirectory();
        var staging = TestPaths.NewDirectory();
        var canary = Path.Combine(TestPaths.NewDirectory(), "canary.txt");
        File.WriteAllText(canary, "canary");
        var body =
            "previous=1.0.0\nnew=1.1.0\nmode=Portable\nstarted=0\nbackup=" + canary + "\n";
        File.WriteAllText(Path.Combine(settings, UpdateMarkers.PendingFileName), body);

        Assert.Null(UpdateMarkers.ReadPending(settings));
        Assert.False(UpdateMarkers.TryResolveBackupPath(staging, canary, out _));
        Assert.False(UpdateMarkers.TryResolveBackupPath(staging, @"..\backup-" + new string('b', 32) + ".exe", out _));
        Assert.Equal("canary", File.ReadAllText(canary));
        Assert.Throws<ArgumentException>(() => UpdateMarkers.WritePending(
            settings,
            new PendingMarker(AppVersion.Parse("1.0.0"), AppVersion.Parse("1.1.0"), InstallMode.Portable, false, canary)));
    }

    [Fact]
    public void OversizedError_IsDeletedWithoutUsingItsTextAsAPath()
    {
        var settings = TestPaths.NewDirectory();
        var path = Path.Combine(settings, UpdateMarkers.ErrorFileName);
        File.WriteAllText(path, new string('Z', UpdateMarkers.MaxErrorBytes + 1));

        var text = UpdateMarkers.ReadAndDeleteError(settings, null);
        Assert.Equal("The update error was too large to show.", text);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void FirstStartAndHealthy_RoundTrip()
    {
        var settings = TestPaths.NewDirectory();
        var backup = "backup-" + Guid.NewGuid().ToString("N") + ".exe";
        var previous = AppVersion.Parse("3.0.0");
        var next = AppVersion.Parse("3.1.0");
        UpdateMarkers.WritePending(settings, new PendingMarker(previous, next, InstallMode.Installed, false, backup));

        Updater.MarkFirstStartIfRequested(["--other"], settings);
        Assert.False(UpdateMarkers.ReadPending(settings)!.Value.Started);

        Updater.MarkFirstStartIfRequested(["--updatekit-first-start"], settings);
        Assert.True(UpdateMarkers.ReadPending(settings)!.Value.Started);
        Assert.Equal(backup, UpdateMarkers.ReadPending(settings)!.Value.BackupFileName);

        Assert.Null(Updater.TryRunHelper(["--check"], null!));
        Assert.False(Updater.IsHelperProcess);
        Updater.NotifyStartupHealthy(settings, next);
        Assert.Equal(next, UpdateMarkers.ReadHealthy(settings));
    }
}
