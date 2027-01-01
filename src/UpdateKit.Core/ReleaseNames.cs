namespace UpdateKit;

public static class ReleaseNames
{
    public static string RollingTag(UpdateChannel channel) =>
        channel == UpdateChannel.Beta ? "beta" : "latest";

    public static bool IsValidRepo(string? repo)
    {
        if (string.IsNullOrEmpty(repo))
        {
            return false;
        }

        var slash = repo.IndexOf('/');
        if (slash <= 0 || slash != repo.LastIndexOf('/'))
        {
            return false;
        }

        return IsGitHubSegment(repo[..slash]) && IsGitHubSegment(repo[(slash + 1)..]);
    }

    public static bool IsValidTag(string? tag)
    {
        if (tag is "latest" or "beta")
        {
            return true;
        }

        if (string.IsNullOrEmpty(tag) || tag[0] != 'v')
        {
            return false;
        }

        return AppVersion.TryParse(tag, out _);
    }

    public static bool IsValidAssetName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 180)
        {
            return false;
        }

        foreach (var character in name)
        {
            if (character is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '-' or '+')
            {
                continue;
            }

            return false;
        }

        return !WindowsNames.IsDeviceName(name);
    }

    public static Uri DownloadUri(string repo, string tag, string fileName)
    {
        if (!IsValidRepo(repo))
        {
            throw new ArgumentException("The GitHub repo must be owner/name.", nameof(repo));
        }

        if (!IsValidTag(tag))
        {
            throw new ArgumentException("The release tag is not valid.", nameof(tag));
        }

        if (!IsValidAssetName(fileName))
        {
            throw new ArgumentException("The asset name is not valid.", nameof(fileName));
        }

        var slash = repo.IndexOf('/');
        var owner = repo[..slash];
        var name = repo[(slash + 1)..];
        return new Uri($"https://github.com/{owner}/{name}/releases/download/{tag}/{fileName}");
    }

    public static Uri WithCacheBust(Uri uri, long unixMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(uri);
        var separator = string.IsNullOrEmpty(uri.Query) ? "?" : "&";
        var stamp = unixMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new Uri(uri.AbsoluteUri + separator + "t=" + stamp);
    }

    private static bool IsGitHubSegment(string text)
    {
        if (text.Length is 0 or > 100 || text is "." or "..")
        {
            return false;
        }

        foreach (var character in text)
        {
            if (character is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '-')
            {
                continue;
            }

            return false;
        }

        return true;
    }
}

public static class WindowsNames
{
    public static bool IsDeviceName(string fileName)
    {
        if (string.IsNullOrEmpty(fileName))
        {
            return false;
        }

        var name = fileName.TrimEnd(' ', '.');
        var dot = name.IndexOf('.');
        if (dot >= 0)
        {
            name = name[..dot];
        }

        if (name.Length == 0)
        {
            return false;
        }

        if (name.Equals("CON", StringComparison.OrdinalIgnoreCase)
            || name.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || name.Equals("AUX", StringComparison.OrdinalIgnoreCase)
            || name.Equals("NUL", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (name.Length == 4
            && (name.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
            && name[3] is >= '1' and <= '9')
        {
            return true;
        }

        return false;
    }
}
