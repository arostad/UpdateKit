using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;

namespace UpdateKit;

/// <summary>
/// Applies a staged update from the copied helper process.
/// A refused file is never started. The helper does not acquire &lt;App&gt;.Running.
/// </summary>
public static class UpdateHelper
{
    public static int? TryRun(string[] args, HelperRuntimeConfig config)
    {
        if (args is null || args.Length == 0 || !HelperArguments.IsApplyVerb(args[0]))
        {
            return null;
        }

        Updater.EnterHelperMode();
        ArgumentNullException.ThrowIfNull(config);
        var session = new Session(config);
        try
        {
            return session.Run(args);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or InvalidOperationException
            or ArgumentException
            or Win32Exception)
        {
            if (!session.ErrorWritten)
            {
                session.WriteError("The update could not be applied. " + Trim(exception.Message));
            }

            return 1;
        }
        finally
        {
            session.DisposeNotice();
        }
    }

    private static string Trim(string message)
    {
        var text = message.Trim();
        return text.Length <= 400 ? text : text[..400];
    }

    private sealed class Session
    {
        private readonly HelperRuntimeConfig _config;
        private UpdatingNotice? _notice;
        private Process? _parent;
        private bool _parentExited;
        private string? _parentImage;
        private bool _mutated;
        private InstallBackup? _backup;
        private string? _incoming;
        private string? _extract;
        private string? _packagePath;

        public Session(HelperRuntimeConfig config) => _config = config;

        public bool ErrorWritten { get; private set; }

        public int Run(string[] args)
        {
            if (!HelperArguments.TryParse(args, _config.StagingDirectory, out var invocation, out _)
                || invocation is null)
            {
                return Fail("The update arguments were not valid. Nothing was changed.", relaunchPath: null, waitForParent: false);
            }

            if (!ConfigPathsAreReal(invocation))
            {
                return Fail("The update folders were not usable. Nothing was changed.", relaunchPath: null, waitForParent: false);
            }

            if (!IsFileNameOnly(_config.ApplicationExecutableName))
            {
                return Fail("The application file name was not valid. Nothing was changed.", relaunchPath: null, waitForParent: true, invocation);
            }

            CaptureParent(invocation.ParentProcessId);
            var parentConflict = ParentConflict(invocation);
            if (parentConflict is not null)
            {
                return Fail(parentConflict, relaunchPath: SafeParentImage(invocation), waitForParent: true, invocation);
            }

            var detected = InstallModeDetector.Detect(TargetExe(invocation), _config.InnoAppId);
            if (detected != invocation.Mode || !PackageMatches(invocation))
            {
                ShowNotice();
                return Fail(
                    "The update was refused because the install type did not match this folder. Nothing was changed.",
                    relaunchPath: SafeParentImage(invocation) ?? TargetExe(invocation),
                    waitForParent: true,
                    invocation);
            }

            ShowNotice();
            if (!WaitForParent())
            {
                return Fail(
                    "The application did not close. Nothing was changed.",
                    relaunchPath: null,
                    waitForParent: false,
                    invocation);
            }

            var isZip = invocation.PendingFileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            var expectation = Expectation(invocation);
            using (var held = UpdaterLock.Acquire(
                _config.RunningMutexName,
                TimeSpan.FromMilliseconds(HelperTiming.LockWaitMilliseconds)))
            {
                if (held is null)
                {
                    return Fail(
                        "Another update is already running. Nothing was changed.",
                        relaunchPath: TargetExe(invocation),
                        waitForParent: false,
                        invocation);
                }

                using var pending = PendingFile.OpenAndVerify(
                    invocation.PendingPath,
                    Path.Combine(_config.StagingDirectory, "private"),
                    expectation,
                    verifySignatureAndVersion: !isZip);
                if (!pending.IsUsable || !string.Equals(pending.Sha256, invocation.Sha256Hex, StringComparison.OrdinalIgnoreCase))
                {
                    var reason = pending.Reason ?? "refused";
                    return Fail(
                        "The update file failed verification (" + reason + "). Nothing was changed. The previous version is still in place.",
                        relaunchPath: TargetExe(invocation),
                        waitForParent: false,
                        invocation);
                }

                _packagePath = pending.Path;
                try
                {
                    if (isZip)
                    {
                        PrepareZip(pending, invocation);
                    }
                    else
                    {
                        _incoming = Path.Combine(_config.StagingDirectory, "incoming-" + Guid.NewGuid().ToString("N") + ".exe");
                        CopyVerified(pending.Handle ?? throw new IOException("The update file is not open."), _incoming, invocation.Sha256Hex);
                    }

                    WritePendingAndBackup(invocation, isZip || invocation.Mode == InstallMode.Installed);
                    Apply(invocation, isZip);
                }
                catch (UpdateFailedException exception)
                {
                    return Recover(invocation, exception);
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    return Recover(invocation, new UpdateFailedException(
                        "The update could not be applied. " + Trim(exception.Message),
                        _mutated));
                }
                finally
                {
                    CleanupWorkFiles();
                }
            }

            try
            {
                return WatchNewVersion(invocation);
            }
            catch (UpdateFailedException exception)
            {
                using var held = UpdaterLock.Acquire(
                    _config.RunningMutexName,
                    TimeSpan.FromMilliseconds(HelperTiming.LockWaitMilliseconds));
                if (held is null)
                {
                    WriteError(exception.Message + " Another update is already running.");
                    return 1;
                }

                if (Healthy(invocation.AdvertisedVersion))
                {
                    SuccessCleanup(invocation);
                    return 0;
                }

                return Recover(invocation, exception);
            }
        }

