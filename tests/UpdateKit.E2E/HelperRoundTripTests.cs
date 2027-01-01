using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using UpdateKit;

namespace UpdateKit.E2E;

[CollectionDefinition("UpdateKit.E2E")]
public sealed class E2ECollection : ICollectionFixture<PublishedFixtures>
{
}

public sealed class UpdateKitTestBuild_Escape
{
    [Fact]
    public void UnsignedEscape_IsCompiledOnlyInTheTestBuild()
    {
        Assert.True(AuthenticodeVerifier.UnsignedTestEscapeCompiled);
    }
}

[Collection("UpdateKit.E2E")]
public sealed class Helper_UpgradeInstalledAndPortable
{
    private readonly PublishedFixtures _apps;

    public Helper_UpgradeInstalledAndPortable(PublishedFixtures apps) => _apps = apps;

    [Fact]
    public void Portable_SingleExe_Succeeds()
    {
        using var scenario = new Scenario(_apps.V1);
        var before = scenario.Hash(scenario.Exe);
        var env = scenario.BaseEnvironment(allowUnsigned: true, package: "single");
        env["FIXTURE_UPDATE_FROM"] = _apps.V2;
        env["FIXTURE_ADVERTISED_VERSION"] = "2.0.0";
        var app = scenario.Start(scenario.Exe, ["--stage-update"], env);
        Assert.True(app.WaitForExit(30_000), scenario.Dump());
        Assert.Equal(0, app.ExitCode);
        Assert.Equal("match", File.ReadAllText(Path.Combine(scenario.Settings, "helper-copy.txt")).Trim());
        Assert.Equal(HelperArguments.ApplyUpdateVerb, File.ReadAllText(Path.Combine(scenario.Settings, "helper-verb.txt")).Trim());
        scenario.WaitHelper(TimeSpan.FromSeconds(60));
        Assert.Equal("2.0.0", scenario.FileVersion(scenario.Exe));
        Assert.Equal(scenario.Hash(_apps.V2), scenario.Hash(scenario.Exe));
        Assert.NotEqual(before, scenario.Hash(scenario.Exe));
        AssertSuccess(scenario, "2.0.0");
        Assert.False(File.Exists(Path.Combine(scenario.Settings, "update-error.txt")), scenario.Dump());
        Assert.Empty(Directory.EnumerateFileSystemEntries(scenario.Staging, "backup-*"));
        Assert.Empty(Directory.EnumerateFiles(scenario.Staging, "FixtureApp.*.exe"));
        Assert.Empty(Directory.EnumerateFiles(scenario.Staging, "FixtureApp.*.zip"));
    }

    [Fact]
    public void Portable_Zip_Succeeds_AndPreservesUserData()
    {
        using var scenario = new Scenario(_apps.V1);
        var userFile = Path.Combine(scenario.AppDir, "userdata.txt");
        File.WriteAllText(userFile, "keep-me-user-data");
        var zip = Path.Combine(scenario.Root, "v2.zip");
        Scenario.CreateZip(zip, _apps.V2);
        var env = scenario.BaseEnvironment(allowUnsigned: true, package: "zip");
        env["FIXTURE_UPDATE_FROM"] = zip;
        env["FIXTURE_ADVERTISED_VERSION"] = "2.0.0";
        env["FIXTURE_USER_DATA_FILE"] = "userdata.txt";
        var app = scenario.Start(scenario.Exe, ["--stage-update"], env);
        Assert.True(app.WaitForExit(30_000), scenario.Dump());
        Assert.Equal(0, app.ExitCode);
        Assert.Equal("match", File.ReadAllText(Path.Combine(scenario.Settings, "helper-copy.txt")).Trim());
        scenario.WaitHelper(TimeSpan.FromSeconds(60));
        Assert.Equal("2.0.0", scenario.FileVersion(scenario.Exe));
        Assert.Equal("keep-me-user-data", File.ReadAllText(userFile));
        AssertSuccess(scenario, "2.0.0");
        Assert.False(File.Exists(Path.Combine(scenario.Settings, "update-error.txt")), scenario.Dump());
    }

