using System.Diagnostics;

namespace UpdateKit;

public readonly record struct BackupVerification(bool Accepted, string? Reason)
{
    public static BackupVerification Accept() => new(true, null);

    public static BackupVerification Reject(string reason) => new(false, reason);
}

/// <summary>
/// Checks a backup before any restore. The file must be Authenticode-accepted,
/// equal the version recorded at backup time, not newer than the running version,
/// and not older than the replaced version. A refused backup is never restored.
/// </summary>
public static class BackupVerifier
{
    public static BackupVerification Verify(
        string path,
        AppVersion recordedVersion,
        AppVersion runningVersion,
        AppVersion replacedVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (PathSafety.IsReparse(path) || PathSafety.AnyComponentIsReparsePoint(path))
        {
            return BackupVerification.Reject("reparse");
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var authenticode = AuthenticodeVerifier.Verify(stream, path);
#if UPDATEKIT_TEST
            // The unsigned escape is compiled only into UPDATEKIT_TEST builds.
            // Version rules below still apply, so a corrupted backup is refused.
            if (!AuthenticodeVerifier.AllowUnsignedForTests)
#endif
            {
                if (!authenticode.Trusted && string.IsNullOrEmpty(authenticode.SignerSimpleName))
                {
                    return BackupVerification.Reject("unsigned");
                }

                if (!authenticode.Accepted)
                {
                    return BackupVerification.Reject("authenticode");
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return BackupVerification.Reject("unsigned");
        }

        var info = FileVersionInfo.GetVersionInfo(path);
        var fileVersion = new AppVersion(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, false);
        return CheckVersion(fileVersion, recordedVersion, runningVersion, replacedVersion);
    }

    /// <summary>
    /// Version rules used before a restore. Comparisons use the first three numbers; the beta flag is ignored.
    /// </summary>
    public static BackupVerification CheckVersion(
        AppVersion fileVersion,
        AppVersion recordedVersion,
        AppVersion runningVersion,
        AppVersion replacedVersion)
    {
        if (fileVersion.CompareTo(runningVersion) > 0)
        {
            return BackupVerification.Reject("newer-than-running");
        }

        if (fileVersion.CompareTo(replacedVersion) < 0)
        {
            return BackupVerification.Reject("older-than-replaced");
        }

        if (fileVersion.CompareTo(recordedVersion) != 0)
        {
            return BackupVerification.Reject("wrong-version");
        }

        return BackupVerification.Accept();
    }
}