        public void WriteError(string message)
        {
            ErrorWritten = true;
            try
            {
                UpdateMarkers.WriteError(_config.SettingsDirectory, message);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
            }
        }

        public void DisposeNotice()
        {
            _notice?.Dispose();
            _notice = null;
            _parent?.Dispose();
            _parent = null;
        }

        private int WatchNewVersion(HelperInvocation invocation)
        {
            UpdateMarkers.WriteSuccess(_config.SettingsDirectory, invocation.AdvertisedVersion);
            CloseNotice();
            var target = TargetExe(invocation);
            RequireNewExecutable(target, invocation.AdvertisedVersion);
            Process process;
            try
            {
                process = LaunchSafety.Start(target, [HelperArguments.FirstStartArg]);
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or Win32Exception or UnauthorizedAccessException)
            {
                throw new UpdateFailedException(
                    "The new version could not be started. " + Trim(exception.Message),
                    mutated: true);
            }

            using (process)
            {
                var deadline = Environment.TickCount64 + HelperTiming.HealthyWait;
                while (Environment.TickCount64 < deadline)
                {
                    if (Healthy(invocation.AdvertisedVersion))
                    {
                        SuccessCleanup(invocation);
                        return 0;
                    }

                    if (process.HasExited)
                    {
                        break;
                    }

                    Thread.Sleep(HelperTiming.HealthyPollMilliseconds);
                }

                if (Healthy(invocation.AdvertisedVersion))
                {
                    SuccessCleanup(invocation);
                    return 0;
                }

                StopLaunched(process, target);
                if (Healthy(invocation.AdvertisedVersion))
                {
                    SuccessCleanup(invocation);
                    return 0;
                }
            }

            throw new UpdateFailedException(
                "The new version did not finish starting.",
                mutated: true);
        }

        private int Recover(HelperInvocation invocation, UpdateFailedException exception)
        {
            CloseNotice();
            var previousInPlace = false;
            var restoreFailed = false;
            if (!exception.Mutated)
            {
                _backup?.Delete();
                _backup = null;
                UpdateMarkers.DeletePending(_config.SettingsDirectory);
                previousInPlace = true;
            }
            else if (!TryRestore(invocation))
            {
                restoreFailed = true;
            }
            else
            {
                previousInPlace = true;
            }

            UpdateMarkers.DeleteSuccess(_config.SettingsDirectory);
            var message = exception.Message;
            if (restoreFailed)
            {
                message += " The previous version could not be restored. The backup was kept.";
            }
            else if (previousInPlace)
            {
                message += " The previous version is still in place.";
            }

            WriteError(message);
            if (previousInPlace)
            {
                TryRelaunchVerified(TargetExe(invocation));
            }

            return 1;
        }

