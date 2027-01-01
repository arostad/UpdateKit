namespace UpdateKit;

internal static class FileReplace
{
    public static void CopyCreateNew(string source, string destination)
    {
        using var input = new FileStream(
            source,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        CopyCreateNew(input, destination);
    }

    public static void CopyCreateNew(Stream source, string destination)
    {
        ArgumentNullException.ThrowIfNull(source);
        var directory = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (source.CanSeek)
        {
            source.Position = 0;
        }

        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        source.CopyTo(output);
    }

    public static void ReplaceWithRetries(string source, string destination)
    {
        var directory = Path.GetDirectoryName(destination);
        if (string.IsNullOrEmpty(directory))
        {
            throw new IOException("The destination folder is not valid.");
        }

        if (PathSafety.IsReparse(destination))
        {
            throw new IOException("The destination is a reparse point.");
        }

        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(
            directory,
            "." + Path.GetFileName(destination) + "." + Guid.NewGuid().ToString("N") + ".new");
        CopyCreateNew(source, temporary);
        try
        {
            Retry(() =>
            {
                if (PathSafety.IsReparse(destination))
                {
                    throw new IOException("The destination is a reparse point.");
                }

                File.Move(temporary, destination, overwrite: true);
            });
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    public static void Retry(Action action)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < HelperTiming.FileLockAttempts; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                last = exception;
                if (attempt + 1 == HelperTiming.FileLockAttempts)
                {
                    break;
                }

                Thread.Sleep(HelperTiming.FileLockDelay);
            }
        }

        throw last ?? new IOException("The file stayed locked.");
    }

    public static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path) || PathSafety.IsReparse(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
            else if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