    [Fact]
    public void Installed_Succeeds()
    {
        using var scenario = new Scenario(_apps.V1);
        File.WriteAllText(Path.Combine(scenario.AppDir, "unins000.exe"), "uninstaller");
        var env = scenario.BaseEnvironment(allowUnsigned: true, package: "single");
        env["FIXTURE_UPDATE_FROM"] = _apps.V2;
        env["FIXTURE_ADVERTISED_VERSION"] = "2.0.0";
        env["FIXTURE_INSTALLER_SOURCE_EXE"] = _apps.V2;
        var app = scenario.Start(scenario.Exe, ["--stage-update"], env);
        Assert.True(app.WaitForExit(30_000), scenario.Dump());
        Assert.Equal(0, app.ExitCode);
        Assert.Equal(HelperArguments.ApplyInstallerUpdateVerb, File.ReadAllText(Path.Combine(scenario.Settings, "helper-verb.txt")).Trim());
        scenario.WaitHelper(TimeSpan.FromSeconds(90));
        AssertInnoSwitches(scenario);
        Assert.Equal("2.0.0", scenario.FileVersion(scenario.Exe));
        Assert.Equal(scenario.Hash(_apps.V2), scenario.Hash(scenario.Exe));
        Assert.Equal("uninstaller", File.ReadAllText(Path.Combine(scenario.AppDir, "unins000.exe")));
        AssertSuccess(scenario, "2.0.0");
        Assert.False(File.Exists(Path.Combine(scenario.Settings, "update-error.txt")), scenario.Dump());
        Assert.Empty(Directory.EnumerateFileSystemEntries(scenario.Staging, "backup-*"));
    }

    private static void AssertSuccess(Scenario scenario, string version)
    {
        var success = File.ReadAllText(Path.Combine(scenario.Settings, "update-success.txt")).Trim();
        var healthy = File.ReadAllText(Path.Combine(scenario.Settings, "update-healthy.txt")).Trim();
        Assert.Equal(version, success);
        Assert.Equal(version, healthy);
        Assert.False(File.Exists(Path.Combine(scenario.Settings, "update-pending.txt")), scenario.Dump());
        var launched = File.ReadAllText(Path.Combine(scenario.Settings, "launched-" + version + ".txt"));
        Assert.Contains("version=" + version, launched, StringComparison.Ordinal);
        Assert.Contains("success=1", launched, StringComparison.Ordinal);
    }

    private static void AssertInnoSwitches(Scenario scenario)
    {
        var lines = File.ReadAllLines(Path.Combine(scenario.Settings, "installer-args.txt"));
        Assert.Contains("/VERYSILENT", lines);
        Assert.Contains("/SUPPRESSMSGBOXES", lines);
        Assert.Contains("/NORESTART", lines);
        Assert.Contains("/NORESTARTAPPLICATIONS", lines);
        Assert.Contains("/SP-", lines);
        var dir = lines.Single(line => line.StartsWith("/DIR=", StringComparison.Ordinal))["/DIR=".Length..];
        Assert.True(
            string.Equals(
                Path.TrimEndingDirectorySeparator(scenario.AppDir),
                Path.TrimEndingDirectorySeparator(dir),
                StringComparison.OrdinalIgnoreCase),
            scenario.Dump());
    }
}

[Collection("UpdateKit.E2E")]
public sealed class Rollback_FailedFirstStart
{
    private readonly PublishedFixtures _apps;

    public Rollback_FailedFirstStart(PublishedFixtures apps) => _apps = apps;