        private bool TryRestore(HelperInvocation invocation)
        {
            if (_backup is null)
            {
                return false;
            }

            var marker = UpdateMarkers.ReadPending(_config.SettingsDirectory);
            if (marker is null || marker.Value.Previous != _config.RunningVersion || marker.Value.BackupFileName != _backup.Name)
            {
                return false;
            }

            var check = _backup.Verify(
                _config.ApplicationExecutableName,
                marker.Value.Previous,
                _config.RunningVersion,
                marker.Value.Previous);
            if (!check.Accepted)
            {
                return false;
            }

            try
            {
                _backup.Restore(invocation.TargetFolder, _config.ApplicationExecutableName);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return false;
            }

            var restored = BackupVerifier.Verify(
                TargetExe(invocation),
                marker.Value.Previous,
                _config.RunningVersion,
                marker.Value.Previous);
            if (!restored.Accepted)
            {
                return false;
            }

            UpdateMarkers.DeletePending(_config.SettingsDirectory);
            return true;
        }

        private void WritePendingAndBackup(HelperInvocation invocation, bool folder)
        {
            var backup = folder
                ? InstallBackup.CreateFolder(
                    invocation.TargetFolder,
                    _config.StagingDirectory,
                    _config.ApplicationExecutableName,
                    _config.UserDataRelativePaths,
                    _config.SettingsDirectory)
                : InstallBackup.CreateSingleFile(TargetExe(invocation), _config.StagingDirectory);
            _backup = backup;
            UpdateMarkers.WritePending(
                _config.SettingsDirectory,
                new PendingMarker(
                    _config.RunningVersion,
                    invocation.AdvertisedVersion,
                    invocation.Mode,
                    Started: false,
                    backup.Name));
            UpdateMarkers.DeleteHealthy(_config.SettingsDirectory);
            var check = backup.Verify(
                _config.ApplicationExecutableName,
                _config.RunningVersion,
                _config.RunningVersion,
                _config.RunningVersion);
            if (!check.Accepted)
            {
                throw new UpdateFailedException(
                    "The backup of the current version failed verification (" + (check.Reason ?? "refused") + ").",
                    mutated: false);
            }
        }

        private void Apply(HelperInvocation invocation, bool isZip)
        {
            if (invocation.Mode == InstallMode.Installed)
            {
                RunInstaller(invocation);
                return;
            }

            if (isZip)
            {
                OverlayZip(invocation);
                return;
            }

            if (string.IsNullOrEmpty(_incoming))
            {
                throw new UpdateFailedException("The update file was not prepared.", mutated: false);
            }

            FileReplace.ReplaceWithRetries(_incoming, TargetExe(invocation));
            _mutated = true;
            RequireNewExecutable(TargetExe(invocation), invocation.AdvertisedVersion);
        }

        private void RunInstaller(HelperInvocation invocation)
        {
            var start = LaunchSafety.CreateStartInfo(_packagePath ?? invocation.PendingPath, []);
            start.ArgumentList.Add("/VERYSILENT");
            start.ArgumentList.Add("/SUPPRESSMSGBOXES");
            start.ArgumentList.Add("/NORESTART");
            start.ArgumentList.Add("/NORESTARTAPPLICATIONS");
            start.ArgumentList.Add("/SP-");
            start.ArgumentList.Add("/DIR=" + invocation.TargetFolder);
            start.WorkingDirectory = invocation.TargetFolder;
            var process = Process.Start(start) ?? throw new UpdateFailedException("The installer did not start.", mutated: false);
            _mutated = true;
            using (process)
            {
                process.WaitForExit();
                if (process.ExitCode != 0)
                {
                    throw new UpdateFailedException(
                        "The installer exited with code " + process.ExitCode.ToString(CultureInfo.InvariantCulture) + ".",
                        mutated: true);
                }
            }

            RequireNewExecutable(TargetExe(invocation), invocation.AdvertisedVersion);
        }

