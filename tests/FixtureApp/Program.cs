using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using UpdateKit;

namespace FixtureApp;

/// <summary>
/// Sample host used by the helper round-trip tests.
/// The helper is a byte copy of this exe, so every setting comes from the environment
/// or from this exe's own file version, never from helper arguments.
/// </summary>
internal static class Program
{
    private const string BehaviorHold = "hold-mutex";
    private const string BehaviorCrash = "crash";
    private const string BehaviorUnhealthy = "exit-unhealthy";
    private const string BehaviorHang = "hang";

    private static int Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "--show-notice", StringComparison.Ordinal))
        {
            return ShowNotice(args);
        }

        if (IsMockInstaller(args))
        {
            return RunMockInstaller(args);
        }

        if (string.Equals(Environment.GetEnvironmentVariable("FIXTURE_ALLOW_UNSIGNED"), "1", StringComparison.Ordinal))
        {
            AuthenticodeVerifier.AllowUnsignedForTests = true;
        }

        ApplyTestTiming();
        var config = BuildConfig();
        Log(config, "start " + config.RunningVersion + " args=" + string.Join(" ", args));

        var helperExit = Updater.TryRunHelper(args, config);
        if (helperExit is not null)
        {
            Log(config, "helper exit " + helperExit.Value.ToString(CultureInfo.InvariantCulture));
            return helperExit.Value;
        }

        Updater.MarkFirstStartIfRequested(args, config.SettingsDirectory);
        var firstStart = HasArg(args, HelperArguments.FirstStartArg);
        if (!firstStart && Updater.TryRollbackOnLaunch(config))
        {
            Log(config, "rollback-on-launch stopped this process");
            return 0;
        }

        using var running = HeldMutex.TryAcquire();
        if (HasArg(args, "--stage-update"))
        {
            if (WaitForOtherCopies())
            {
                WriteText(Path.Combine(config.SettingsDirectory, "other-instances.txt"), "busy");
                Log(config, "other instance is running; update was not started");
                return 3;
            }

            return StageAndExit(config);
        }

        return RunBehavior(config);
    }

    private static int ShowNotice(string[] args)
    {
        var milliseconds = 5000;
        if (args.Length > 1
            && int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            && parsed >= 0)
        {
            milliseconds = parsed;
        }

        using var notice = new UpdatingNotice();
        notice.Show("Updating UpdateKit Sample\u2026", new RgbColor(0, 120, 212));
        if (milliseconds > 0)
        {
            Thread.Sleep(milliseconds);
        }

        notice.Close();
        return 0;
    }

    private static bool IsMockInstaller(string[] args)
    {
        if (args.Length == 0)
        {
            return false;
        }

        if (string.Equals(args[0], "--mock-installer", StringComparison.Ordinal))
        {
            return true;
        }

        // UpdateHelper starts the installer with the Inno switches. args[0] is /VERYSILENT.
        foreach (var argument in args)
        {
            if (string.Equals(argument, "/VERYSILENT", StringComparison.Ordinal)
                || argument.StartsWith("/DIR=", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static int RunMockInstaller(string[] args)
    {
        var settings = Environment.GetEnvironmentVariable("FIXTURE_SETTINGS_DIR");
        if (!string.IsNullOrWhiteSpace(settings))
        {
            Directory.CreateDirectory(settings);
            WriteText(Path.Combine(settings, "installer-args.txt"), string.Join("\n", args) + "\n");
        }

        if (string.Equals(Environment.GetEnvironmentVariable("FIXTURE_INSTALLER_FAIL"), "1", StringComparison.Ordinal))
        {
            return 17;
        }

        var directory = DirectoryArgument(args);
        if (string.IsNullOrWhiteSpace(directory))
        {
            return 2;
        }

        var source = Environment.GetEnvironmentVariable("FIXTURE_INSTALLER_SOURCE_EXE");
        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
        {
            return 18;
        }

        Directory.CreateDirectory(directory);
        var destination = Path.Combine(directory, "FixtureApp.exe");
        File.Copy(source, destination, overwrite: true);
        return 0;
    }

    private static string? DirectoryArgument(string[] args)
    {
        foreach (var argument in args)
        {
            const string prefix = "/DIR=";
            if (!argument.StartsWith(prefix, StringComparison.Ordinal) || argument.Length <= prefix.Length)
            {
                continue;
            }

            var value = argument[prefix.Length..].Trim().Trim('"');
            if (value.Length > 0)
            {
                return value;
            }
        }

        return null;
    }

    private static bool WaitForOtherCopies()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe))
        {
            return false;
        }

        var wait = string.Equals(Environment.GetEnvironmentVariable("FIXTURE_WAIT_FOR_OTHERS"), "1", StringComparison.Ordinal);
        var deadline = Environment.TickCount64 + (wait ? 3000 : 0);
        while (true)
        {
            if (OtherInstancesChecker.HasOtherCopies(exe, Environment.ProcessId))
            {
                return true;
            }

            if (Environment.TickCount64 >= deadline)
            {
                return false;
            }

            Thread.Sleep(100);
        }
    }

    private static int StageAndExit(HelperRuntimeConfig config)
    {
        var source = Environment.GetEnvironmentVariable("FIXTURE_UPDATE_FROM");
        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
        {
            Log(config, "update source is missing");
            return 4;
        }

        var extension = Path.GetExtension(source);
        if (!extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            extension = ".exe";
        }

        var pendingName = "FixtureApp." + Guid.NewGuid().ToString("N") + extension.ToLowerInvariant();
        var pendingPath = Path.Combine(config.StagingDirectory, pendingName);
        File.Copy(source, pendingPath, overwrite: false);
        var hash = HashFile(pendingPath);
        var advertised = AppVersion.Parse(Environment.GetEnvironmentVariable("FIXTURE_ADVERTISED_VERSION") ?? "2.0.0");
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("The program path is missing.");
        var target = Path.GetDirectoryName(exe) ?? throw new InvalidOperationException("The program folder is missing.");
        var detected = InstallModeDetector.Detect(Path.Combine(target, config.ApplicationExecutableName), config.InnoAppId);
        var verb = detected == InstallMode.Installed
            ? HelperArguments.ApplyInstallerUpdateVerb
            : HelperArguments.ApplyUpdateVerb;

        var launch = HelperLauncher.StageAndLaunchHelper(
            exe,
            config.StagingDirectory,
            verb,
            pendingName,
            target,
            hash,
            Environment.ProcessId,
            advertised);
        var copied = HashFile(exe);
        var helperHash = HashFile(launch.HelperPath);
        WriteText(Path.Combine(config.SettingsDirectory, "helper-copy.txt"), copied == helperHash ? "match" : "mismatch");
        WriteText(Path.Combine(config.SettingsDirectory, "helper-pid.txt"), launch.Process.Id.ToString(CultureInfo.InvariantCulture));
        WriteText(Path.Combine(config.SettingsDirectory, "helper-verb.txt"), verb);
        launch.Process.Dispose();
        Log(config, "launched helper " + verb + " pending " + pendingName);
        return 0;
    }

    private static int RunBehavior(HelperRuntimeConfig config)
    {
        var version = config.RunningVersion.ToString();
        var behavior = ResolveBehavior(version);
        AppendLine(
            Path.Combine(config.SettingsDirectory, "launches.txt"),
            version + " " + behavior + " " + Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        Log(config, "behavior " + behavior);

        switch (behavior)
        {
            case BehaviorHold:
                WriteReady();
                Thread.Sleep(ReadMilliseconds("FIXTURE_HOLD_MS", 120_000));
                return 0;
            case BehaviorCrash:
            case BehaviorUnhealthy:
                return 42;
            case BehaviorHang:
                Thread.Sleep(TimeSpan.FromSeconds(30));
                return 0;
            default:
                var settings = config.SettingsDirectory;
                var success = File.Exists(Path.Combine(settings, UpdateMarkers.SuccessFileName));
                var error = File.Exists(Path.Combine(settings, UpdateMarkers.ErrorFileName));
                Updater.NotifyStartupHealthy(settings, config.RunningVersion);
                WriteText(
                    Path.Combine(settings, "launched-" + version + ".txt"),
                    "version=" + version + "\nsuccess=" + (success ? "1" : "0") + "\nerror=" + (error ? "1" : "0") + "\n");
                HelperLauncher.CleanupOldHelpers(config.StagingDirectory);
                return 0;
        }
    }

    private static string ResolveBehavior(string version)
    {
        var behavior = Environment.GetEnvironmentVariable("FIXTURE_BEHAVIOR");
        if (string.IsNullOrWhiteSpace(behavior))
        {
            return "healthy";
        }

        var only = Environment.GetEnvironmentVariable("FIXTURE_BEHAVIOR_VERSION");
        if (!string.IsNullOrWhiteSpace(only) && !string.Equals(only, version, StringComparison.Ordinal))
        {
            return "healthy";
        }

        return behavior.Trim().ToLowerInvariant();
    }

    private static void WriteReady()
    {
        var path = Environment.GetEnvironmentVariable("FIXTURE_READY_FILE");
        if (string.IsNullOrWhiteSpace(path))
        {
            var settings = Environment.GetEnvironmentVariable("FIXTURE_SETTINGS_DIR");
            if (string.IsNullOrWhiteSpace(settings))
            {
                return;
            }

            path = Path.Combine(settings, "ready.txt");
        }

        WriteText(path, Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
    }

    private static HelperRuntimeConfig BuildConfig()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("The program path is missing.");
        var exeDirectory = Path.GetDirectoryName(exe) ?? throw new InvalidOperationException("The program folder is missing.");
        var settings = Environment.GetEnvironmentVariable("FIXTURE_SETTINGS_DIR");
        if (string.IsNullOrWhiteSpace(settings))
        {
            settings = Path.Combine(exeDirectory, "settings");
        }

        var staging = Environment.GetEnvironmentVariable("FIXTURE_STAGING_DIR");
        if (string.IsNullOrWhiteSpace(staging))
        {
            staging = Path.Combine(exeDirectory, "staging");
        }

        Directory.CreateDirectory(settings);
        Directory.CreateDirectory(staging);
        var info = FileVersionInfo.GetVersionInfo(exe);
        var userData = Environment.GetEnvironmentVariable("FIXTURE_USER_DATA_FILE");
        IReadOnlyList<string> userPaths = string.IsNullOrWhiteSpace(userData) ? [] : [userData];
        var package = string.Equals(Environment.GetEnvironmentVariable("FIXTURE_PORTABLE_PACKAGE"), "zip", StringComparison.OrdinalIgnoreCase)
            ? PortablePackage.Zip
            : PortablePackage.SingleExe;
        return new HelperRuntimeConfig
        {
            DisplayName = "UpdateKit Sample",
            SettingsDirectory = settings,
            StagingDirectory = staging,
            InnoAppId = Environment.GetEnvironmentVariable("FIXTURE_APP_ID") ?? "FixtureApp",
            RunningMutexName = Environment.GetEnvironmentVariable("FIXTURE_MUTEX") ?? "FixtureApp.Running",
            RunningVersion = new AppVersion(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, false),
            ApplicationExecutableName = "FixtureApp.exe",
            PortablePackage = package,
            AccentColor = new RgbColor(0, 120, 212),
            ShowUpdatingNotice = Environment.GetEnvironmentVariable("FIXTURE_SHOW_NOTICE") != "0",
            UserDataRelativePaths = userPaths,
        };
    }

    private static void ApplyTestTiming()
    {
        var type = typeof(Updater).Assembly.GetType("UpdateKit.HelperTiming");
        if (type is null)
        {
            return;
        }

        SetStatic(type, "FileLockDelayMillisecondsOverride", 50);
        var raw = Environment.GetEnvironmentVariable("FIXTURE_FIRST_START_TIMEOUT_MS");
        if (int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var milliseconds) && milliseconds > 0)
        {
            SetStatic(type, "HealthyWaitMillisecondsOverride", milliseconds);
        }
    }

    private static void SetStatic(Type type, string propertyName, int value)
    {
        var property = type.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Static);
        property?.SetValue(null, value);
    }

    private static int ReadMilliseconds(string name, int fallback)
    {
        var raw = Environment.GetEnvironmentVariable(name);
        return int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed
            : fallback;
    }

    private static bool HasArg(string[] args, string value)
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

    private static string HashFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static void WriteText(string path, string text)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, text);
    }

    private static void AppendLine(string path, string line)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.AppendAllText(path, line + "\n");
    }

    private static void Log(HelperRuntimeConfig config, string message)
    {
        try
        {
            AppendLine(
                Path.Combine(config.SettingsDirectory, "fixture-log.txt"),
                DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture) + " " + message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class HeldMutex : IDisposable
    {
        private readonly Mutex _mutex;
        private bool _owned;

        private HeldMutex(Mutex mutex, bool owned)
        {
            _mutex = mutex;
            _owned = owned;
        }

        public static HeldMutex? TryAcquire()
        {
            var name = Environment.GetEnvironmentVariable("FIXTURE_MUTEX");
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            if (!name.StartsWith(@"Local\", StringComparison.Ordinal) && !name.StartsWith(@"Global\", StringComparison.Ordinal))
            {
                name = @"Local\" + name;
            }

            try
            {
                var mutex = new Mutex(initiallyOwned: false, name);
                var owned = false;
                try
                {
                    owned = mutex.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    owned = true;
                }

                return new HeldMutex(mutex, owned);
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or ArgumentException)
            {
                return null;
            }
        }

        public void Dispose()
        {
            if (_owned)
            {
                try
                {
                    _mutex.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                }

                _owned = false;
            }

            _mutex.Dispose();
        }
    }
}
