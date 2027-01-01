using System.Diagnostics;
using System.Security.Cryptography;

namespace UpdateKit;

public readonly record struct HelperLaunch(string HelperPath, Process Process);

/// <summary>
/// Copies the running executable into the staging directory and starts that copy as the helper.
/// </summary>
public static class HelperLauncher
{
    public const string HelperPrefix = "UpdateKit-helper-";

    public static HelperLaunch StageAndLaunchHelper(
        string runningExecutablePath,
        string stagingDirectory,
        string verb,
        string pendingFileName,
        string targetFolder,
        string sha256Hex,
        int parentProcessId,
        AppVersion advertisedVersion)
    {
        var arguments = new[]
        {
            verb,
            pendingFileName,
            targetFolder,
            sha256Hex,
            parentProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            advertisedVersion.ToString(),
        };
        var helperPath = StageHelperCopy(runningExecutablePath, stagingDirectory);
        var process = LaunchHelper(helperPath, arguments);
        return new HelperLaunch(helperPath, process);
    }

    public static string StageHelperCopy(string runningExecutablePath, string stagingDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runningExecutablePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(stagingDirectory);
        if (!File.Exists(runningExecutablePath))
        {
            throw new FileNotFoundException("The running program was not found.", runningExecutablePath);
        }

        if (PathSafety.AnyComponentIsReparsePoint(stagingDirectory) || (PathSafety.Exists(stagingDirectory) && !PathSafety.IsDirectory(stagingDirectory)))
        {
            throw new IOException("The staging folder is not a real directory.");
        }

        Directory.CreateDirectory(stagingDirectory);
        if (!PathSafety.IsDirectory(stagingDirectory))
        {
            throw new IOException("The staging folder is not a real directory.");
        }

        var destination = Path.Combine(stagingDirectory, HelperPrefix + Guid.NewGuid().ToString("N") + ".exe");
        try
        {
            CopyByteForByte(runningExecutablePath, destination);
            CopyHelperDependencies(runningExecutablePath, stagingDirectory);
        }
        catch
        {
            FileReplace.TryDelete(destination);
            throw;
        }

        return destination;
    }

    public static Process LaunchHelper(string helperPath, IReadOnlyList<string> arguments)
    {
        if (arguments is null || arguments.Count != HelperArguments.ArgumentCount || !HelperArguments.IsApplyVerb(arguments[0]))
        {
            throw new ArgumentException("The helper requires the six update arguments.", nameof(arguments));
        }

        return LaunchSafety.Start(helperPath, arguments);
    }

    public static ProcessStartInfo CreateStartInfo(string helperPath, IReadOnlyList<string> arguments)
    {
        if (arguments is null || arguments.Count != HelperArguments.ArgumentCount)
        {
            throw new ArgumentException("The helper requires the six update arguments.", nameof(arguments));
        }

        return LaunchSafety.CreateStartInfo(helperPath, arguments);
    }

    /// <summary>
    /// Deletes <c>UpdateKit-helper-&lt;32 hex&gt;.exe</c> files in the staging directory.
    /// Locked files and reparse points are left in place. Nothing else is deleted.
    /// </summary>
    private static void CopyHelperDependencies(string runningExecutablePath, string stagingDirectory)
    {
        var sourceDir = Path.GetDirectoryName(Path.GetFullPath(runningExecutablePath));
        if (string.IsNullOrEmpty(sourceDir) || !Directory.Exists(sourceDir))
        {
            return;
        }

        var exeName = Path.GetFileName(runningExecutablePath);
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceDir, file);
            if (string.Equals(relative, exeName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var target = Path.Combine(stagingDirectory, relative);
            if (File.Exists(target))
            {
                continue;
            }

            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            File.Copy(file, target, overwrite: false);
        }
    }
    public static void CleanupOldHelpers(string stagingDirectory)
    {
        if (string.IsNullOrWhiteSpace(stagingDirectory) || !PathSafety.IsDirectory(stagingDirectory))
        {
            return;
        }

        if (PathSafety.AnyComponentIsReparsePoint(stagingDirectory))
        {
            return;
        }

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(stagingDirectory, HelperPrefix + "*.exe");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            if (!IsHelperFileName(name) || PathSafety.IsReparse(file))
            {
                continue;
            }

            try
            {
                File.Delete(file);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    public static bool IsHelperFileName(string? name)
    {
        if (string.IsNullOrEmpty(name)
            || !name.StartsWith(HelperPrefix, StringComparison.Ordinal)
            || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var token = name[HelperPrefix.Length..^4];
        return PathSafety.IsHex(token, 32) && !token.Contains('.', StringComparison.Ordinal);
    }

    private static void CopyByteForByte(string source, string destination)
    {
        using var input = new FileStream(
            source,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var buffer = new byte[81920];
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            output.Write(buffer, 0, read);
            hasher.AppendData(buffer, 0, read);
        }

        output.Flush(flushToDisk: true);
        var copied = Convert.ToHexStringLower(hasher.GetHashAndReset());
        input.Position = 0;
        var original = Convert.ToHexStringLower(SHA256.HashData(input));
        if (!string.Equals(copied, original, StringComparison.Ordinal) || output.Length != input.Length)
        {
            throw new IOException("The helper copy did not match the running program.");
        }
    }
}