        private void OverlayZip(HelperInvocation invocation)
        {
            if (string.IsNullOrEmpty(_extract))
            {
                throw new UpdateFailedException("The archive was not extracted.", mutated: false);
            }

            var excluded = UserDataSet(invocation.TargetFolder);
            foreach (var relative in ListRelativeFiles(_extract))
            {
                if (IsUserData(relative, excluded))
                {
                    continue;
                }

                var source = Path.Combine(_extract, relative);
                var destination = Path.Combine(invocation.TargetFolder, relative);
                if (PathSafety.IsReparse(source) || PathSafety.IsReparse(destination))
                {
                    throw new UpdateFailedException("The update hit a reparse point.", _mutated);
                }

                FileReplace.ReplaceWithRetries(source, destination);
                _mutated = true;
            }

            RequireNewExecutable(TargetExe(invocation), invocation.AdvertisedVersion);
        }

        private void PrepareZip(PendingFile pending, HelperInvocation invocation)
        {
            _extract = Path.Combine(_config.StagingDirectory, "extract-" + Guid.NewGuid().ToString("N"));
            ZipExtractor.Extract(pending.Path, _extract);
            var inner = FindContainedExe(_extract, _config.ApplicationExecutableName);
            using var stream = new FileStream(inner, FileMode.Open, FileAccess.Read, FileShare.Read);
            var authenticode = AuthenticodeVerifier.Verify(stream, inner);
            if (!authenticode.Accepted)
            {
                throw new InvalidDataException("The program inside the archive failed signature checks.");
            }

            if (!FileVersionCheck.MatchesAdvertised(inner, invocation.AdvertisedVersion, _config.RunningVersion))
            {
                throw new InvalidDataException("The program inside the archive has the wrong version.");
            }
        }

        private void SuccessCleanup(HelperInvocation invocation)
        {
            _backup?.Delete();
            _backup = null;
            UpdateMarkers.DeletePending(_config.SettingsDirectory);
            DeleteStaleError();
            DeleteInsideStaging(invocation.PendingPath);
            HelperLauncher.CleanupOldHelpers(_config.StagingDirectory);
        }

        private void DeleteStaleError()
        {
            UpdateMarkers.ReadAndDeleteError(_config.SettingsDirectory, _config.LegacyErrorFilePaths);
        }

        private bool Healthy(AppVersion version)
        {
            var healthy = UpdateMarkers.ReadHealthy(_config.SettingsDirectory);
            return healthy is not null && healthy.Value == version;
        }

        private static void StopLaunched(Process process, string expectedPath)
        {
            try
            {
                if (process.HasExited)
                {
                    return;
                }

                string? image = null;
                try
                {
                    image = process.MainModule?.FileName;
                }
                catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
                {
                }

                if (image is not null && !PathSafety.SamePath(image, expectedPath))
                {
                    return;
                }

                process.Kill(entireProcessTree: false);
                process.WaitForExit(5000);
            }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
            {
            }
        }