    [Fact]
    public void Portable_EarlyExit_RestoresPrevious()
    {
        using var scenario = new Scenario(_apps.V1);
        var original = scenario.Hash(scenario.Exe);
        var env = scenario.BaseEnvironment(allowUnsigned: true, package: "single");
        env["FIXTURE_UPDATE_FROM"] = _apps.V2;
        env["FIXTURE_ADVERTISED_VERSION"] = "2.0.0";
        env["FIXTURE_BEHAVIOR"] = "crash";
        env["FIXTURE_BEHAVIOR_VERSION"] = "2.0.0";
        var app = scenario.Start(scenario.Exe, ["--stage-update"], env);
        Assert.True(app.WaitForExit(30_000), scenario.Dump());
        Assert.Equal(0, app.ExitCode);
        scenario.WaitHelper(TimeSpan.FromSeconds(60));
        scenario.WaitForFile(Path.Combine(scenario.Settings, "launched-1.0.0.txt"), TimeSpan.FromSeconds(20));
        Assert.Equal(original, scenario.Hash(scenario.Exe));
        Assert.Equal("1.0.0", scenario.FileVersion(scenario.Exe));
        AssertRestored(scenario);
        Assert.Contains("2.0.0 crash", File.ReadAllText(Path.Combine(scenario.Settings, "launches.txt")), StringComparison.Ordinal);
        Assert.Contains("1.0.0 healthy", File.ReadAllText(Path.Combine(scenario.Settings, "launches.txt")), StringComparison.Ordinal);
    }

    [Fact]
    public void Portable_FirstStartTimeout_KillsOnlyTheNewProcess()
    {
        using var scenario = new Scenario(_apps.V1);
        var original = scenario.Hash(scenario.Exe);
        var bystanderDir = Path.Combine(scenario.Root, "bystander");
        Directory.CreateDirectory(bystanderDir);
        var bystanderExe = Path.Combine(bystanderDir, "FixtureApp.exe");
        File.Copy(_apps.V1, bystanderExe);
        var bystanderSettings = Path.Combine(scenario.Root, "bystander-settings");
        var ready = Path.Combine(bystanderSettings, "ready.txt");
        var bystanderEnv = scenario.BaseEnvironment(allowUnsigned: true, package: "single");
        bystanderEnv["FIXTURE_SETTINGS_DIR"] = bystanderSettings;
        bystanderEnv["FIXTURE_STAGING_DIR"] = Path.Combine(scenario.Root, "bystander-staging");
        bystanderEnv["FIXTURE_MUTEX"] = "Bystander." + Guid.NewGuid().ToString("N") + ".Running";
        bystanderEnv["FIXTURE_BEHAVIOR"] = "hold-mutex";
        bystanderEnv["FIXTURE_READY_FILE"] = ready;
        bystanderEnv["FIXTURE_HOLD_MS"] = "60000";
        var bystander = scenario.Start(bystanderExe, [], bystanderEnv);
        scenario.WaitForFile(ready, TimeSpan.FromSeconds(20));

        var env = scenario.BaseEnvironment(allowUnsigned: true, package: "single");
        env["FIXTURE_UPDATE_FROM"] = _apps.V2;
        env["FIXTURE_ADVERTISED_VERSION"] = "2.0.0";
        env["FIXTURE_BEHAVIOR"] = "hang";
        env["FIXTURE_BEHAVIOR_VERSION"] = "2.0.0";
        env["FIXTURE_FIRST_START_TIMEOUT_MS"] = "2000";
        var app = scenario.Start(scenario.Exe, ["--stage-update"], env);
        Assert.True(app.WaitForExit(30_000), scenario.Dump());
        Assert.Equal(0, app.ExitCode);
        scenario.WaitHelper(TimeSpan.FromSeconds(60));
        scenario.WaitForFile(Path.Combine(scenario.Settings, "launched-1.0.0.txt"), TimeSpan.FromSeconds(20));
        Assert.Equal(original, scenario.Hash(scenario.Exe));
        AssertRestored(scenario);
        Assert.False(bystander.HasExited, scenario.Dump());
        var launches = File.ReadAllText(Path.Combine(scenario.Settings, "launches.txt"));
        var hung = launches.Split('\n', StringSplitOptions.RemoveEmptyEntries).First(line => line.StartsWith("2.0.0 hang ", StringComparison.Ordinal));
        var hungPid = int.Parse(hung.Split(' ')[2], CultureInfo.InvariantCulture);
        Assert.True(Scenario.HasExited(hungPid), scenario.Dump());
    }

