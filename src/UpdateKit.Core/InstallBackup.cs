namespace UpdateKit;

/// <summary>
/// A backup of the portable exe, or of the application files in a folder.
/// User-data paths are not copied and are not removed on restore.
/// </summary>
internal sealed class InstallBackup
{
    private readonly HashSet<string> _excluded;

    private InstallBackup(string name, string fullPath, bool singleFile, HashSet<string> excluded)
    {
        Name = name;
        FullPath = fullPath;
        IsSingleFile = singleFile;
        _excluded = excluded;
    }

    public string Name { get; }

    public string FullPath { get; }

    public bool IsSingleFile { get; }

    public static InstallBackup CreateSingleFile(string sourceExecutable, string stagingDirectory)
    {
        var name = "backup-" + Guid.NewGuid().ToString("N") + ".exe";
        var destination = Path.Combine(stagingDirectory, name);
        try
        {
            FileReplace.CopyCreateNew(sourceExecutable, destination);
        }
        catch
        {
            FileReplace.TryDelete(destination);
            throw;
        }

        return new InstallBackup(name, destination, singleFile: true, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
    }

    public static InstallBackup CreateFolder(
        string targetFolder,
        string stagingDirectory,
        string applicationExecutableName,
        IReadOnlyList<string> userDataRelativePaths,
        string? settingsDirectory)
    {
        var name = "backup-" + Guid.NewGuid().ToString("N");
        var destination = Path.Combine(stagingDirectory, name);
        Directory.CreateDirectory(destination);
        var excluded = BuildExclusions(targetFolder, userDataRelativePaths, settingsDirectory, stagingDirectory);
        try
        {
            var files = ListFiles(targetFolder, excluded);
            foreach (var relative in files)
            {
                var source = Path.Combine(targetFolder, relative);
                var copy = Path.Combine(destination, relative);
                var parent = Path.GetDirectoryName(copy);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                FileReplace.CopyCreateNew(source, copy);
            }

            var exeBackedUp = files.Any(relative =>
                relative.Equals(applicationExecutableName, StringComparison.OrdinalIgnoreCase));
            if (!exeBackedUp)
            {
                throw new IOException("The application executable was not in the backup.");
            }

            return new InstallBackup(name, destination, singleFile: false, excluded);
        }
        catch
        {
            FileReplace.TryDelete(destination);
            throw;
        }
    }

    public BackupVerification Verify(string applicationExecutableName, AppVersion recorded, AppVersion running, AppVersion replaced) =>
        VerifyAt(FullPath, applicationExecutableName, recorded, running, replaced);

    public static BackupVerification VerifyAt(
        string backupPath,
        string applicationExecutableName,
        AppVersion recorded,
        AppVersion running,
        AppVersion replaced)
    {
        if (PathSafety.IsReparse(backupPath) || PathSafety.AnyComponentIsReparsePoint(backupPath))
        {
            return BackupVerification.Reject("reparse");
        }

        var exe = PathSafety.IsDirectory(backupPath)
            ? Path.Combine(backupPath, applicationExecutableName)
            : backupPath;
        if (!File.Exists(exe) || PathSafety.IsReparse(exe))
        {
            return BackupVerification.Reject("missing");
        }

        return BackupVerifier.Verify(exe, recorded, running, replaced);
    }

    public void Restore(string targetFolder, string applicationExecutableName) =>
        RestoreAt(FullPath, targetFolder, applicationExecutableName, _excluded);

    public static void RestoreFromPath(
        string backupPath,
        string targetFolder,
        string applicationExecutableName,
        IReadOnlyList<string> userDataRelativePaths,
        string? settingsDirectory,
        string stagingDirectory)
    {
        var excluded = BuildExclusions(targetFolder, userDataRelativePaths, settingsDirectory, stagingDirectory);
        RestoreAt(backupPath, targetFolder, applicationExecutableName, excluded);
    }

    private static void RestoreAt(string backupPath, string targetFolder, string applicationExecutableName, HashSet<string> excluded)
    {
        if (PathSafety.IsReparse(backupPath))
        {
            throw new IOException("The backup is a reparse point.");
        }

        if (!PathSafety.IsDirectory(backupPath))
        {
            var destination = Path.Combine(targetFolder, applicationExecutableName);
            FileReplace.ReplaceWithRetries(backupPath, destination);
            return;
        }

        var snapshot = ListFiles(backupPath, []);
        foreach (var relative in snapshot)
        {
            if (IsExcluded(relative, excluded))
            {
                continue;
            }

            var source = Path.Combine(backupPath, relative);
            var destination = Path.Combine(targetFolder, relative);
            if (PathSafety.IsReparse(source) || PathSafety.IsReparse(destination))
            {
                throw new IOException("The backup restore hit a reparse point.");
            }

            FileReplace.ReplaceWithRetries(source, destination);
        }

        var snapshotNames = new HashSet<string>(snapshot, StringComparer.OrdinalIgnoreCase);
        foreach (var relative in ListFiles(targetFolder, excluded))
        {
            if (snapshotNames.Contains(relative))
            {
                continue;
            }

            var extra = Path.Combine(targetFolder, relative);
            if (!PathSafety.IsReparse(extra))
            {
                FileReplace.TryDelete(extra);
            }
        }
    }

    public void Delete() => FileReplace.TryDelete(FullPath);

    private static HashSet<string> BuildExclusions(
        string targetFolder,
        IReadOnlyList<string> userDataRelativePaths,
        string? settingsDirectory,
        string stagingDirectory)
    {
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var relative in userDataRelativePaths)
        {
            if (!TryNormalizeRelative(relative, out var normal))
            {
                throw new ArgumentException("A user-data path is not a relative path inside the install folder.");
            }

            excluded.Add(normal);
        }

        AddIfInside(excluded, targetFolder, settingsDirectory);
        AddIfInside(excluded, targetFolder, stagingDirectory);
        return excluded;
    }

    private static void AddIfInside(HashSet<string> excluded, string targetFolder, string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return;
        }

        try
        {
            if (!PathSafety.IsInsideDirectory(candidate, targetFolder))
            {
                return;
            }

            var relative = Path.GetRelativePath(PathSafety.Normalize(targetFolder), PathSafety.Normalize(candidate));
            if (TryNormalizeRelative(relative, out var normal))
            {
                excluded.Add(normal);
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
        }
    }

    private static bool TryNormalizeRelative(string? relative, out string normal)
    {
        normal = "";
        if (string.IsNullOrWhiteSpace(relative))
        {
            return false;
        }

        var value = relative.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        value = value.Trim(Path.DirectorySeparatorChar);
        if (value.Length == 0 || Path.IsPathRooted(relative) || PathSafety.HasDotSegment(value))
        {
            return false;
        }

        normal = value;
        return true;
    }

    private static bool IsExcluded(string relative, HashSet<string> excluded)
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

    private static List<string> ListFiles(string root, HashSet<string> excluded)
    {
        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                var relative = Path.GetRelativePath(root, entry);
                if (IsExcluded(relative, excluded))
                {
                    continue;
                }

                if (PathSafety.IsReparse(entry))
                {
                    throw new IOException("The install folder contains a reparse point.");
                }

                if (Directory.Exists(entry))
                {
                    pending.Push(entry);
                    continue;
                }

                if (File.Exists(entry))
                {
                    files.Add(relative);
                }
            }
        }

        files.Sort(StringComparer.OrdinalIgnoreCase);
        return files;
    }
}
