using System.Diagnostics;

namespace UpdateKit;

/// <summary>
/// Starts a process with UseShellExecute false and ArgumentList.
/// Never uses cmd, PowerShell, a shell, or a single Arguments string.
/// </summary>
internal static class LaunchSafety
{
    public static Process Start(string executablePath, IReadOnlyList<string> arguments)
    {
        var start = CreateStartInfo(executablePath, arguments);
        return Process.Start(start) ?? throw new InvalidOperationException("The program did not start.");
    }

    public static ProcessStartInfo CreateStartInfo(string executablePath, IReadOnlyList<string> arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentNullException.ThrowIfNull(arguments);
        if (!File.Exists(executablePath))
        {
            throw new FileNotFoundException("The program file does not exist.", executablePath);
        }

        if (PathSafety.IsReparse(executablePath) || PathSafety.AnyComponentIsReparsePoint(executablePath))
        {
            throw new IOException("The program path is a reparse point.");
        }

        var directory = Path.GetDirectoryName(executablePath);
        if (string.IsNullOrEmpty(directory))
        {
            throw new IOException("The program folder is not valid.");
        }

        var start = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            WorkingDirectory = directory,
        };
        foreach (var argument in arguments)
        {
            if (string.IsNullOrEmpty(argument) || argument.Contains('"', StringComparison.Ordinal))
            {
                throw new ArgumentException("An argument is not valid.");
            }

            start.ArgumentList.Add(argument);
        }

        return start;
    }
}