    [Fact]
    public void Installed_NonzeroInstaller_RestoresPrevious()
    {
        using var scenario = new Scenario(_apps.V1);
        File.WriteAllText(Path.Combine(scenario.AppDir, "unins000.exe"), "uninstaller");
        var original = scenario.Hash(scenario.Exe);
        var env = scenario.BaseEnvironment(allowUnsigned: true, package: "single");
        env["FIXTURE_UPDATE_FROM"] = _apps.V2;
        env["FIXTURE_ADVERTISED_VERSION"] = "2.0.0";
        env["FIXTURE_INSTALLER_SOURCE_EXE"] = _apps.V2;
        env["FIXTURE_INSTALLER_FAIL"] = "1";
        var app = scenario.Start(scenario.Exe, ["--stage-update"], env);
        Assert.True(app.WaitForExit(30_000), scenario.Dump());
        Assert.Equal(0, app.ExitCode);
        scenario.WaitHelper(TimeSpan.FromSeconds(60));
        scenario.WaitForFile(Path.Combine(scenario.Settings, "launched-1.0.0.txt"), TimeSpan.FromSeconds(20));
        var error = File.ReadAllText(Path.Combine(scenario.Settings, "update-error.txt"));
        Assert.Contains("code 17", error, StringComparison.Ordinal);
        Assert.Equal(original, scenario.Hash(scenario.Exe));
        Assert.Equal("1.0.0", scenario.FileVersion(scenario.Exe));
        Assert.Equal("uninstaller", File.ReadAllText(Path.Combine(scenario.AppDir, "unins000.exe")));
        Assert.False(File.Exists(Path.Combine(scenario.Settings, "update-success.txt")), scenario.Dump());
        Assert.False(File.Exists(Path.Combine(scenario.Settings, "update-pending.txt")), scenario.Dump());
        var lines = File.ReadAllLines(Path.Combine(scenario.Settings, "installer-args.txt"));
        Assert.Contains("/VERYSILENT", lines);
        Assert.Contains("/SP-", lines);
    }

    [Fact]
    public void Zip_FailedFirstStart_RestoresFolderAndUserData()
    {
        using var scenario = new Scenario(_apps.V1);
        var original = scenario.Hash(scenario.Exe);
        var userFile = Path.Combine(scenario.AppDir, "userdata.txt");
        File.WriteAllText(userFile, "keep-me-user-data");
        var zip = Path.Combine(scenario.Root, "v2.zip");
        Scenario.CreateZip(zip, _apps.V2);
        var env = scenario.BaseEnvironment(allowUnsigned: true, package: "zip");
        env["FIXTURE_UPDATE_FROM"] = zip;
        env["FIXTURE_ADVERTISED_VERSION"] = "2.0.0";
        env["FIXTURE_USER_DATA_FILE"] = "userdata.txt";
        env["FIXTURE_BEHAVIOR"] = "exit-unhealthy";
        env["FIXTURE_BEHAVIOR_VERSION"] = "2.0.0";
        var app = scenario.Start(scenario.Exe, ["--stage-update"], env);
        Assert.True(app.WaitForExit(30_000), scenario.Dump());
        Assert.Equal(0, app.ExitCode);
        scenario.WaitHelper(TimeSpan.FromSeconds(60));
        scenario.WaitForFile(Path.Combine(scenario.Settings, "launched-1.0.0.txt"), TimeSpan.FromSeconds(20));
        Assert.Equal(original, scenario.Hash(scenario.Exe));
        Assert.Equal("keep-me-user-data", File.ReadAllText(userFile));
        AssertRestored(scenario);
    }

    private static void AssertRestored(Scenario scenario)
    {
        var error = File.ReadAllText(Path.Combine(scenario.Settings, "update-error.txt"));
        Assert.Contains("previous version is still in place", error, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(scenario.Settings, "update-success.txt")), scenario.Dump());
        Assert.False(File.Exists(Path.Combine(scenario.Settings, "update-pending.txt")), scenario.Dump());
        Assert.False(File.Exists(Path.Combine(scenario.Settings, "launched-2.0.0.txt")), scenario.Dump());
    }
}

[Collection("UpdateKit.E2E")]
public sealed class Refused_UnsignedTarget_NeverLaunched
{
    private readonly PublishedFixtures _apps;

    public Refused_UnsignedTarget_NeverLaunched(PublishedFixtures apps) => _apps = apps;

