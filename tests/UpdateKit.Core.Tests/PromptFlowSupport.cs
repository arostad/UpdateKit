using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace UpdateKit.Tests;

internal sealed class TestClock
{
    public DateTimeOffset Utc { get; set; } = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    public DateTime Local => DateTime.SpecifyKind(Utc.DateTime, DateTimeKind.Unspecified);
}

internal sealed class MemoryStore : IUpdateStateStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _map = new(StringComparer.Ordinal);

    public string? Read(string key)
    {
        lock (_gate)
        {
            return _map.TryGetValue(key, out var value) ? value : null;
        }
    }

    public void Write(string key, string? value)
    {
        lock (_gate)
        {
            if (value is null)
            {
                _map.Remove(key);
            }
            else
            {
                _map[key] = value;
            }
        }
    }
}

internal sealed class FakeSource : IUpdateSource
{
    private readonly object _gate = new();
    private readonly List<bool> _counted = [];
    private int _versionCalls;
    private int _manifestCalls;
    private int _signatureCalls;
    private int _whatsNewCalls;
    private int _downloadCalls;
    private int _checksumCalls;

    public string VersionText { get; set; } = "2.0.0\n";

    public bool FromWorker { get; set; } = true;

    public int VersionStatus { get; set; } = 200;

    public Exception? VersionError { get; set; }

    public int ManifestStatus { get; set; } = 404;

    public byte[] ManifestBody { get; set; } = [];

    public int WhatsNewStatus { get; set; } = 404;

    public byte[] WhatsNewBody { get; set; } = [];

    public Exception? WhatsNewError { get; set; }

    public byte[] DownloadBody { get; set; } = [];

    public string? ChecksumText { get; set; }

    public Func<Stream, IProgress<long>?, CancellationToken, Task>? DownloadOverride { get; set; }

    public IReadOnlyCollection<string> AllowedHosts { get; } = [];

    public int VersionCalls => Volatile.Read(ref _versionCalls);

    public int ManifestCalls => Volatile.Read(ref _manifestCalls);

    public int SignatureCalls => Volatile.Read(ref _signatureCalls);

    public int WhatsNewCalls => Volatile.Read(ref _whatsNewCalls);

    public int DownloadCalls => Volatile.Read(ref _downloadCalls);

    public int ChecksumCalls => Volatile.Read(ref _checksumCalls);

    public bool[] Counted
    {
        get
        {
            lock (_gate)
            {
                return _counted.ToArray();
            }
        }
    }

    public int TotalFetches =>
        VersionCalls + ManifestCalls + SignatureCalls + WhatsNewCalls + DownloadCalls + ChecksumCalls;

    public Task<SourceResponse> GetVersionTextAsync(VersionRequest request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _versionCalls);
        lock (_gate)
        {
            _counted.Add(request.Counted);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (VersionError is not null)
        {
            throw VersionError;
        }

        return Task.FromResult(new SourceResponse(VersionStatus, Encoding.UTF8.GetBytes(VersionText))
        {
            FromWorker = FromWorker && VersionStatus is >= 200 and < 300,
        });
    }

    public Task<SourceResponse> GetManifestAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _manifestCalls);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new SourceResponse(ManifestStatus, ManifestBody));
    }

    public Task<SourceResponse?> GetManifestSignatureAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _signatureCalls);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<SourceResponse?>(new SourceResponse(404, []));
    }

    public Task<SourceResponse> GetWhatsNewAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _whatsNewCalls);
        cancellationToken.ThrowIfCancellationRequested();
        if (WhatsNewError is not null)
        {
            throw WhatsNewError;
        }

        return Task.FromResult(new SourceResponse(WhatsNewStatus, WhatsNewBody));
    }

    public async Task DownloadAssetAsync(
        string assetName,
        string? permanentTag,
        Stream destination,
        IProgress<long>? progress,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _downloadCalls);
        if (DownloadOverride is not null)
        {
            await DownloadOverride(destination, progress, cancellationToken);
            return;
        }

        var body = DownloadBody;
        await destination.WriteAsync(body, cancellationToken);
        progress?.Report(body.Length);
    }

    public Task<string> GetAssetChecksumAsync(string assetName, string? permanentTag, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _checksumCalls);
        cancellationToken.ThrowIfCancellationRequested();
        var hash = ChecksumText ?? Convert.ToHexStringLower(SHA256.HashData(DownloadBody));
        return Task.FromResult(hash + "  " + assetName + "\n");
    }
}

