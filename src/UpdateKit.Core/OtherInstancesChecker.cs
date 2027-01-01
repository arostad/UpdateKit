using System.Diagnostics;

namespace UpdateKit;

public readonly record struct ProcessImage(int ProcessId, string ExecutablePath);

/// <summary>
/// Detects other running copies of the same executable in this session.
/// A Windows named mutex only tells you that at least one owner exists, not that two exist.
/// The updating process already holds <c>&lt;App&gt;.Running</c>, so opening that mutex cannot
/// distinguish "this copy" from "another copy" and would always look busy.
/// This checker compares executable paths of processes in the current session and skips
/// <paramref name="currentProcessId"/>. It never terminates another process, and it never
/// acquires <c>&lt;App&gt;.Running</c>.
/// Processes whose image path cannot be read are skipped. That can miss a copy we are not
/// allowed to query; it never closes one.
/// </summary>
public static class OtherInstancesChecker
{
    public static bool HasOtherCopies(string executablePath, int currentProcessId) =>
        HasOtherCopies(executablePath, currentProcessId, EnumerateCurrentSession());

    public static bool HasOtherCopies(
        string executablePath,
        int currentProcessId,
        IEnumerable<ProcessImage> processes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentNullException.ThrowIfNull(processes);
        foreach (var process in processes)
        {
            if (process.ProcessId == currentProcessId || string.IsNullOrWhiteSpace(process.ExecutablePath))
            {
                continue;
            }

            try
            {
                if (PathSafety.SamePath(process.ExecutablePath, executablePath))
                {
                    return true;
                }
            }
            catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
            {
            }
        }

        return false;
    }

    private static List<ProcessImage> EnumerateCurrentSession()
    {
        var images = new List<ProcessImage>();
        var sessionId = Process.GetCurrentProcess().SessionId;
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (process.SessionId != sessionId)
                {
                    continue;
                }

                var path = TryImagePath(process);
                if (path is not null)
                {
                    images.Add(new ProcessImage(process.Id, path));
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
            finally
            {
                process.Dispose();
            }
        }

        return images;
    }

    private static string? TryImagePath(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or System.ComponentModel.Win32Exception
            or NotSupportedException)
        {
            return null;
        }
    }
}