    [Fact]
    public void UnsignedPending_IsNotAppliedOrLaunched()
    {
        using var scenario = new Scenario(_apps.V1);
        var original = scenario.Hash(scenario.Exe);
        var env = scenario.BaseEnvironment(allowUnsigned: false, package: "single");
        env["FIXTURE_UPDATE_FROM"] = _apps.V2;
        env["FIXTURE_ADVERTISED_VERSION"] = "2.0.0";
        var app = scenario.Start(scenario.Exe, ["--stage-update"], env);
        Assert.True(app.WaitForExit(30_000), scenario.Dump());
        Assert.Equal(0, app.ExitCode);
        Assert.Equal("match", File.ReadAllText(Path.Combine(scenario.Settings, "helper-copy.txt")).Trim());
        scenario.WaitHelper(TimeSpan.FromSeconds(60));
        var error = File.ReadAllText(Path.Combine(scenario.Settings, "update-error.txt"));
        Assert.Contains("authenticode", error, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Nothing was changed", error, StringComparison.Ordinal);
        Assert.Equal(original, scenario.Hash(scenario.Exe));
        Assert.Equal("1.0.0", scenario.FileVersion(scenario.Exe));
        Assert.False(File.Exists(Path.Combine(scenario.Settings, "launched-2.0.0.txt")), scenario.Dump());
        Assert.False(File.Exists(Path.Combine(scenario.Settings, "update-success.txt")), scenario.Dump());
        Assert.False(File.Exists(Path.Combine(scenario.Settings, "update-healthy.txt")), scenario.Dump());
        Assert.False(File.Exists(Path.Combine(scenario.Settings, "launches.txt")), scenario.Dump());
    }
}

[Collection("UpdateKit.E2E")]
public sealed class TamperedBackup_Refused
{
    private readonly PublishedFixtures _apps;

    public TamperedBackup_Refused(PublishedFixtures apps) => _apps = apps;

    [Fact]
    public void NextLaunch_RefusesCorruptedBackup()
    {
        using var scenario = new Scenario(_apps.V1);
        var original = scenario.Hash(scenario.Exe);
        var backupName = "backup-" + Guid.NewGuid().ToString("N") + ".exe";
        var backupPath = Path.Combine(scenario.Staging, backupName);
        File.WriteAllBytes(backupPath, RandomNumberGenerator.GetBytes(256));
        UpdateMarkers.WritePending(
            scenario.Settings,
            new PendingMarker(
                AppVersion.Parse("1.0.0"),
                AppVersion.Parse("2.0.0"),
                InstallMode.Portable,
                Started: true,
                backupName));
        var env = scenario.BaseEnvironment(allowUnsigned: true, package: "single");
        var app = scenario.Start(scenario.Exe, [], env);
        Assert.True(app.WaitForExit(20_000), scenario.Dump());
        Assert.Equal(0, app.ExitCode);
        var error = File.ReadAllText(Path.Combine(scenario.Settings, "update-error.txt"));
        Assert.Contains("could not be restored", error, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("older-than-replaced", error, StringComparison.Ordinal);
        Assert.Equal(original, scenario.Hash(scenario.Exe));
        Assert.Equal(256, new FileInfo(backupPath).Length);
        Assert.False(File.Exists(Path.Combine(scenario.Settings, "launched-1.0.0.txt")), scenario.Dump());
        Assert.False(File.Exists(Path.Combine(scenario.Settings, "update-healthy.txt")), scenario.Dump());
    }
}

[Collection("UpdateKit.E2E")]
public sealed class Instances_NeverCloseBusyCopies
{
    private readonly PublishedFixtures _apps;

    public Instances_NeverCloseBusyCopies(PublishedFixtures apps) => _apps = apps;

