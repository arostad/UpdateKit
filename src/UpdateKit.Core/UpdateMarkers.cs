using System.Globalization;
using System.Text;

namespace UpdateKit;

public readonly record struct PendingMarker(
    AppVersion Previous,
    AppVersion NewVersion,
    InstallMode Mode,
    bool Started,
    string BackupFileName);

/// <summary>
/// Marker files in the settings directory. They are hints only: a path is never read from one.
/// Writes are a create-new temp file moved over the destination. Symlinks and other reparse points are ignored.
/// </summary>
public static class UpdateMarkers
{
    public const string PendingFileName = "update-pending.txt";

    public const string HealthyFileName = "update-healthy.txt";

    public const string SuccessFileName = "update-success.txt";

    public const string ErrorFileName = "update-error.txt";

    public const int MaxMarkerBytes = 4096;

    public const int MaxErrorBytes = 16 * 1024;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static void WritePending(string settingsDirectory, PendingMarker marker)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsDirectory);
        if (!IsBackupFileName(marker.BackupFileName))
        {
            throw new ArgumentException("The backup name must be a file name inside the staging directory.", nameof(marker));
        }

        var body = string.Create(
            CultureInfo.InvariantCulture,
            $"previous={marker.Previous}\nnew={marker.NewVersion}\nmode={marker.Mode}\nstarted={(marker.Started ? "1" : "0")}\nbackup={marker.BackupFileName}\n");
        WriteAtomic(settingsDirectory, PendingFileName, body);
    }

    public static PendingMarker? ReadPending(string settingsDirectory)
    {
        var text = ReadMarker(settingsDirectory, PendingFileName, MaxMarkerBytes);
        if (text is null)
        {
            return null;
        }

        string? previous = null;
        string? next = null;
        string? mode = null;
        string? started = null;
        string? backup = null;
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        foreach (var raw in lines)
        {
            if (raw.Length == 0)
            {
                continue;
            }

            var split = raw.IndexOf('=');
            if (split <= 0 || raw.IndexOf('=', split + 1) >= 0)
            {
                return null;
            }

            var key = raw[..split];
            var value = raw[(split + 1)..];
            switch (key)
            {
                case "previous" when previous is null:
                    previous = value;
                    break;
                case "new" when next is null:
                    next = value;
                    break;
                case "mode" when mode is null:
                    mode = value;
                    break;
                case "started" when started is null:
                    started = value;
                    break;
                case "backup" when backup is null:
                    backup = value;
                    break;
                default:
                    return null;
            }
        }

        if (previous is null || next is null || mode is null || started is null || backup is null)
        {
            return null;
        }

        if (!AppVersion.TryParse(previous, out var previousVersion)
            || !AppVersion.TryParse(next, out var newVersion))
        {
            return null;
        }

        if (mode is not (nameof(InstallMode.Portable) or nameof(InstallMode.Installed)))
        {
            return null;
        }

        if (started is not ("0" or "1"))
        {
            return null;
        }

        // A backup value with a separator or ".." is ignored. The full path is never taken from the file.
        if (!IsBackupFileName(backup))
        {
            return null;
        }

        return new PendingMarker(
            previousVersion,
            newVersion,
            mode == nameof(InstallMode.Installed) ? InstallMode.Installed : InstallMode.Portable,
            started == "1",
            backup);
    }

    public static bool MarkStarted(string settingsDirectory)
    {
        var marker = ReadPending(settingsDirectory);
        if (marker is null)
        {
            return false;
        }

        if (!marker.Value.Started)
        {
            WritePending(settingsDirectory, marker.Value with { Started = true });
        }

        return true;
    }

    public static void DeletePending(string settingsDirectory) => DeleteMarker(settingsDirectory, PendingFileName);

    public static void WriteHealthy(string settingsDirectory, AppVersion version) =>
        WriteAtomic(settingsDirectory, HealthyFileName, version.ToString() + "\n");

    public static AppVersion? ReadHealthy(string settingsDirectory) => ReadVersion(settingsDirectory, HealthyFileName);

    public static void DeleteHealthy(string settingsDirectory) => DeleteMarker(settingsDirectory, HealthyFileName);

    public static void WriteSuccess(string settingsDirectory, AppVersion version) =>
        WriteAtomic(settingsDirectory, SuccessFileName, version.ToString() + "\n");

    public static AppVersion? ReadSuccess(string settingsDirectory) => ReadVersion(settingsDirectory, SuccessFileName);

    public static void DeleteSuccess(string settingsDirectory) => DeleteMarker(settingsDirectory, SuccessFileName);

    public static void WriteError(string settingsDirectory, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsDirectory);
        if (string.IsNullOrWhiteSpace(message))
        {
            message = "The update failed.";
        }

        WriteAtomic(settingsDirectory, ErrorFileName, message.Trim() + "\n");
    }

    /// <summary>
    /// Reads and deletes <c>update-error.txt</c> and any legacy error files.
    /// Reparse points are left untouched. The returned text is never opened as a path.
    /// </summary>
    public static string? ReadAndDeleteError(string settingsDirectory, IReadOnlyList<string>? legacyErrorPaths)
    {
        var parts = new List<string>();
        var primary = ReadAndDeleteOne(Path.Combine(settingsDirectory, ErrorFileName), MaxErrorBytes);
        if (!string.IsNullOrWhiteSpace(primary))
        {
            parts.Add(primary.Trim());
        }

        if (legacyErrorPaths is not null)
        {
            foreach (var legacy in legacyErrorPaths)
            {
                if (string.IsNullOrWhiteSpace(legacy))
                {
                    continue;
                }

                var text = ReadAndDeleteOne(legacy, MaxErrorBytes);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    parts.Add(text.Trim());
                }
            }
        }

        return parts.Count == 0 ? null : string.Join("\n\n", parts);
    }

    /// <summary>
    /// Resolves a backup file name under the staging directory.
    /// Returns false when the name contains a separator, <c>..</c>, or is not a backup name.
    /// </summary>
    public static bool TryResolveBackupPath(string stagingDirectory, string backupFileName, out string fullPath)
    {
        fullPath = "";
        if (!IsBackupFileName(backupFileName) || string.IsNullOrWhiteSpace(stagingDirectory))
        {
            return false;
        }

        try
        {
            if (!PathSafety.IsDirectory(stagingDirectory) || PathSafety.AnyComponentIsReparsePoint(stagingDirectory))
            {
                return false;
            }

            var combined = Path.Combine(PathSafety.Normalize(stagingDirectory), backupFileName);
            if (!PathSafety.IsInsideDirectory(combined, stagingDirectory))
            {
                return false;
            }

            if (PathSafety.IsReparse(combined) || PathSafety.AnyComponentIsReparsePoint(combined))
            {
                return false;
            }

            fullPath = PathSafety.Normalize(combined);
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    public static bool IsBackupFileName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Contains("..", StringComparison.Ordinal) || name.Length > 80)
        {
            return false;
        }

        foreach (var character in name)
        {
            if (character is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '-')
            {
                continue;
            }

            return false;
        }

        const string prefix = "backup-";
        var stem = name;
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            stem = name[..^4];
            if (stem.Contains('.', StringComparison.Ordinal))
            {
                return false;
            }
        }
        else if (name.Contains('.', StringComparison.Ordinal))
        {
            return false;
        }

        if (!stem.StartsWith(prefix, StringComparison.Ordinal) || stem.Length != prefix.Length + 32)
        {
            return false;
        }

        return PathSafety.IsHex(stem[prefix.Length..], 32) && !WindowsNames.IsDeviceName(name);
    }

    private static AppVersion? ReadVersion(string settingsDirectory, string fileName)
    {
        var text = ReadMarker(settingsDirectory, fileName, MaxMarkerBytes);
        if (text is null)
        {
            return null;
        }

        var line = text.Trim();
        if (line.Contains('\n', StringComparison.Ordinal) || line.Contains('\r', StringComparison.Ordinal))
        {
            return null;
        }

        return AppVersion.TryParse(line, out var version) ? version : null;
    }

    private static string? ReadMarker(string settingsDirectory, string fileName, int maxBytes)
    {
        if (string.IsNullOrWhiteSpace(settingsDirectory))
        {
            return null;
        }

        return ReadAndDeleteOne(Path.Combine(settingsDirectory, fileName), maxBytes, delete: false);
    }

    private static string? ReadAndDeleteOne(string path, int maxBytes, bool delete = true)
    {
        if (!PathSafety.TryGetAttributes(path, out var attributes))
        {
            return null;
        }

        if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) != 0)
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > maxBytes)
            {
                if (delete)
                {
                    stream.Dispose();
                    DeleteFileIfOrdinary(path);
                    return "The update error was too large to show.";
                }

                return null;
            }

            var buffer = new byte[stream.Length];
            stream.ReadExactly(buffer);
            var text = Utf8.GetString(buffer);
            if (delete)
            {
                stream.Dispose();
                DeleteFileIfOrdinary(path);
            }

            return text;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return null;
        }
    }

    private static void DeleteMarker(string settingsDirectory, string fileName)
    {
        if (string.IsNullOrWhiteSpace(settingsDirectory))
        {
            return;
        }

        DeleteFileIfOrdinary(Path.Combine(settingsDirectory, fileName));
    }

    private static void DeleteFileIfOrdinary(string path)
    {
        if (!PathSafety.TryGetAttributes(path, out var attributes))
        {
            return;
        }

        if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) != 0)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void WriteAtomic(string directory, string fileName, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (PathSafety.AnyComponentIsReparsePoint(directory) || (PathSafety.Exists(directory) && !PathSafety.IsDirectory(directory)))
        {
            throw new IOException("The settings folder is not a real directory.");
        }

        Directory.CreateDirectory(directory);
        if (!PathSafety.IsDirectory(directory))
        {
            throw new IOException("The settings folder is not a real directory.");
        }

        var destination = Path.Combine(directory, fileName);
        if (PathSafety.IsReparse(destination))
        {
            throw new IOException("The marker is a reparse point.");
        }

        var temporary = Path.Combine(directory, fileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var bytes = Utf8.GetBytes(content);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, destination, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(temporary) && !PathSafety.IsReparse(temporary))
                {
                    File.Delete(temporary);
                }
            }
            catch (IOException)
            {
            }

            throw;
        }
    }
}
