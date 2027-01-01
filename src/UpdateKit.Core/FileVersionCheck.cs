using System.Diagnostics;

namespace UpdateKit;

public static class FileVersionCheck
{
    public static bool MatchesAdvertised(string path, AppVersion advertised, AppVersion running)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var info = FileVersionInfo.GetVersionInfo(path);
        return Matches(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, advertised, running);
    }

    /// <summary>
    /// The first three file-version numbers must equal the advertised version (trailing b ignored)
    /// and be newer than the running version. The fourth part is ignored.
    /// </summary>
    public static bool Matches(int major, int minor, int patch, AppVersion advertised, AppVersion running)
    {
        if (major != advertised.Major || minor != advertised.Minor || patch != advertised.Patch)
        {
            return false;
        }

        var fileVersion = new AppVersion(major, minor, patch, false);
        return fileVersion.IsNewerThan(running);
    }
}