internal sealed class FakeUi : IUpdateUi
{
    private readonly object _gate = new();
    private readonly List<UpdateOffer> _prompts = [];
    private readonly List<Func<CancellationToken, Task<WhatsNewFetchResult>>?> _fetches = [];
    private readonly List<string> _messages = [];
    private readonly List<(string Text, TimeSpan VisibleFor)> _banners = [];
    private readonly List<string> _progressTitles = [];
    private readonly List<(long Bytes, long? Total)> _reports = [];

    public Func<UpdateOffer, PromptChoice> Choose { get; set; } = static _ => PromptChoice.Dismissed;

    public Func<UpdateOffer, Func<CancellationToken, Task<WhatsNewFetchResult>>?, CancellationToken, Task<PromptChoice>>? ChooseAsync { get; set; }

    public bool CancelOnReport { get; set; }

    public CancellationTokenSource? ProgressCancel { get; private set; }

    private int _progressDisposed;

    public int ProgressDisposed => Volatile.Read(ref _progressDisposed);

    public object? DispatcherTarget => null;

    public int PromptCount
    {
        get
        {
            lock (_gate)
            {
                return _prompts.Count;
            }
        }
    }

    public UpdateOffer[] Prompts
    {
        get
        {
            lock (_gate)
            {
                return _prompts.ToArray();
            }
        }
    }

    public Func<CancellationToken, Task<WhatsNewFetchResult>>?[] Fetches
    {
        get
        {
            lock (_gate)
            {
                return _fetches.ToArray();
            }
        }
    }

    public string[] Messages
    {
        get
        {
            lock (_gate)
            {
                return _messages.ToArray();
            }
        }
    }

    public (string Text, TimeSpan VisibleFor)[] Banners
    {
        get
        {
            lock (_gate)
            {
                return _banners.ToArray();
            }
        }
    }

    public string[] ProgressTitles
    {
        get
        {
            lock (_gate)
            {
                return _progressTitles.ToArray();
            }
        }
    }

    public (long Bytes, long? Total)[] Reports
    {
        get
        {
            lock (_gate)
            {
                return _reports.ToArray();
            }
        }
    }

    public async Task<PromptChoice> ShowPromptAsync(
        UpdateOffer offer,
        Func<CancellationToken, Task<WhatsNewFetchResult>>? fetchWhatsNew,
        CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _prompts.Add(offer);
            _fetches.Add(fetchWhatsNew);
        }

        if (ChooseAsync is not null)
        {
            return await ChooseAsync(offer, fetchWhatsNew, cancellationToken);
        }

        return Choose(offer);
    }

    public IProgressView ShowProgress(string title, CancellationTokenSource cancelSource)
    {
        lock (_gate)
        {
            _progressTitles.Add(title);
            ProgressCancel = cancelSource;
        }

        return new FakeProgress(this);
    }

    public Task ShowWhatsNewAsync(WhatsNewContent content, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _messages.Add(content.Text);
        }

        return Task.CompletedTask;
    }

    public void ShowBanner(string text, TimeSpan visibleFor)
    {
        lock (_gate)
        {
            _banners.Add((text, visibleFor));
        }
    }

    public Task ShowMessageAsync(string text, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _messages.Add(text);
        }

        return Task.CompletedTask;
    }

    public void AddReport(long bytes, long? total)
    {
        lock (_gate)
        {
            _reports.Add((bytes, total));
        }

        if (CancelOnReport)
        {
            ProgressCancel?.Cancel();
        }
    }

    private sealed class FakeProgress : IProgressView
    {
        private readonly FakeUi _ui;

        public FakeProgress(FakeUi ui) => _ui = ui;

        public void Report(long bytesReceived, long? totalBytes = null) => _ui.AddReport(bytesReceived, totalBytes);

        public void Dispose() => Interlocked.Increment(ref _ui._progressDisposed);
    }
}

internal sealed class PromptFlow : IDisposable
{
    public required string Settings { get; init; }

    public required string Staging { get; init; }

    public required FakeSource Source { get; init; }

    public required MemoryStore Store { get; init; }