        private void RequireNewExecutable(string path, AppVersion advertised)
        {
            if (PathSafety.IsReparse(path) || PathSafety.AnyComponentIsReparsePoint(path))
            {
                throw new UpdateFailedException("The new program is a reparse point.", _mutated);
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var authenticode = AuthenticodeVerifier.Verify(stream, path);
            if (!authenticode.Accepted)
            {
                throw new UpdateFailedException("The new program failed signature checks.", _mutated);
            }

            if (!FileVersionCheck.MatchesAdvertised(path, advertised, _config.RunningVersion))
            {
                throw new UpdateFailedException("The new program version does not match the update.", _mutated);
            }
        }

        private int Fail(string message, string? relaunchPath, bool waitForParent, HelperInvocation? invocation = null)
        {
            if (waitForParent)
            {
                WaitForParent();
            }

            CloseNotice();
            WriteError(message);
            if (_parentExited && relaunchPath is not null && (invocation is null || !PathSafety.SamePath(relaunchPath, invocation.PendingPath)))
            {
                TryRelaunchVerified(relaunchPath);
            }

            return 1;
        }

        private void TryRelaunchVerified(string path)
        {
            try
            {
                if (PathSafety.IsReparse(path) || !File.Exists(path))
                {
                    return;
                }

                var check = BackupVerifier.Verify(path, _config.RunningVersion, _config.RunningVersion, _config.RunningVersion);
                if (!check.Accepted)
                {
                    return;
                }

                LaunchSafety.Start(path, []);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or InvalidOperationException
                or Win32Exception
                or ArgumentException)
            {
            }
        }

        private void ShowNotice()
        {
            if (!_config.ShowUpdatingNotice || _notice is not null)
            {
                return;
            }

            var notice = new UpdatingNotice();
            try
            {
                notice.Show(NoticeText(), _config.AccentColor, _parent?.MainWindowHandle ?? IntPtr.Zero);
                _notice = notice;
            }
            catch (Exception exception) when (exception is InvalidOperationException
                or TimeoutException
                or Win32Exception
                or EntryPointNotFoundException)
            {
                notice.Dispose();
            }
        }

        private string NoticeText()
        {
            try
            {
                return string.Format(CultureInfo.InvariantCulture, _config.UpdatingNoticeFormat, _config.DisplayName);
            }
            catch (FormatException)
            {
                return "Updating " + _config.DisplayName + "\u2026";
            }
        }

        private void CloseNotice()
        {
            _notice?.Close();
        }

        private void CaptureParent(int pid)
        {
            try
            {
                _parent = Process.GetProcessById(pid);
            }
            catch (ArgumentException)
            {
                _parentExited = true;
                return;
            }

            try
            {
                if (_parent.HasExited)
                {
                    _parentExited = true;
                    return;
                }

                try
                {
                    _parentImage = _parent.MainModule?.FileName;
                }
                catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
                {
                }
            }
            catch (InvalidOperationException)
            {
                _parentExited = true;
            }
        }

        private string? ParentConflict(HelperInvocation invocation)
        {
            if (_parentImage is null)
            {
                return null;
            }

            try
            {
                if (PathSafety.SamePath(_parentImage, invocation.PendingPath))
                {
                    return "The update was refused because the pending file is the running program. Nothing was changed.";
                }

                var folder = Path.GetDirectoryName(_parentImage);
                if (!string.IsNullOrEmpty(folder) && !PathSafety.SamePath(folder, invocation.TargetFolder))
                {
                    return "The update folder is not the application folder. Nothing was changed.";
                }
            }
            catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
            {
                return "The update folder could not be checked. Nothing was changed.";
            }

            return null;
        }

        private string? SafeParentImage(HelperInvocation invocation)
        {
            if (_parentImage is null)
            {
                return null;
            }

            try
            {
                if (PathSafety.SamePath(_parentImage, invocation.PendingPath))
                {
                    return null;
                }
            }
            catch (Exception exception) when (exception is ArgumentException or IOException)
            {
                return null;
            }

            return _parentImage;
        }

        private bool WaitForParent()
        {
            if (_parentExited || _parent is null)
            {
                _parentExited = true;
                return true;
            }

            try
            {
                if (_parent.HasExited || _parent.WaitForExit(HelperTiming.ParentExitWait))
                {
                    _parentExited = true;
                    return true;
                }
            }
            catch (InvalidOperationException)
            {
                _parentExited = true;
                return true;
            }

            return false;
        }

        private bool ConfigPathsAreReal(HelperInvocation invocation)
        {
            try
            {
                if (!Path.IsPathRooted(_config.SettingsDirectory) || !Path.IsPathRooted(_config.StagingDirectory))
                {
                    return false;
                }

                if (PathSafety.AnyComponentIsReparsePoint(_config.SettingsDirectory)
                    || PathSafety.AnyComponentIsReparsePoint(_config.StagingDirectory))
                {
                    return false;
                }

                Directory.CreateDirectory(_config.SettingsDirectory);
                return PathSafety.IsDirectory(_config.SettingsDirectory)
                    && PathSafety.IsDirectory(_config.StagingDirectory)
                    && PathSafety.SamePath(_config.StagingDirectory, Path.GetDirectoryName(invocation.PendingPath)!);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return false;
            }
        }

        private bool PackageMatches(HelperInvocation invocation)
        {
            var zip = invocation.PendingFileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            if (invocation.Mode == InstallMode.Installed)
            {
                return !zip;
            }

            return _config.PortablePackage == PortablePackage.Zip ? zip : !zip;
        }

        private string TargetExe(HelperInvocation invocation) =>
            Path.Combine(invocation.TargetFolder, _config.ApplicationExecutableName);

        private ArtifactExpectation Expectation(HelperInvocation invocation)
        {
            var name = invocation.PendingFileName;
            var hash = invocation.Sha256Hex;
            var sidecar = hash + "  " + name + "\n";
            return new ArtifactExpectation(name, sidecar, hash, null, invocation.AdvertisedVersion, _config.RunningVersion);
        }

        private HashSet<string> UserDataSet(string targetFolder)
        {
            var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var relative in _config.UserDataRelativePaths)
            {
                var value = relative.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar)
                    .Trim(Path.DirectorySeparatorChar);
                if (value.Length > 0 && !PathSafety.HasDotSegment(value) && !Path.IsPathRooted(relative))
                {
                    excluded.Add(value);
                }
            }

