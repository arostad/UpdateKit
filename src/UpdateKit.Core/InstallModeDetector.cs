using Microsoft.Win32;

namespace UpdateKit;

/// <summary>
/// Installed when the exe folder's canonical path matches
/// HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\&lt;InnoAppId&gt;_is1\InstallLocation,
/// or when a real unins000.exe sits beside the exe. Otherwise portable.
/// Detection uses the exe and the registry only. A command-line flag is never consulted.
/// </summary>
public static class InstallModeDetector
{
    public const string UninstallerFileName = "unins000.exe";

    public const string UninstallKeyRoot = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    /// <param name="exePath">Full path of the application executable. Its folder is what is compared.</param>
    /// <param name="innoAppId">Inno AppId. The key name is <c>&lt;InnoAppId&gt;_is1</c>.</param>
    /// <param name="hkcuOverride">
    /// When not null, this string is the InstallLocation instead of the live HKCU value.
    /// Production callers pass null.
    /// </param>
    public static InstallMode Detect(string exePath, string innoAppId, string? hkcuOverride = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exePath);
        var folder = Path.GetDirectoryName(Path.GetFullPath(exePath));
        if (string.IsNullOrEmpty(folder))
        {
            return InstallMode.Portable;
        }

        if (InstallLocationMatches(folder, innoAppId, hkcuOverride))
        {
            return InstallMode.Installed;
        }

        if (HasRealUninstaller(folder))
        {
            return InstallMode.Installed;
        }

        return InstallMode.Portable;
    }

    private static bool InstallLocationMatches(string exeFolder, string innoAppId, string? hkcuOverride)
    {
        var location = hkcuOverride ?? ReadInstallLocation(innoAppId);
        if (string.IsNullOrWhiteSpace(location))
        {
            return false;
        }

        try
        {
            return PathSafety.SamePath(exeFolder, location);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    private static string? ReadInstallLocation(string innoAppId)
    {
        if (string.IsNullOrWhiteSpace(innoAppId) || !IsSafeKeyName(innoAppId))
        {
            return null;
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallKeyRoot + "\\" + innoAppId + "_is1");
            return key?.GetValue("InstallLocation") as string;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsSafeKeyName(string innoAppId)
    {
        if (innoAppId.Length is 0 or > 200)
        {
            return false;
        }

        foreach (var character in innoAppId)
        {
            if (character is '\\' or '/' or '\0')
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasRealUninstaller(string folder)
    {
        var uninstaller = Path.Combine(folder, UninstallerFileName);
        if (!PathSafety.TryGetAttributes(uninstaller, out var attributes))
        {
            return false;
        }

        if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) != 0)
        {
            return false;
        }

        return true;
    }
}