    public required FakeUi Ui { get; init; }

    public required TestClock Clock { get; init; }

    public required UpdateKitConfig Config { get; init; }

    public required Updater Updater { get; init; }

    public required ExitSignal Exit { get; init; }

    public void Dispose() => Updater.Dispose();
}

internal sealed class ExitSignal
{
    private int _count;

    public int Count => Volatile.Read(ref _count);

    public void Mark() => Interlocked.Increment(ref _count);
}

internal sealed class FlowBuilder
{
    public AppVersion Running { get; set; } = AppVersion.Parse("1.0.0");

    public string VersionText { get; set; } = "2.0.0\n";

    public bool Automatic { get; set; } = true;

    public Func<bool>? IsBusy { get; set; }

    public TimeSpan Daily { get; set; } = TimeSpan.FromHours(24);

    public TimeSpan BusyPoll { get; set; } = TimeSpan.FromMilliseconds(20);

    public TimeSpan Banner { get; set; } = TimeSpan.FromSeconds(4);

    public PortablePackage Package { get; set; } = PortablePackage.SingleExe;

    public Func<AppVersion, string>? PortableAssetName { get; set; }

    public Func<AppVersion, string>? InstalledAssetName { get; set; }

    public string? RunningExe { get; set; }

    public IReadOnlyList<string>? Legacy { get; set; }

    public string AppName { get; set; } = "BatchMuxer";

    public string DisplayName { get; set; } = "BatchMuxer";

    public string Repo { get; set; } = "arostad/BatchMuxer";

    public FakeSource? Source { get; set; }

    public FakeUi? Ui { get; set; }

    public PromptFlow Build()
    {
        var settings = TestPaths.NewDirectory();
        var staging = TestPaths.NewDirectory();
        var source = Source ?? new FakeSource();
        source.VersionText = VersionText;
        var ui = Ui ?? new FakeUi();
        var clock = new TestClock();
        var store = new MemoryStore();
        var exit = new ExitSignal();
        var config = new UpdateKitConfig
        {
            AppName = AppName,
            DisplayName = DisplayName,
            GitHubRepo = Repo,
            RunningVersion = Running,
            SettingsDirectory = settings,
            StagingDirectory = staging,
            InnoAppId = "Prompt" + Guid.NewGuid().ToString("N"),
            RunningMutexName = "Prompt" + Guid.NewGuid().ToString("N") + ".Running",
            Channel = UpdateChannel.Stable,
            PortablePackage = Package,
            PortableAssetName = PortableAssetName,
            InstalledAssetName = InstalledAssetName,
            LegacyErrorFilePaths = Legacy ?? [],
            Source = source,
            StateStore = store,
            AutomaticChecksEnabled = () => Automatic,
            IsBusy = IsBusy,
            RunningExePath = RunningExe,
            RequestAppExit = exit.Mark,
            Clock = () => clock.Utc,
            LocalClock = () => clock.Local,
            DailyCheckInterval = Daily,
            BusyPollInterval = BusyPoll,
            BannerDuration = Banner,
        };
        return new PromptFlow
        {
            Settings = settings,
            Staging = staging,
            Source = source,
            Store = store,
            Ui = ui,
            Clock = clock,
            Config = config,
            Updater = new Updater(config, ui),
            Exit = exit,
        };
    }
}

internal static class PromptFlowSupport
{
    public static async Task WaitUntil(Func<bool> condition, string because, int milliseconds = 5000)
    {
        var deadline = Environment.TickCount64 + milliseconds;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException(because);
            }