    [Fact]
    public void OtherRunningCopy_IsLeftAliveAndTheInstallIsUnchanged()
    {
        using var scenario = new Scenario(_apps.V1);
        var original = scenario.Hash(scenario.Exe);
        var ready = Path.Combine(scenario.Settings, "ready.txt");
        var holderEnv = scenario.BaseEnvironment(allowUnsigned: true, package: "single");
        holderEnv["FIXTURE_BEHAVIOR"] = "hold-mutex";
        holderEnv["FIXTURE_READY_FILE"] = ready;
        holderEnv["FIXTURE_HOLD_MS"] = "60000";
        var holder = scenario.Start(scenario.Exe, [], holderEnv);
        scenario.WaitForFile(ready, TimeSpan.FromSeconds(20));
        using (var probe = Mutex.OpenExisting(@"Local\" + scenario.MutexName))
        {
            var acquired = false;
            try
            {
                acquired = probe.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }

            if (acquired)
            {
                probe.ReleaseMutex();
            }

            Assert.False(acquired, scenario.Dump());
        }

        var env = scenario.BaseEnvironment(allowUnsigned: true, package: "single");
        env["FIXTURE_UPDATE_FROM"] = _apps.V2;
        env["FIXTURE_ADVERTISED_VERSION"] = "2.0.0";
        env["FIXTURE_WAIT_FOR_OTHERS"] = "1";
        var updater = scenario.Start(scenario.Exe, ["--stage-update"], env);
        Assert.True(updater.WaitForExit(20_000), scenario.Dump());
        Assert.Equal(3, updater.ExitCode);
        Assert.False(holder.HasExited, scenario.Dump());
        Assert.Equal(original, scenario.Hash(scenario.Exe));
        Assert.Equal("busy", File.ReadAllText(Path.Combine(scenario.Settings, "other-instances.txt")).Trim());
        Assert.False(File.Exists(Path.Combine(scenario.Settings, "helper-pid.txt")), scenario.Dump());
        Assert.False(File.Exists(Path.Combine(scenario.Settings, "update-success.txt")), scenario.Dump());
        Assert.False(File.Exists(Path.Combine(scenario.Settings, "update-error.txt")), scenario.Dump());
    }
}

[Collection("UpdateKit.E2E")]
public sealed class UpdatingNotice_Show
{
    private readonly PublishedFixtures _apps;

    public UpdatingNotice_Show(PublishedFixtures apps) => _apps = apps;

    [Fact]
    public void ShowNotice_OpensAndCloses()
    {
        using var scenario = new Scenario(_apps.V1);
        var app = scenario.Start(scenario.Exe, ["--show-notice", "400"], scenario.BaseEnvironment(allowUnsigned: false, package: "single"));
        Assert.True(app.WaitForExit(15_000), scenario.Dump());
        Assert.Equal(0, app.ExitCode);
    }
}

internal sealed class Scenario : IDisposable
{
    private readonly List<Process> _processes = [];
    private readonly StringBuilder _output = new();
    private readonly object _gate = new();

    public Scenario(string publishedExe)
    {
        Root = Path.Combine(CanonicalPaths.Canonicalize(AppContext.BaseDirectory), "e2e-work", Guid.NewGuid().ToString("N"));
        AppDir = Path.Combine(Root, "app");
        Settings = Path.Combine(Root, "settings");
        Staging = Path.Combine(Root, "staging");
        Directory.CreateDirectory(AppDir);
        Directory.CreateDirectory(Settings);
        Directory.CreateDirectory(Staging);
        Exe = Path.Combine(AppDir, "FixtureApp.exe");
        File.Copy(publishedExe, Exe, overwrite: true);
        MutexName = "Fixture." + Guid.NewGuid().ToString("N") + ".Running";
    }

    public string Root { get; }

    public string AppDir { get; }

    public string Settings { get; }

    public string Staging { get; }

    public string Exe { get; }

    public string MutexName { get; }

    public Dictionary<string, string> BaseEnvironment(bool allowUnsigned, string package)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["FIXTURE_SETTINGS_DIR"] = Settings,
            ["FIXTURE_STAGING_DIR"] = Staging,
            ["FIXTURE_APP_ID"] = "Fixture" + Guid.NewGuid().ToString("N"),
            ["FIXTURE_MUTEX"] = MutexName,
            ["FIXTURE_SHOW_NOTICE"] = "0",
            ["FIXTURE_PORTABLE_PACKAGE"] = package,
            ["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Path.Combine(Root, "bundle"),
        };
        if (allowUnsigned)
        {
            env["FIXTURE_ALLOW_UNSIGNED"] = "1";
        }

        return env;
    }

    public Process Start(string exe, IReadOnlyList<string> args, IDictionary<string, string> env)
    {
        var start = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in args)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var pair in env)
        {
            start.Environment[pair.Key] = pair.Value;
        }