            AddInside(excluded, targetFolder, _config.SettingsDirectory);
            AddInside(excluded, targetFolder, _config.StagingDirectory);
            return excluded;
        }

        private static void AddInside(HashSet<string> excluded, string root, string candidate)
        {
            try
            {
                if (!PathSafety.IsInsideDirectory(candidate, root))
                {
                    return;
                }

                var relative = Path.GetRelativePath(PathSafety.Normalize(root), PathSafety.Normalize(candidate));
                relative = relative.Trim(Path.DirectorySeparatorChar);
                if (relative.Length > 0 && !PathSafety.HasDotSegment(relative))
                {
                    excluded.Add(relative);
                }
            }
            catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
            {
            }
        }

        private static bool IsUserData(string relative, HashSet<string> excluded)
        {
            foreach (var item in excluded)
            {
                if (relative.Equals(item, StringComparison.OrdinalIgnoreCase)
                    || relative.StartsWith(item + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static List<string> ListRelativeFiles(string root)
        {
            var files = new List<string>();
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                var directory = pending.Pop();
                foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    if (PathSafety.IsReparse(entry))
                    {
                        throw new InvalidDataException("The archive staging folder contains a reparse point.");
                    }

                    if (Directory.Exists(entry))
                    {
                        pending.Push(entry);
                        continue;
                    }

                    files.Add(Path.GetRelativePath(root, entry));
                }
            }

            return files;
        }

        private static string FindContainedExe(string root, string exeName)
        {
            var direct = Path.Combine(root, exeName);
            if (File.Exists(direct) && !PathSafety.IsReparse(direct))
            {
                return direct;
            }

            string? match = null;
            foreach (var relative in ListRelativeFiles(root))
            {
                if (!relative.EndsWith(exeName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (relative.Length != exeName.Length
                    && !relative.EndsWith(Path.DirectorySeparatorChar + exeName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (match is not null)
                {
                    throw new InvalidDataException("The archive contains more than one application executable.");
                }

                match = Path.Combine(root, relative);
            }

            return match ?? throw new InvalidDataException("The archive does not contain the application executable.");
        }

        private static void CopyVerified(Stream source, string destination, string expectedHash)
        {
            source.Position = 0;
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(buffer, 0, read);
                hasher.AppendData(buffer, 0, read);
            }

            var actual = Convert.ToHexStringLower(hasher.GetHashAndReset());
            if (!string.Equals(actual, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The update file hash changed.");
            }
        }

        private void CleanupWorkFiles()
        {
            if (_incoming is not null)
            {
                DeleteInsideStaging(_incoming);
                _incoming = null;
            }

            if (_extract is not null)
            {
                DeleteInsideStaging(_extract);
                _extract = null;
            }
        }

        private void DeleteInsideStaging(string path)
        {
            try
            {
                if (!PathSafety.IsInsideDirectory(path, _config.StagingDirectory) || PathSafety.IsReparse(path))
                {
                    return;
                }
            }
            catch (Exception exception) when (exception is ArgumentException or IOException)
            {
                return;
            }

            FileReplace.TryDelete(path);
        }

        private static bool IsFileNameOnly(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 180 || name is "." or ".." || name.Contains("..", StringComparison.Ordinal))
            {
                return false;
            }

            if (WindowsNames.IsDeviceName(name))
            {
                return false;
            }

            foreach (var character in name)
            {
                if (character is '\\' or '/' or ':' or '"' or '\0')
                {
                    return false;
                }
            }

            return true;
        }
    }

    private sealed class UpdateFailedException : Exception
    {
        public UpdateFailedException(string message, bool mutated)
            : base(message) =>
            Mutated = mutated;

        public bool Mutated { get; }
    }
}
