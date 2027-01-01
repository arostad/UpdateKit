using System.Globalization;

namespace UpdateKit;

public static class UpdateStateKeys
{
    public const string LastCountedLocalDate = "lastCountedLocalDate";

    public const string HighestAcceptedManifestVersion = "highestAcceptedManifestVersion";

    public const string SignedManifestAccepted = "signedManifestAccepted";

    public const string LaterSnoozeTime = "laterSnoozeTime";
}

public sealed record UpdateState
{
    public AppVersion? HighestAcceptedManifestVersion { get; init; }

    public bool SignedManifestAccepted { get; init; }

    public string? LastCountedLocalDate { get; init; }

    public DateTimeOffset? LaterSnoozeTime { get; init; }

    public static UpdateState Read(IUpdateStateStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        AppVersion? highest = null;
        if (AppVersion.TryParse(store.Read(UpdateStateKeys.HighestAcceptedManifestVersion), out var parsed))
        {
            highest = parsed;
        }

        DateTimeOffset? snooze = null;
        var rawSnooze = store.Read(UpdateStateKeys.LaterSnoozeTime);
        if (!string.IsNullOrWhiteSpace(rawSnooze)
            && DateTimeOffset.TryParse(rawSnooze, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedSnooze))
        {
            snooze = parsedSnooze;
        }

        return new UpdateState
        {
            HighestAcceptedManifestVersion = highest,
            SignedManifestAccepted = string.Equals(
                store.Read(UpdateStateKeys.SignedManifestAccepted),
                "true",
                StringComparison.Ordinal),
            LastCountedLocalDate = store.Read(UpdateStateKeys.LastCountedLocalDate),
            LaterSnoozeTime = snooze,
        };
    }

    public void Write(IUpdateStateStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        store.Write(
            UpdateStateKeys.HighestAcceptedManifestVersion,
            HighestAcceptedManifestVersion?.ToString());
        store.Write(
            UpdateStateKeys.SignedManifestAccepted,
            SignedManifestAccepted ? "true" : null);
        store.Write(
            UpdateStateKeys.LastCountedLocalDate,
            string.IsNullOrWhiteSpace(LastCountedLocalDate) ? null : LastCountedLocalDate.Trim());
        store.Write(
            UpdateStateKeys.LaterSnoozeTime,
            LaterSnoozeTime?.ToString("o", CultureInfo.InvariantCulture));
    }
}
