using System.Text;

namespace UpdateKit;

/// <summary>
/// Worker first for version.txt when a worker host is set, then the channel's GitHub rolling tag.
/// Manifests, signatures, notes, and assets come from GitHub releases/download only.
/// </summary>
public sealed class GitHubReleaseSource : IUpdateSource, IDisposable
{
    public const int VersionTextCap = 64 * 1024;

    public const int SignatureCap = 8 * 1024;

    public const int WhatsNewCap = 16 * 1024 + 1;

    public const int SidecarCap = 4 * 1024;

    private readonly string _appName;
    private readonly string _repo;
    private readonly UpdateChannel _channel;
    private readonly string? _workerHost;
    private readonly string _userAgent;
    private readonly IUpdateStateStore? _state;
    private readonly Func<DateTime> _localNow;
    private readonly Func<long> _unixMilliseconds;
    private readonly HostAllowlist _allowlist;
    private readonly RedirectFollower _follower;

    public GitHubReleaseSource(
        string appName,
        AppVersion runningVersion,
        string gitHubRepo,
        UpdateChannel channel,
        string? workerHost,
        HttpMessageHandler? handler = null,
        IUpdateStateStore? stateStore = null,
        IEnumerable<string>? extraHosts = null,
        Func<DateTime>? localNow = null,
        Func<long>? unixTimeMilliseconds = null,
        bool disposeHandler = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appName);
        if (!ReleaseNames.IsValidRepo(gitHubRepo))
        {
            throw new ArgumentException("The GitHub repo must be owner/name.", nameof(gitHubRepo));
        }

