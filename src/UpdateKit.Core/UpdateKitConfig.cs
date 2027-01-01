namespace UpdateKit;

public sealed class UpdateKitConfig
{
    public required string AppName { get; init; }

    public required string DisplayName { get; init; }

    /// <summary>Fixed <c>owner/name</c> used for every GitHub URL.</summary>
    public required string GitHubRepo { get; init; }

    public string? WorkerHost { get; init; }

    public UpdateChannel Channel { get; init; } = UpdateChannel.Stable;

    public required AppVersion RunningVersion { get; init; }

    public RgbColor? AccentColor { get; init; }

    /// <summary>Busy predicate. Null means the app is never busy.</summary>
    public Func<bool>? IsBusy { get; init; }

    public required string SettingsDirectory { get; init; }

    public required string StagingDirectory { get; init; }

    public required string InnoAppId { get; init; }

    public required string RunningMutexName { get; init; }

    public PortablePackage PortablePackage { get; init; } = PortablePackage.SingleExe;

    public Func<AppVersion, string>? InstalledAssetName { get; init; }

    public Func<AppVersion, string>? PortableAssetName { get; init; }

    public IReadOnlyList<string> LegacyErrorFilePaths { get; init; } = [];

    public IUpdateSource? Source { get; init; }

    public IUpdateStateStore? StateStore { get; init; }

    /// <summary>The "Check for updates at launch" setting. Null means automatic checks are on.</summary>
    public Func<bool>? AutomaticChecksEnabled { get; init; }

    public UpdateStrings Strings { get; init; } = UpdateStrings.English;

    public ManifestKeyRing? ManifestKeys { get; init; }

    public string? RunningExePath { get; init; }

    public Action? RequestAppExit { get; init; }

    /// <summary>UTC clock for snooze expiry and manifest dates. Null means <see cref="DateTimeOffset.Now"/>.</summary>
    public Func<DateTimeOffset>? Clock { get; init; }

    /// <summary>Local clock for once-a-day counting. Null means <see cref="DateTime.Now"/>.</summary>
    public Func<DateTime>? LocalClock { get; init; }

    public TimeSpan DailyCheckInterval { get; init; } = TimeSpan.FromHours(24);

    public TimeSpan BusyPollInterval { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan BannerDuration { get; init; } = TimeSpan.FromSeconds(4);
}
