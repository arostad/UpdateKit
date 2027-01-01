using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace UpdateKit;

/// <summary>
/// Canonical paths and reparse checks shared by argument parsing, markers, and the helper.
/// A path component with FileAttributes.ReparsePoint is never followed.
/// </summary>
internal static class PathSafety
{
    public static bool IsHex(string text, int length)
    {
        if (text.Length != length)
        {
            return false;
        }

        foreach (var character in text)
        {
            if (character is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F'))
            {
                continue;
            }

            return false;
        }

        return true;
    }

    public static string Normalize(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(path);
        return TrimTrailingSeparators(full);
    }

    public static string Canonical(string path)
    {
        var full = Normalize(path);
        if (!Exists(full))
        {
            return full;
        }

        try
        {
            using var stream = new FileStream(
                full,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 1,
                // FILE_FLAG_BACKUP_SEMANTICS: open a directory handle for GetFinalPathNameByHandle.
                (FileOptions)0x02000000);
            var finalPath = FinalPath(stream.SafeFileHandle);
            if (!string.IsNullOrEmpty(finalPath))
            {
                return TrimTrailingSeparators(finalPath);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        return full;
    }

    public static bool SamePath(string left, string right) =>
        string.Equals(Canonical(left), Canonical(right), StringComparison.OrdinalIgnoreCase);

    public static bool IsInsideDirectory(string path, string directory)
    {
        var root = Canonical(directory);
        var full = Canonical(path);
        var prefix = root + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    public static bool Exists(string path) => TryGetAttributes(path, out _);

    public static bool TryGetAttributes(string path, out FileAttributes attributes)
    {
        try
        {
            attributes = File.GetAttributes(path);
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            attributes = default;
            return false;
        }
    }

    public static bool IsReparse(string path) =>
        TryGetAttributes(path, out var attributes) && (attributes & FileAttributes.ReparsePoint) != 0;

    public static bool IsDirectory(string path) =>
        TryGetAttributes(path, out var attributes)
        && (attributes & FileAttributes.Directory) != 0
        && (attributes & FileAttributes.ReparsePoint) == 0;

    /// <summary>
    /// True when the path or any existing ancestor is a symlink, junction, or other reparse point.
    /// Missing leaf components are ignored. The walk stops at the first reparse point.
    /// </summary>
    public static bool AnyComponentIsReparsePoint(string path)
    {
        var full = Normalize(path);
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root))
        {
            return false;
        }

        var current = TrimTrailingSeparators(root);
        if (current.Length == 0)
        {
            current = root;
        }

        var remainder = full.Length > root.Length ? full[root.Length..] : "";
        var segments = remainder.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);
            if (!TryGetAttributes(current, out var attributes))
            {
                return false;
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                return true;
            }
        }

        return false;
    }

    public static bool HasDotSegment(string path)
    {
        var segments = path.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            if (segment is "." or "..")
            {
                return true;
            }
        }

        return false;
    }

    public static string TrimTrailingSeparators(string path)
    {
        if (path.Length <= 1)
        {
            return path;
        }

        var root = Path.GetPathRoot(path);
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (root is not null && trimmed.Length < root.Length)
        {
            return root;
        }

        return trimmed.Length == 0 ? path : trimmed;
    }

    private static string? FinalPath(SafeFileHandle handle)
    {
        var buffer = new char[4096];
        var count = GetFinalPathNameByHandleW(handle, buffer, buffer.Length, 0);
        if (count <= 0 || count >= buffer.Length)
        {
            return null;
        }

        var value = new string(buffer, 0, count);
        if (value.StartsWith(@"\\?\UNC\", StringComparison.Ordinal))
        {
            return @"\\" + value[8..];
        }

        if (value.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return value[4..];
        }

        return value;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern int GetFinalPathNameByHandleW(SafeFileHandle handle, char[] buffer, int length, int flags);
}