            await Task.Delay(10);
        }
    }

    public static IReadOnlyList<PromptChoice> ChoicesFor(UpdateOffer offer) =>
        offer.Mandatory
            ? [PromptChoice.Update, PromptChoice.Dismissed]
            : [PromptChoice.Update, PromptChoice.Later, PromptChoice.Dismissed];

    public static void StopHelpers(string staging)
    {
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var path = process.MainModule?.FileName;
                if (path is not null
                    && path.StartsWith(staging, StringComparison.OrdinalIgnoreCase)
                    && !process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(2000);
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException
                or System.ComponentModel.Win32Exception
                or NotSupportedException)
            {
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    public static byte[] Manifest(string version, string? whatsNewSha256, string app = "BatchMuxer")
    {
        var notes = whatsNewSha256 is null
            ? ""
            : ",\"whatsnew_sha256\":\"" + whatsNewSha256 + "\"";
        var json = "{\"schema\":1,\"app\":\"" + app
            + "\",\"channel\":\"stable\",\"version\":\"" + version
            + "\",\"published\":\"2026-01-01T00:00:00Z\",\"expires\":\"2030-01-01T00:00:00Z\",\"capabilities\":[\"whatsnew\"],\"assets\":[]"
            + notes + "}";
        return Encoding.UTF8.GetBytes(json);
    }
}

/// <summary>A native x64 exe that calls ExitProcess(0). It has no managed dependencies.</summary>
internal static class NativeExitExe
{
    public static byte[] Create()
    {
        var file = new byte[0x400];
        file[0] = (byte)'M';
        file[1] = (byte)'Z';
        WriteU32(file, 0x3C, 0x80);
        file[0x80] = (byte)'P';
        file[0x81] = (byte)'E';

        const int coff = 0x84;
        WriteU16(file, coff + 0, 0x8664);
        WriteU16(file, coff + 2, 1);
        WriteU16(file, coff + 16, 0xF0);
        WriteU16(file, coff + 18, 0x0023);

        const int opt = 0x98;
        WriteU16(file, opt + 0, 0x20B);
        file[opt + 2] = 14;
        WriteU32(file, opt + 4, 0x200);
        WriteU32(file, opt + 16, 0x1000);
        WriteU32(file, opt + 20, 0x1000);
        WriteU64(file, opt + 24, 0x140000000UL);
        WriteU32(file, opt + 32, 0x1000);
        WriteU32(file, opt + 36, 0x200);
        WriteU16(file, opt + 40, 6);
        WriteU16(file, opt + 48, 6);
        WriteU32(file, opt + 56, 0x2000);
        WriteU32(file, opt + 60, 0x200);
        WriteU16(file, opt + 68, 3);
        WriteU16(file, opt + 70, 0x8100);
        WriteU64(file, opt + 72, 0x100000);
        WriteU64(file, opt + 80, 0x1000);
        WriteU64(file, opt + 88, 0x100000);
        WriteU64(file, opt + 96, 0x1000);
        WriteU32(file, opt + 108, 16);

        const int directories = opt + 112;
        WriteU32(file, directories + 8, 0x1060);
        WriteU32(file, directories + 12, 40);
        WriteU32(file, directories + 96, 0x1040);
        WriteU32(file, directories + 100, 16);

        const int section = opt + 0xF0;
        ".text\0\0\0"u8.CopyTo(file.AsSpan(section));
        WriteU32(file, section + 8, 0x200);
        WriteU32(file, section + 12, 0x1000);
        WriteU32(file, section + 16, 0x200);
        WriteU32(file, section + 20, 0x200);
        WriteU32(file, section + 36, 0xE0000020);

        const int raw = 0x200;
        byte[] code =
        [
            0x48, 0x83, 0xEC, 0x28,
            0x31, 0xC9,
            0xFF, 0x15, 0x34, 0x00, 0x00, 0x00,
            0x31, 0xC9,
            0x48, 0x83, 0xC4, 0x28,
            0xC3,
        ];
        code.CopyTo(file.AsSpan(raw));
        WriteU64(file, raw + 0x40, 0x10A0);
        WriteU64(file, raw + 0x50, 0x10A0);
        WriteU32(file, raw + 0x60, 0x1050);
        WriteU32(file, raw + 0x6C, 0x10C0);
        WriteU32(file, raw + 0x70, 0x1040);
        Encoding.ASCII.GetBytes("ExitProcess").CopyTo(file.AsSpan(raw + 0xA2));
        Encoding.ASCII.GetBytes("kernel32.dll").CopyTo(file.AsSpan(raw + 0xC0));
        return file;
    }

    private static void WriteU16(byte[] buffer, int offset, ushort value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
    }

    private static void WriteU32(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
        buffer[offset + 3] = (byte)(value >> 24);
    }

    private static void WriteU64(byte[] buffer, int offset, ulong value)
    {
        WriteU32(buffer, offset, (uint)value);
        WriteU32(buffer, offset + 4, (uint)(value >> 32));
    }
}
