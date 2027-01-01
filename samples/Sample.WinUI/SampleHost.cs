using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using UpdateKit;

namespace Sample.WinUI;

internal static class SampleHost
{
    public const string AppName = "UpdateKitSampleWinUI";

    public const string DisplayName = "UpdateKit Sample";

    public const string GitHubRepo = "arostad/UpdateKit";

    public const string MutexName = "UpdateKitSampleWinUI.Running";

    /// <summary>Must match installer\Sample.WinUI.iss AppId. Never change it.</summary>
    public const string AppId = "{7B1E9C42-5D84-4A63-9F20-6C8E3A1D5B74}";

    public const string ProjectUrl = "https://github.com/arostad/UpdateKit";

    public const string AuthorUrl = "https://github.com/arostad";

    public const string LicenseUrl = "https://opensource.org/licenses/MIT";

    public const string PrivacyText =
        "Each update check sends one anonymous request to the UpdateKit Sample update server. It counts only the country and region the request came from, for a rough guesstimate of the app's popularity (or lack thereof) for my own curiosity. Your IP address is never stored; to avoid counting repeat checks, the server keeps a one-way scrambled code for up to one day, then deletes it. No identifiers, cookies, or telemetry are used.";

    public const string DemoNotes =
        "2.0.0\nHighlights\nPlain-text notes for the WinUI sample.\nFull release notes open only when you click the link.\n";

    public static readonly AppVersion Version = ReadVersion();

    public static string SettingsDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        AppName);

    public static string StagingDirectory { get; } = Path.Combine(SettingsDirectory, "staging");

    public static Action? RequestExit { get; set; }

    public static HelperRuntimeConfig CreateHelperConfig()
    {
        Directory.CreateDirectory(SettingsDirectory);
        Directory.CreateDirectory(StagingDirectory);
        var exe = Environment.ProcessPath ?? "Sample.WinUI.exe";
        return new HelperRuntimeConfig
        {
            DisplayName = DisplayName,
            SettingsDirectory = SettingsDirectory,
            StagingDirectory = StagingDirectory,
            InnoAppId = AppId,
            RunningMutexName = MutexName,
            RunningVersion = Version,
            ApplicationExecutableName = "Sample.WinUI.exe",
            PortablePackage = PortablePackage.Zip,
            AccentColor = new RgbColor(0, 120, 212),
        };
    }

    public static UpdateKitConfig CreateUpdateConfig(LaunchOptions options, IUpdateSource source)
    {
        return new UpdateKitConfig
        {
            AppName = AppName,
            DisplayName = DisplayName,
            GitHubRepo = GitHubRepo,
            RunningVersion = Version,
            SettingsDirectory = SettingsDirectory,
            StagingDirectory = StagingDirectory,
            InnoAppId = AppId,
            RunningMutexName = MutexName,
            PortablePackage = PortablePackage.Zip,
            Source = source,
            AutomaticChecksEnabled = () => SampleSettings.LaunchChecksEnabled,
            BannerDuration = options.Banner ? TimeSpan.FromSeconds(8) : TimeSpan.FromSeconds(4),
            RequestAppExit = () => RequestExit?.Invoke(),
            RunningExePath = Environment.ProcessPath,
        };
    }

    public static void WriteStartupError(Exception exception)
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            File.AppendAllText(
                Path.Combine(SettingsDirectory, "crash.log"),
                exception + Environment.NewLine + Environment.NewLine);
        }
        catch (Exception writeError) when (writeError is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static void Open(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        {
        }
    }

    private static AppVersion ReadVersion()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe))
        {
            return new AppVersion(1, 0, 0, false);
        }

        var info = FileVersionInfo.GetVersionInfo(exe);
        return new AppVersion(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, false);
    }
}

public sealed class LaunchOptions
{
    public bool Prompt { get; private set; }

    public bool WhatsNew { get; private set; }

    public bool Banner { get; private set; }

    public bool About { get; private set; }

    public bool Progress { get; private set; }

    public ElementTheme Theme { get; private set; } = ElementTheme.Default;

    public static LaunchOptions Parse(string[] args)
    {
        var options = new LaunchOptions();
        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            if (argument.Equals("--demo-prompt", StringComparison.Ordinal))
            {
                options.Prompt = true;
            }
            else if (argument.Equals("--demo-whatsnew", StringComparison.Ordinal))
            {
                options.WhatsNew = true;
            }
            else if (argument.Equals("--demo-banner", StringComparison.Ordinal))
            {
                options.Banner = true;
            }
            else if (argument.Equals("--demo-about", StringComparison.Ordinal))
            {
                options.About = true;
            }
            else if (argument.Equals("--demo-progress", StringComparison.Ordinal))
            {
                options.Progress = true;
            }
            else if (argument.Equals("--theme", StringComparison.Ordinal) && index + 1 < args.Length)
            {
                options.Theme = ParseTheme(args[++index]);
            }
            else if (argument.StartsWith("--theme=", StringComparison.Ordinal))
            {
                options.Theme = ParseTheme(argument["--theme=".Length..]);
            }
        }

