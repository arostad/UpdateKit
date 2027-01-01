namespace UpdateKit;

/// <summary>
/// Later hides the prompt until the next launch or 24 hours, whichever comes first.
/// A new process clears the stored time in <see cref="Updater.OnAppLaunchedAsync"/>.
/// Mandatory updates and manual checks ignore the snooze.
/// </summary>
public static class LaterSnooze
{
    public static readonly TimeSpan Duration = TimeSpan.FromHours(24);

    public static bool IsActive(DateTimeOffset? snoozedAt, DateTimeOffset now) =>
        snoozedAt is DateTimeOffset start && now < start + Duration;

    public static void Record(IUpdateStateStore store, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(store);
        var state = UpdateState.Read(store);
        (state with { LaterSnoozeTime = now }).Write(store);
    }

    public static void Clear(IUpdateStateStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        var state = UpdateState.Read(store);
        if (state.LaterSnoozeTime is null)
        {
            return;
        }

        (state with { LaterSnoozeTime = null }).Write(store);
    }
}
