using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace UpdateKit.E2E;

internal static class CanonicalPaths
{
    public static string Canonicalize(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        try
        {
            var resolved = new DirectoryInfo(full).ResolveLinkTarget(returnFinalTarget: true);
            if (!string.IsNullOrWhiteSpace(resolved?.FullName))
            {
                full = Path.TrimEndingDirectorySeparator(resolved.FullName);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        var finalPath = TryFinalPath(full);
        if (!string.IsNullOrWhiteSpace(finalPath))
        {
            full = Path.TrimEndingDirectorySeparator(finalPath);
        }

        return full;
    }

    private static string? TryFinalPath(string path)
    {
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 1,
                (FileOptions)0x02000000);
            var buffer = new char[4096];
            var count = GetFinalPathNameByHandleW(stream.SafeFileHandle, buffer, buffer.Length, 0);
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
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern int GetFinalPathNameByHandleW(SafeFileHandle handle, char[] buffer, int length, int flags);
}