        _appName = appName;
        _repo = gitHubRepo;
        _channel = channel;
        _workerHost = string.IsNullOrWhiteSpace(workerHost) ? null : workerHost;
        _userAgent = UpdateFetchPolicy.UserAgent(appName, runningVersion);
        _state = stateStore;
        _localNow = localNow ?? (() => DateTime.Now);
        _unixMilliseconds = unixTimeMilliseconds ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        _allowlist = new HostAllowlist(_workerHost, extraHosts);
        var ownsHandler = handler is null || disposeHandler;
        handler ??= new SocketsHttpHandler();
        _follower = new RedirectFollower(handler, _allowlist, ownsHandler);
    }

    public bool LastWorkerResponseSucceeded { get; private set; }

    public IReadOnlyCollection<string> AllowedHosts => _allowlist.Hosts;

    public async Task<SourceResponse> GetVersionTextAsync(VersionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        LastWorkerResponseSucceeded = false;
        var skipPing = UpdateFetchPolicy.IsSkipUpdatePingSet(_appName);
        var counted = request.Counted && !skipPing;
        var unix = _unixMilliseconds();

        if (_workerHost is not null)
        {
            var workerUri = new Uri(UpdateFetchPolicy.WorkerVersionUrl(_workerHost, unix, counted));
            try
            {
                var worker = await SendAsync(workerUri, VersionTextCap, cancellationToken).ConfigureAwait(false);
                if (worker.StatusCode is >= 200 and < 300 && worker.Body.Length > 0)
                {
                    LastWorkerResponseSucceeded = true;
                    if (counted && _state is not null)
                    {
                        _state.Write(UpdateStateKeys.LastCountedLocalDate, UpdateFetchPolicy.FormatLocalDate(_localNow()));
                    }

                    return worker with { FromWorker = true };
                }
            }
            catch (Exception exception) when (IsFallback(exception, cancellationToken))
            {
                // The Worker failed. Fall back to the rolling GitHub tag.
            }
        }

        var github = ReleaseNames.WithCacheBust(
            ReleaseNames.DownloadUri(_repo, ReleaseNames.RollingTag(_channel), "version.txt"),
            unix);
        return await SendAsync(github, VersionTextCap, cancellationToken).ConfigureAwait(false);
    }

    public Task<SourceResponse> GetManifestAsync(CancellationToken cancellationToken) =>
        GetRollingAsync("update-manifest.json", UpdateManifest.MaxBytes, cancellationToken);

    public async Task<SourceResponse?> GetManifestSignatureAsync(CancellationToken cancellationToken)
    {
        var response = await GetRollingAsync("update-manifest.json.sig", SignatureCap, cancellationToken)
            .ConfigureAwait(false);
        return response.StatusCode == 404 ? null : response;
    }

    public Task<SourceResponse> GetWhatsNewAsync(CancellationToken cancellationToken) =>
        GetRollingAsync("whatsnew.txt", WhatsNewCap, cancellationToken);

    public async Task DownloadAssetAsync(
        string assetName,
        string? permanentTag,
        Stream destination,
        IProgress<long>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var uri = AssetUri(assetName, permanentTag, suffix: null);
        using var response = await _follower.GetAsync(uri, _userAgent, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is < System.Net.HttpStatusCode.OK or >= System.Net.HttpStatusCode.MultipleChoices)
        {
            throw new HttpRequestException("The update download failed (" + (int)response.StatusCode + ").");
        }

        if (response.Content.Headers.ContentLength is > ArtifactIntegrity.MaxBytes)
        {
            throw new InvalidDataException("The update download was unexpectedly large.");
        }

        await CopyCapped(response.Content, destination, ArtifactIntegrity.MaxBytes, progress, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<string> GetAssetChecksumAsync(
        string assetName,
        string? permanentTag,
        CancellationToken cancellationToken)
    {
        var uri = AssetUri(assetName, permanentTag, suffix: ".sha256");
        var response = await SendAsync(uri, SidecarCap, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is < 200 or >= 300)
        {
            throw new HttpRequestException("The update checksum could not be downloaded.");
        }

        var text = Encoding.ASCII.GetString(response.Body);
        if (!Sha256Sidecar.TryParse(text, assetName, out var hash))
        {
            throw new InvalidDataException("The update checksum was not readable.");
        }

        return hash;
    }

    public void Dispose() => _follower.Dispose();

    private Task<SourceResponse> GetRollingAsync(string fileName, int cap, CancellationToken cancellationToken)
    {
        var uri = ReleaseNames.WithCacheBust(
            ReleaseNames.DownloadUri(_repo, ReleaseNames.RollingTag(_channel), fileName),
            _unixMilliseconds());
        return SendAsync(uri, cap, cancellationToken);
    }

    private Uri AssetUri(string assetName, string? permanentTag, string? suffix)
    {
        if (!ReleaseNames.IsValidAssetName(assetName))
        {
            throw new ArgumentException("The asset name is not valid.", nameof(assetName));
        }

        var tag = string.IsNullOrEmpty(permanentTag) ? ReleaseNames.RollingTag(_channel) : permanentTag;
        if (!ReleaseNames.IsValidTag(tag))
        {
            throw new ArgumentException("The release tag is not valid.", nameof(permanentTag));
        }

        var fileName = suffix is null ? assetName : assetName + suffix;
        if (!ReleaseNames.IsValidAssetName(fileName))
        {
            throw new ArgumentException("The asset name is not valid.", nameof(assetName));
        }

        return ReleaseNames.WithCacheBust(ReleaseNames.DownloadUri(_repo, tag, fileName), _unixMilliseconds());
    }

    private async Task<SourceResponse> SendAsync(Uri uri, int cap, CancellationToken cancellationToken)
    {
        using var response = await _follower.GetAsync(uri, _userAgent, cancellationToken).ConfigureAwait(false);
        var body = await ReadCapped(response.Content, cap, cancellationToken).ConfigureAwait(false);
        return new SourceResponse((int)response.StatusCode, body);
    }

    private static bool IsFallback(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException or InvalidDataException
        || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested);

    private static async Task<byte[]> ReadCapped(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (buffer.Length + read > maxBytes)
            {
                throw new InvalidDataException("The response exceeded the size cap.");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static async Task CopyCapped(
        HttpContent content,
        Stream destination,
        long maxBytes,
        IProgress<long>? progress,
        CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var chunk = new byte[81920];
        long total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new InvalidDataException("The update download was unexpectedly large.");
            }

            await destination.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            progress?.Report(total);
        }
    }
}
