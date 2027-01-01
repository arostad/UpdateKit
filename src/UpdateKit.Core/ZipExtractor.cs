using System.IO.Compression;

namespace UpdateKit;

public static class ZipExtractor
{
    public const int MaxEntries = 10_000;

    public const long MaxExtractedBytes = 2L * 1024 * 1024 * 1024;

    public static void Extract(string zipPath, string destinationDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);
        using var stream = File.Open(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Extract(stream, destinationDirectory);
    }

    public static void Extract(Stream zip, string destinationDirectory)
    {
        ArgumentNullException.ThrowIfNull(zip);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        var destination = Path.GetFullPath(destinationDirectory);
        RejectReparse(destination);
        Directory.CreateDirectory(destination);
        RejectReparse(destination);

        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count > MaxEntries)
        {
            throw new InvalidDataException("The archive has too many entries.");
        }

        long declared = 0;
        foreach (var entry in archive.Entries)
        {
            ValidateEntry(destination, entry);
            if (entry.Length < 0)
            {
                throw new InvalidDataException("The archive entry size is not valid.");
            }

            declared += entry.Length;
            if (declared > MaxExtractedBytes)
            {
                throw new InvalidDataException("The archive is larger than the extraction cap.");
            }
        }

        var created = new List<string>();
        try
        {
            long actual = 0;
            foreach (var entry in archive.Entries)
            {
                var target = SafeTarget(destination, entry.FullName);
                if (IsDirectoryEntry(entry))
                {
                    Directory.CreateDirectory(target);
                    RejectReparse(target);
                    created.Add(target);
                    continue;
                }

                var parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                    RejectReparse(parent);
                }

                using var input = entry.Open();
                using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                actual += CopyLimited(input, output, MaxExtractedBytes - actual);
                created.Add(target);
            }
        }
        catch
        {
            for (var index = created.Count - 1; index >= 0; index--)
            {
                try
                {
                    if (File.Exists(created[index]))
                    {
                        File.Delete(created[index]);
                    }
                    else if (Directory.Exists(created[index]))
                    {
                        Directory.Delete(created[index], recursive: false);
                    }
                }
                catch (IOException)
                {
                    // Best effort. The exception from the failed extract still propagates.
                }
            }

            throw;
        }
    }

    private static void ValidateEntry(string destination, ZipArchiveEntry entry)
    {
        var name = entry.FullName ?? "";
        if (name.Length == 0 || name.Contains('\0') || name.Contains(':'))
        {
            throw new InvalidDataException("The archive entry name is not allowed.");
        }

        if (name[0] is '/' or '\\'
            || name.StartsWith("//", StringComparison.Ordinal)
            || name.StartsWith("\\\\", StringComparison.Ordinal)
            || Path.IsPathRooted(name))
        {
            throw new InvalidDataException("The archive entry path is absolute.");
        }

        var segments = name.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            throw new InvalidDataException("The archive entry name is not allowed.");
        }

        foreach (var segment in segments)
        {
            if (segment is "." or "..")
            {
                throw new InvalidDataException("The archive entry path is not allowed.");
            }

            if (WindowsNames.IsDeviceName(segment))
            {
                throw new InvalidDataException("The archive entry name is not allowed.");
            }
        }

        var attributes = entry.ExternalAttributes;
        if ((attributes & 0x400) != 0)
        {
            throw new InvalidDataException("The archive entry is a reparse point.");
        }

        var unixMode = (attributes >> 16) & 0xFFFF;
        if ((unixMode & 0xF000) == 0xA000)
        {
            throw new InvalidDataException("The archive entry is a symlink.");
        }

        var target = SafeTarget(destination, name);
        var root = destination.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(target);
        if (IsDirectoryEntry(entry) && !full.EndsWith(Path.DirectorySeparatorChar))
        {
            full += Path.DirectorySeparatorChar;
        }

        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The archive entry escapes the destination.");
        }
    }

    private static string SafeTarget(string destination, string entryName)
    {
        var relative = entryName.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        relative = relative.TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return Path.Combine(destination, relative);
    }

    private static bool IsDirectoryEntry(ZipArchiveEntry entry) =>
        entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');

    private static long CopyLimited(Stream input, Stream output, long maxBytes)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw new InvalidDataException("The archive is larger than the extraction cap.");
            }

            output.Write(buffer, 0, read);
        }

        return total;
    }

    private static void RejectReparse(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return;
        }

        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException("The destination is a reparse point.");
        }
    }
}
