using System.Globalization;
using System.Text;

namespace UpdateKit;

public static class UpdateFetchPolicy
{
    public static string UserAgent(string appName, AppVersion runningVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appName);
        return appName + "/" + runningVersion.ToString();
    }

    public static string SkipUpdatePingVariable(string appName)
    {
        ArgumentNullException.ThrowIfNull(appName);
        var builder = new StringBuilder(appName.Length + 18);
        foreach (var character in appName)
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(char.ToUpperInvariant(character));
            }
        }

        builder.Append("_SKIP_UPDATE_PING");
        return builder.ToString();
    }

    public static bool IsSkipUpdatePingSet(string appName) =>
        string.Equals(Environment.GetEnvironmentVariable(SkipUpdatePingVariable(appName)), "1", StringComparison.Ordinal);

    /// <summary>Automatic Worker, GitHub, and manifest fetches are skipped when this is false.</summary>
    public static bool ShouldRunAutomaticCheck(bool automaticChecksEnabled, string appName) =>
        automaticChecksEnabled && !IsSkipUpdatePingSet(appName);

    /// <summary>True when this check is the first counted check of the local day. Unreadable dates count.</summary>
    public static bool IsFirstCountedCheck(string? storedLocalDate, DateTime localNow)
    {
        if (string.IsNullOrWhiteSpace(storedLocalDate))
        {
            return true;
        }

        var saved = storedLocalDate.Trim();
        if (!DateTime.TryParseExact(saved, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            return true;
        }

        return !string.Equals(saved, FormatLocalDate(localNow), StringComparison.Ordinal);
    }

    public static string FormatLocalDate(DateTime localNow) =>
        localNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static VersionRequest CreateVersionRequest(IUpdateStateStore store, DateTime localNow, string appName)
    {
        ArgumentNullException.ThrowIfNull(store);
        var counted = !IsSkipUpdatePingSet(appName)
            && IsFirstCountedCheck(store.Read(UpdateStateKeys.LastCountedLocalDate), localNow);
        return new VersionRequest(counted);
    }

    public static string WorkerVersionUrl(string workerHost, long unixMilliseconds, bool counted)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workerHost);
        var url = "https://" + workerHost + "/version.txt?t="
            + unixMilliseconds.ToString(CultureInfo.InvariantCulture);
        return counted ? url : url + "&count=0";
    }

    public static string WithCountZero(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        var separator = url.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return url + separator + "count=0";
    }

    /// <summary>Records the local date only after a counted Worker request succeeded.</summary>
    public static void RecordCountedWorkerSuccess(IUpdateStateStore store, DateTime localNow, bool counted, bool workerSucceeded)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (counted && workerSucceeded)
        {
            store.Write(UpdateStateKeys.LastCountedLocalDate, FormatLocalDate(localNow));
        }
    }
}