        return options;
    }

    private static ElementTheme ParseTheme(string value)
    {
        if (value.Equals("light", StringComparison.OrdinalIgnoreCase))
        {
            return ElementTheme.Light;
        }

        if (value.Equals("dark", StringComparison.OrdinalIgnoreCase))
        {
            return ElementTheme.Dark;
        }

        return ElementTheme.Default;
    }
}

internal static class SampleSettings
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static bool _loaded;
    private static bool _enabled = true;

    public static string FilePath => Path.Combine(SampleHost.SettingsDirectory, "settings.json");

    public static bool LaunchChecksEnabled
    {
        get
        {
            EnsureLoaded();
            return _enabled;
        }
        set
        {
            lock (Gate)
            {
                _enabled = value;
                _loaded = true;
                Write(value);
            }
        }
    }

    private static void EnsureLoaded()
    {
        lock (Gate)
        {
            if (_loaded)
            {
                return;
            }

            _loaded = true;
            _enabled = Read();
        }
    }

    private static bool Read()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return true;
            }

            var model = JsonSerializer.Deserialize<SettingsFile>(File.ReadAllText(FilePath), JsonOptions);
            return model?.CheckForUpdatesAtLaunch ?? true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return true;
        }
    }

    private static void Write(bool enabled)
    {
        try
        {
            Directory.CreateDirectory(SampleHost.SettingsDirectory);
            var json = JsonSerializer.Serialize(new SettingsFile { CheckForUpdatesAtLaunch = enabled }, JsonOptions);
            var temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temporary, FilePath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class SettingsFile
    {
        public bool CheckForUpdatesAtLaunch { get; set; } = true;
    }
}

/// <summary>In-process source. Demo flags never contact a Worker or GitHub.</summary>
internal sealed class LocalUpdateSource : IUpdateSource
{
    private readonly AppVersion _advertised;
    private readonly bool _advertiseWhatsNew;

    public LocalUpdateSource(AppVersion advertised, bool advertiseWhatsNew)
    {
        _advertised = advertised;
        _advertiseWhatsNew = advertiseWhatsNew;
    }

    public string Notes => SampleHost.DemoNotes;

    public IReadOnlyCollection<string> AllowedHosts { get; } = Array.Empty<string>();

    public Task<SourceResponse> GetVersionTextAsync(VersionRequest request, CancellationToken cancellationToken)
    {
        var text = _advertiseWhatsNew
            ? _advertised.ToString() + "\nwhatsnew=1\n"
            : _advertised.ToString() + "\n";
        return Task.FromResult(new SourceResponse(200, Encoding.UTF8.GetBytes(text)));
    }

    public Task<SourceResponse> GetManifestAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new SourceResponse(404, Array.Empty<byte>()));

    public Task<SourceResponse?> GetManifestSignatureAsync(CancellationToken cancellationToken) =>
        Task.FromResult<SourceResponse?>(new SourceResponse(404, Array.Empty<byte>()));

    public Task<SourceResponse> GetWhatsNewAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new SourceResponse(200, Encoding.UTF8.GetBytes(Notes)));

    public Task DownloadAssetAsync(
        string assetName,
        string? permanentTag,
        Stream destination,
        IProgress<long>? progress,
        CancellationToken cancellationToken)
    {
        throw new InvalidOperationException("The sample source has no downloadable package.");
    }

    public Task<string> GetAssetChecksumAsync(string assetName, string? permanentTag, CancellationToken cancellationToken)
    {
        throw new InvalidOperationException("The sample source has no downloadable package.");
    }
}

#if UPDATEKIT_TEST
/// <summary>Test-only folder source. Serves version.txt, the manifest, the installer, and its .sha256.</summary>
internal sealed class FolderUpdateSource : IUpdateSource
{
    private readonly string _folder;
    public FolderUpdateSource(string folder) { _folder = folder; }
    public IReadOnlyCollection<string> AllowedHosts { get; } = Array.Empty<string>();

    private string PathOf(string name) => Path.Combine(_folder, name);

    private SourceResponse Read(string name)
    {
        var path = PathOf(name);
        if (!File.Exists(path)) return new SourceResponse(404, Array.Empty<byte>());
        return new SourceResponse(200, File.ReadAllBytes(path));
    }

    public Task<SourceResponse> GetVersionTextAsync(VersionRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(Read("version.txt"));

    public Task<SourceResponse> GetManifestAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Read("update-manifest.json"));

    public Task<SourceResponse?> GetManifestSignatureAsync(CancellationToken cancellationToken)
    {
        var path = PathOf("update-manifest.json.sig");
        if (!File.Exists(path)) return Task.FromResult<SourceResponse?>(new SourceResponse(404, Array.Empty<byte>()));
        return Task.FromResult<SourceResponse?>(new SourceResponse(200, File.ReadAllBytes(path)));
    }

    public Task<SourceResponse> GetWhatsNewAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Read("whatsnew.txt"));

    public async Task DownloadAssetAsync(string assetName, string? permanentTag, Stream destination, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        var path = PathOf(assetName);
        await using var input = File.OpenRead(path);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            total += read;
            progress?.Report(total);
        }
    }

    public Task<string> GetAssetChecksumAsync(string assetName, string? permanentTag, CancellationToken cancellationToken)
    {
        var path = PathOf(assetName + ".sha256");
        return Task.FromResult(File.ReadAllText(path));
    }
}
#endif
