namespace UpdateKit;

/// <summary>
/// The helper's fixed six arguments. Anything else is rejected.
/// Pending names stay inside the staging directory. No path is taken from a marker.
/// </summary>
public static class HelperArguments
{
    public const string ApplyUpdateVerb = "--apply-update";

    public const string ApplyInstallerUpdateVerb = "--apply-installer-update";

    public const string FirstStartArg = "--updatekit-first-start";

    public const int ArgumentCount = 6;

    public static bool IsApplyVerb(string? argument) =>
        string.Equals(argument, ApplyUpdateVerb, StringComparison.Ordinal)
        || string.Equals(argument, ApplyInstallerUpdateVerb, StringComparison.Ordinal);

    public static InstallMode ModeForVerb(string verb) =>
        string.Equals(verb, ApplyInstallerUpdateVerb, StringComparison.Ordinal)
            ? InstallMode.Installed
            : InstallMode.Portable;

    public static bool TryParse(
        IReadOnlyList<string>? args,
        string stagingDirectory,
        out HelperInvocation? invocation,
        out string? error)
    {
        invocation = null;
        error = null;
        if (args is null || args.Count != ArgumentCount)
        {
            error = "count";
            return false;
        }

        for (var index = 0; index < args.Count; index++)
        {
            if (!IsStrictToken(args[index], allowPath: index == 2))
            {
                error = index == 0 ? "verb" : "argument";
                return false;
            }
        }

        var verb = args[0];
        if (!IsApplyVerb(verb))
        {
            error = "verb";
            return false;
        }

        var pendingName = args[1];
        if (!IsPendingFileName(pendingName))
        {
            error = "pending-name";
            return false;
        }

        if (string.IsNullOrWhiteSpace(stagingDirectory) || !Path.IsPathRooted(stagingDirectory))
        {
            error = "staging";
            return false;
        }

        string stagingFull;
        try
        {
            stagingFull = PathSafety.Normalize(stagingDirectory);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            error = "staging";
            return false;
        }

        if (!PathSafety.IsDirectory(stagingFull) || PathSafety.AnyComponentIsReparsePoint(stagingFull))
        {
            error = "staging";
            return false;
        }

        var pendingPath = Path.Combine(stagingFull, pendingName);
        if (PathSafety.AnyComponentIsReparsePoint(pendingPath) || PathSafety.IsReparse(pendingPath))
        {
            error = "reparse";
            return false;
        }

        if (!PathSafety.IsInsideDirectory(pendingPath, stagingFull))
        {
            error = "pending-outside";
            return false;
        }

        var targetArgument = args[2];
        if (!Path.IsPathRooted(targetArgument) || PathSafety.HasDotSegment(targetArgument))
        {
            error = "target";
            return false;
        }

        string targetFull;
        try
        {
            targetFull = PathSafety.Normalize(targetArgument);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            error = "target";
            return false;
        }

        if (!PathSafety.IsDirectory(targetFull) || PathSafety.AnyComponentIsReparsePoint(targetFull))
        {
            error = "target";
            return false;
        }

        var sha = args[3];
        if (!PathSafety.IsHex(sha, 64))
        {
            error = "sha256";
            return false;
        }

        if (!int.TryParse(args[4], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parentPid)
            || parentPid <= 0
            || parentPid.ToString(System.Globalization.CultureInfo.InvariantCulture) != args[4])
        {
            error = "pid";
            return false;
        }

        if (!AppVersion.TryParse(args[5], out var advertised))
        {
            error = "version";
            return false;
        }

        if (PathSafety.SamePath(pendingPath, targetFull)
            || PathSafety.SamePath(pendingPath, Path.Combine(targetFull, pendingName)))
        {
            error = "target-equals-pending";
            return false;
        }

        invocation = new HelperInvocation(
            verb,
            ModeForVerb(verb),
            pendingName,
            PathSafety.Normalize(pendingPath),
            targetFull,
            sha.ToLowerInvariant(),
            parentPid,
            advertised);
        return true;
    }

    private static bool IsStrictToken(string? value, bool allowPath)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        if (value[0] is ' ' or '\t' || value[^1] is ' ' or '\t')
        {
            return false;
        }

        foreach (var character in value)
        {
            if (character is '"' or '\'' or '\0' or '\r' or '\n')
            {
                return false;
            }

            if (!allowPath && character is '\\' or '/')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Matches <c>&lt;stem&gt;.&lt;32 hex&gt;.(exe|zip)</c> with no separators and no <c>..</c>.</summary>
    public static bool IsPendingFileName(string name)
    {
        if (name.Length is < 38 or > 180 || name.Contains("..", StringComparison.Ordinal))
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

        if (WindowsNames.IsDeviceName(name))
        {
            return false;
        }

        var extension = Path.GetExtension(name);
        if (!extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var stemAndToken = name[..^extension.Length];
        var split = stemAndToken.LastIndexOf('.');
        if (split <= 0)
        {
            return false;
        }

        var stem = stemAndToken[..split];
        var token = stemAndToken[(split + 1)..];
        return stem.Length > 0
            && stem is not "." and not ".."
            && !WindowsNames.IsDeviceName(stem)
            && PathSafety.IsHex(token, 32);
    }
}

public sealed record HelperInvocation(
    string Verb,
    InstallMode Mode,
    string PendingFileName,
    string PendingPath,
    string TargetFolder,
    string Sha256Hex,
    int ParentProcessId,
    AppVersion AdvertisedVersion);