        var process = Process.Start(start) ?? throw new InvalidOperationException("FixtureApp did not start.");
        process.OutputDataReceived += (_, eventArgs) => AppendOutput(eventArgs.Data);
        process.ErrorDataReceived += (_, eventArgs) => AppendOutput(eventArgs.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        _processes.Add(process);
        return process;
    }

    public void WaitHelper(TimeSpan timeout)
    {
        var pidFile = Path.Combine(Settings, "helper-pid.txt");
        var started = Environment.TickCount64;
        while (!File.Exists(pidFile))
        {
            if (Environment.TickCount64 - started > timeout.TotalMilliseconds)
            {
                throw new TimeoutException("Helper did not start." + Environment.NewLine + Dump());
            }

            Thread.Sleep(50);
        }

        var pid = int.Parse(File.ReadAllText(pidFile).Trim(), CultureInfo.InvariantCulture);
        var remaining = (int)Math.Max(1000, timeout.TotalMilliseconds - (Environment.TickCount64 - started));
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!process.WaitForExit(remaining))
            {
                throw new TimeoutException("Helper " + pid.ToString(CultureInfo.InvariantCulture) + " did not exit." + Environment.NewLine + Dump());
            }
        }
        catch (ArgumentException)
        {
        }
    }

    public void WaitForFile(string path, TimeSpan timeout)
    {
        var started = Environment.TickCount64;
        while (!File.Exists(path))
        {
            if (Environment.TickCount64 - started > timeout.TotalMilliseconds)
            {
                throw new TimeoutException("Timed out waiting for " + path + Environment.NewLine + Dump());
            }

            Thread.Sleep(50);
        }
    }

    public string Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public string FileVersion(string path)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        return info.FileMajorPart + "." + info.FileMinorPart + "." + info.FileBuildPart;
    }

    public static void CreateZip(string zipPath, string exePath)
    {
        if (File.Exists(zipPath))
        {
            File.Delete(zipPath);
        }

        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        var entry = archive.CreateEntry("FixtureApp.exe", CompressionLevel.NoCompression);
        using var input = File.OpenRead(exePath);
        using var output = entry.Open();
        input.CopyTo(output);
    }

    public static bool HasExited(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    public string Dump()
    {
        var builder = new StringBuilder();
        builder.AppendLine("root=" + Root);
        lock (_gate)
        {
            if (_output.Length > 0)
            {
                builder.AppendLine("output:");
                builder.AppendLine(_output.ToString());
            }
        }

        AppendTree(builder, Settings);
        AppendTree(builder, Staging);
        AppendTree(builder, AppDir);
        return builder.ToString();
    }

    public void Dispose()
    {
        foreach (var process in _processes)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(5000);
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
            finally
            {
                process.Dispose();
            }
        }

        KillUnder(Root);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }

                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(200);
            }
        }
    }

    private void AppendOutput(string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (_gate)
        {
            _output.AppendLine(line);
        }
    }

    private static void AppendTree(StringBuilder builder, string directory)
    {
        builder.AppendLine(directory);
        if (!Directory.Exists(directory))
        {
            builder.AppendLine("(missing)");
            return;
        }

        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            builder.Append("  ");
            builder.Append(Path.GetFileName(entry));
            if (File.Exists(entry))
            {
                var info = new FileInfo(entry);
                builder.Append(" (");
                builder.Append(info.Length.ToString(CultureInfo.InvariantCulture));
                builder.Append(')');
                if (info.Length is > 0 and < 4000 && !entry.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    builder.Append(": ");
                    builder.Append(File.ReadAllText(entry).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " | ", StringComparison.Ordinal));
                }
            }

            builder.AppendLine();
        }
    }

    private static void KillUnder(string directory)
    {
        var prefix = Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar;
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var path = process.MainModule?.FileName;
                if (path is not null
                    && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && !process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
            }
            finally
            {
                process.Dispose();
            }
        }
    }
}
