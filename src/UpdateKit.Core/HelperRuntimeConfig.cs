namespace UpdateKit;

/// <summary>
/// Values compiled into the app. The helper is a copy of that app, so it does not read these from arguments.
/// </summary>
public sealed class HelperRuntimeConfig
{
    public required string DisplayName { get; init; }

    public required string SettingsDirectory { get; init; }

    public required string StagingDirectory { get; init; }

    public required string InnoAppId { get; init; }

    public required string RunningMutexName { get; init; }

    public required AppVersion RunningVersion { get; init; }

    /// <summary>File name only of the installed or portable executable. Never a path.</summary>
    public required string ApplicationExecutableName { get; init; }

    public PortablePackage PortablePackage { get; init; } = PortablePackage.SingleExe;

    public RgbColor? AccentColor { get; init; }

    public bool ShowUpdatingNotice { get; init; } = true;

    public string UpdatingNoticeFormat { get; init; } = "Updating {0}\u2026";

    /// <summary>Relative paths under the install folder that are user data. They are never backed up or replaced.</summary>
    public IReadOnlyList<string> UserDataRelativePaths { get; init; } = [];

    public IReadOnlyList<string> LegacyErrorFilePaths { get; init; } = [];
}
