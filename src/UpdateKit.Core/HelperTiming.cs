namespace UpdateKit;

/// <summary>
/// Timeouts from the helper design. Release builds use the fixed values.
/// UPDATEKIT_TEST builds can shorten them; that symbol is not defined for Release.
/// </summary>
internal static class HelperTiming
{
    public const int ParentExitMilliseconds = 60_000;

    public const int HealthyWaitMilliseconds = 60_000;

    public const int LockWaitMilliseconds = 60_000;

    public const int FileLockAttempts = 5;

    public const int FileLockDelayMilliseconds = 300;

    public const int HealthyPollMilliseconds = 200;

#if UPDATEKIT_TEST
    public static int ParentExitMillisecondsOverride { get; set; }

    public static int HealthyWaitMillisecondsOverride { get; set; }

    public static int FileLockDelayMillisecondsOverride { get; set; } = -1;

    public static int ParentExitWait =>
        ParentExitMillisecondsOverride > 0 ? ParentExitMillisecondsOverride : ParentExitMilliseconds;

    public static int HealthyWait =>
        HealthyWaitMillisecondsOverride > 0 ? HealthyWaitMillisecondsOverride : HealthyWaitMilliseconds;

    public static int FileLockDelay =>
        FileLockDelayMillisecondsOverride >= 0 ? FileLockDelayMillisecondsOverride : FileLockDelayMilliseconds;
#else
    public static int ParentExitWait => ParentExitMilliseconds;

    public static int HealthyWait => HealthyWaitMilliseconds;

    public static int FileLockDelay => FileLockDelayMilliseconds;
#endif
}
