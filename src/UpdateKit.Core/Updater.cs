using System.Globalization;
using System.Text;

namespace UpdateKit;

/// <summary>
/// Update checks, the prompt, and helper launch. Helper mode never acquires &lt;App&gt;.Running
/// and never writes update-healthy.txt.
/// </summary>
public sealed class Updater : IDisposable
{
    private const string DownloadFailedMessage = "The update could not be downloaded. Nothing was changed.";

    private readonly UpdateKitConfig _config;
    private readonly IUpdateUi _ui;
    private readonly SemaphoreSlim _checkGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _bannerGate = new();
    private GitHubReleaseSource? _ownedSource;
    private IUpdateStateStore? _ownedStore;
    private Task? _dailyTask;
    private int _disposed;

    public Updater(UpdateKitConfig config, IUpdateUi ui)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentException.ThrowIfNullOrWhiteSpace(config.AppName);
        ArgumentException.ThrowIfNullOrWhiteSpace(config.DisplayName);
        ArgumentException.ThrowIfNullOrWhiteSpace(config.SettingsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(config.StagingDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(config.InnoAppId);
        ArgumentException.ThrowIfNullOrWhiteSpace(config.RunningMutexName);
        if (!ReleaseNames.IsValidRepo(config.GitHubRepo))
        {
            throw new ArgumentException("The GitHub repo must be owner/name.", nameof(config));
        }

        _config = config;
        _ui = ui;
    }

    public static bool IsHelperProcess { get; private set; }

    public event EventHandler<UpdateOffer>? UpdateAvailable;

    internal static void EnterHelperMode() => IsHelperProcess = true;

    /// <summary>
    /// Call first in Main. Returns an exit code when this process is the helper, otherwise null.
    /// </summary>
    public static int? TryRunHelper(string[] args, HelperRuntimeConfig config) =>
        UpdateHelper.TryRun(args, config);

    /// <summary>
    /// When the new version was launched with <c>--updatekit-first-start</c>, mark the pending
    /// record started before the rest of startup. Does nothing when there is no pending record.
    /// </summary>
    public static void MarkFirstStartIfRequested(string[] args, string settingsDirectory)
    {
        if (args is null || string.IsNullOrWhiteSpace(settingsDirectory))
        {
            return;
        }

        foreach (var argument in args)
        {
            if (!string.Equals(argument, HelperArguments.FirstStartArg, StringComparison.Ordinal))
            {
                continue;
            }

            UpdateMarkers.MarkStarted(settingsDirectory);
            return;
        }
    }

    /// <summary>
    /// Writes update-healthy.txt after the main window is up. No-op in the helper process.
    /// </summary>
    public static void NotifyStartupHealthy(string settingsDirectory, AppVersion runningVersion)
    {
        if (IsHelperProcess || string.IsNullOrWhiteSpace(settingsDirectory))
        {
            return;
        }

        UpdateMarkers.WriteHealthy(settingsDirectory, runningVersion);
    }

    /// <summary>
    /// Rolls back a started update that never wrote a matching healthy marker.
    /// Returns true when this process must exit because the previous version was relaunched
    /// or startup must not continue.
    /// </summary>
    public static bool TryRollbackOnLaunch(HelperRuntimeConfig config) =>
        RollbackOnLaunch.TryRecover(config);

    /// <summary>
    /// Writes the healthy marker, then shows the success banner once when update-success.txt
    /// matches the running version. A stale marker is deleted with no banner.
    /// The banner is shown even when automatic checks are off.
    /// </summary>
    public void NotifyStartupHealthy()
    {
        ThrowIfDisposed();
        NotifyStartupHealthy(_config.SettingsDirectory, _config.RunningVersion);
        ShowSuccessBanner();
    }

    public async Task OnAppLaunchedAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var ct = linked.Token;
        HelperLauncher.CleanupOldHelpers(_config.StagingDirectory);
        LaterSnooze.Clear(Store);

        var error = UpdateMarkers.ReadAndDeleteError(_config.SettingsDirectory, _config.LegacyErrorFilePaths);
        if (!string.IsNullOrWhiteSpace(error))
        {
            await _ui.ShowMessageAsync(error, ct).ConfigureAwait(false);
        }

        if (!UpdateFetchPolicy.ShouldRunAutomaticCheck(AutomaticEnabled(), _config.AppName))
        {
            return;
        }

        await RunAutomaticCheckAsync(ct).ConfigureAwait(false);
        StartDailyTimer();
    }

    public async Task<ManualCheckResult> CheckManuallyAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var ct = linked.Token;
        await _checkGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Probe probe;
            try
            {
                probe = await CheckCoreAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                probe = Probe.Unreachable();
            }

            if (probe.Status == ManualCheckStatus.UpToDate)
            {
                var message = FormatUpToDate();
                await _ui.ShowMessageAsync(message, ct).ConfigureAwait(false);
                return new ManualCheckResult(ManualCheckStatus.UpToDate, _config.RunningVersion, null, message);
            }

            if (probe.Status != ManualCheckStatus.UpdateAvailable || probe.Offer is null)
            {
                var message = Strings.Unreachable;
                await _ui.ShowMessageAsync(message, ct).ConfigureAwait(false);
                return new ManualCheckResult(ManualCheckStatus.Unreachable, null, null, message);
            }

            await ShowOfferAsync(probe.Offer, ct).ConfigureAwait(false);
            return new ManualCheckResult(
                ManualCheckStatus.UpdateAvailable,
                probe.Offer.Version,
                probe.Offer,
                FormatPrompt(probe.Offer));
        }
        finally
        {
            _checkGate.Release();
        }
    }

    /// <summary>
    /// Downloads and verifies the offer, then stages the helper and asks the app to exit.
    /// Returns false when Cancel, a busy wait, another copy, or verification stops the update.
    /// The running install is left unchanged unless the helper was started.
    /// </summary>
    public async Task<bool> StartUpdateAsync(UpdateOffer offer, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(offer);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var ct = linked.Token;
        await _checkGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await StartUpdateCoreAsync(offer, ct).ConfigureAwait(false);
        }
        finally
        {
            _checkGate.Release();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _lifetime.Cancel();
        try
        {
            _dailyTask?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        _checkGate.Dispose();
        _ownedSource?.Dispose();
        _lifetime.Dispose();
    }

    private async Task RunAutomaticCheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            await RunAutomaticCheckGuardedAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            // Automatic check errors stay silent.
        }
    }

    private async Task RunAutomaticCheckGuardedAsync(CancellationToken cancellationToken)
    {
        await _checkGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var probe = await CheckCoreAsync(cancellationToken).ConfigureAwait(false);
            if (probe.Status != ManualCheckStatus.UpdateAvailable || probe.Offer is null)
            {
                return;
            }

            if (!probe.Offer.Mandatory && IsSnoozed())
            {
                return;
            }

            await ShowOfferAsync(probe.Offer, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _checkGate.Release();
        }
    }

    private async Task ShowOfferAsync(UpdateOffer offer, CancellationToken cancellationToken)
    {
        await WaitUntilNotBusyAsync(cancellationToken).ConfigureAwait(false);
        UpdateAvailable?.Invoke(this, offer);
        Func<CancellationToken, Task<WhatsNewFetchResult>>? fetch = null;
        if (offer.HasWhatsNew)
        {
            fetch = token => WhatsNewFetcher.FetchAsync(
                Source,
                offer.Version,
                _config.GitHubRepo,
                offer.WhatsNewSha256,
                Strings.WhatsNewUnavailable,
                token);
        }

        var choice = await _ui.ShowPromptAsync(offer, fetch, cancellationToken).ConfigureAwait(false);
        if (choice == PromptChoice.Update)
        {
            await StartUpdateCoreAsync(offer, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (choice == PromptChoice.Later && !offer.Mandatory)
        {
            LaterSnooze.Record(Store, Now());
        }
    }

    private async Task<bool> StartUpdateCoreAsync(UpdateOffer offer, CancellationToken cancellationToken)
    {
        await WaitUntilNotBusyAsync(cancellationToken).ConfigureAwait(false);
        var progressCancel = new CancellationTokenSource();
        var view = _ui.ShowProgress(Strings.Downloading, progressCancel)
            ?? throw new InvalidOperationException("ShowProgress returned null.");
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, progressCancel.Token);
            PendingFile pending;
            try
            {
                pending = await UpdateDownload.DownloadVerifiedAsync(
                    Source,
                    AssetName(offer),
                    offer.UsePermanentTag ? offer.PermanentTag ?? offer.Version.PermanentTag : null,
                    _config.StagingDirectory,
                    offer.Version,
                    _config.RunningVersion,
                    offer.ManifestAssetSha256,
                    offer.ManifestAssetSize,
                    new ByteProgress(view, offer.ManifestAssetSize),
                    linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch
            {
                await _ui.ShowMessageAsync(DownloadFailedMessage, CancellationToken.None).ConfigureAwait(false);
                return false;
            }

            using (pending)
            {
                if (!pending.IsUsable || pending.CopiedToPrivate || string.IsNullOrEmpty(pending.Sha256))
                {
                    pending.Dispose();
                    TryDelete(pending.Path);
                    await _ui.ShowMessageAsync(DownloadFailedMessage, CancellationToken.None).ConfigureAwait(false);
                    return false;
                }

                var pendingPath = pending.Path;
                var sha = pending.Sha256;
                pending.Dispose();

                var exe = RunningExe();
                if (string.IsNullOrWhiteSpace(exe) || CopiesAreOpen(exe))
                {
                    await _ui.ShowMessageAsync(FormatOtherCopies(), CancellationToken.None).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(exe) || CopiesAreOpen(exe))
                    {
                        TryDelete(pendingPath);
                        return false;
                    }
                }

                await WaitUntilNotBusyAsync(cancellationToken).ConfigureAwait(false);

                var target = Path.GetDirectoryName(Path.GetFullPath(exe));
                if (string.IsNullOrEmpty(target))
                {
                    TryDelete(pendingPath);
                    await _ui.ShowMessageAsync(DownloadFailedMessage, CancellationToken.None).ConfigureAwait(false);
                    return false;
                }

                var verb = offer.Mode == InstallMode.Installed
                    ? HelperArguments.ApplyInstallerUpdateVerb
                    : HelperArguments.ApplyUpdateVerb;
                try
                {
                    var launch = HelperLauncher.StageAndLaunchHelper(
                        exe,
                        _config.StagingDirectory,
                        verb,
                        Path.GetFileName(pendingPath),
                        target,
                        sha,
                        Environment.ProcessId,
                        offer.Version);
                    launch.Process.Dispose();
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    TryDelete(pendingPath);
                    await _ui.ShowMessageAsync(DownloadFailedMessage, CancellationToken.None).ConfigureAwait(false);
                    return false;
                }

                _config.RequestAppExit?.Invoke();
                return true;
            }
        }
        finally
        {
            view.Dispose();
            progressCancel.Dispose();
        }
    }

    private async Task<Probe> CheckCoreAsync(CancellationToken cancellationToken)
    {
        var localNow = LocalNow();
        var request = UpdateFetchPolicy.CreateVersionRequest(Store, localNow, _config.AppName);
        var version = await Source.GetVersionTextAsync(request, cancellationToken).ConfigureAwait(false);
        var workerSucceeded = version.FromWorker && version.StatusCode is >= 200 and < 300;
        UpdateFetchPolicy.RecordCountedWorkerSuccess(Store, localNow, request.Counted, workerSucceeded);
        if (version.StatusCode is < 200 or >= 300)
        {
            return Probe.Unreachable();
        }

        var versionText = Decode(version.Body);
        byte[]? manifestBytes = null;
        byte[]? signature = null;
        UpdateManifest? liveManifest = null;
        var manifest = await Source.GetManifestAsync(cancellationToken).ConfigureAwait(false);
        if (manifest.StatusCode == 404)
        {
            manifestBytes = null;
        }
        else if (manifest.StatusCode is >= 200 and < 300)
        {
            manifestBytes = manifest.Body;
            var sig = await Source.GetManifestSignatureAsync(cancellationToken).ConfigureAwait(false);
            if (sig is null || sig.StatusCode == 404)
            {
                signature = null;
            }
            else if (sig.StatusCode is >= 200 and < 300)
            {
                signature = sig.Body;
            }
            else
            {
                return Probe.Unreachable();
            }

            var parsed = UpdateManifest.Parse(manifestBytes);
            if (parsed.Ok && parsed.Manifest is not null && Now() <= parsed.Manifest.Expires)
            {
                liveManifest = parsed.Manifest;
            }
        }
        else
        {
            return Probe.Unreachable();
        }

        var state = UpdateState.Read(Store);
        var evaluation = UpdateEvaluator.Evaluate(
            _config.RunningVersion,
            versionText,
            manifestBytes,
            signature,
            state,
            Now(),
            _config.AppName,
            _config.Channel,
            _config.ManifestKeys ?? ManifestKeyRing.None);
        evaluation.NextState.Write(Store);
        if (evaluation.Status == EvaluationStatus.Failed)
        {
            return Probe.Unreachable();
        }

        if (evaluation.Status != EvaluationStatus.Offer || evaluation.Version is not AppVersion offered)
        {
            return Probe.UpToDate();
        }

        var mode = DetectMode();
        string? assetSha = null;
        long? assetSize = null;
        string? notesSha = null;
        if (liveManifest is not null && SameRelease(liveManifest.Version, offered))
        {
            var assetName = AssetName(offered, mode);
            foreach (var asset in liveManifest.Assets)
            {
                if (string.Equals(asset.Name, assetName, StringComparison.Ordinal))
                {
                    assetSha = asset.Sha256;
                    assetSize = asset.Size;
                    break;
                }
            }

            if (evaluation.HasWhatsNew)
            {
                notesSha = liveManifest.WhatsNewSha256;
            }
        }

        var offer = new UpdateOffer(
            offered,
            evaluation.Mandatory,
            evaluation.HasWhatsNew,
            mode,
            evaluation.UsePermanentTag,
            evaluation.PermanentTag,
            notesSha,
            assetSha,
            assetSize);
        return Probe.Available(offer);
    }

    private void ShowSuccessBanner()
    {
        AppVersion success;
        try
        {
            var read = UpdateMarkers.ReadSuccess(_config.SettingsDirectory);
            if (read is null)
            {
                return;
            }

            success = read.Value;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return;
        }

        if (success != _config.RunningVersion)
        {
            UpdateMarkers.DeleteSuccess(_config.SettingsDirectory);
            return;
        }

        if (!IsCurrentlyBusy())
        {
            PublishBanner(success);
            return;
        }

        _ = ShowBannerWhenIdleAsync(success);
    }

    private async Task ShowBannerWhenIdleAsync(AppVersion version)
    {
        try
        {
            await WaitUntilNotBusyAsync(_lifetime.Token).ConfigureAwait(false);
            PublishBanner(version);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void PublishBanner(AppVersion version)
    {
        lock (_bannerGate)
        {
            var current = UpdateMarkers.ReadSuccess(_config.SettingsDirectory);
            if (current != version)
            {
                return;
            }

            var text = string.Format(CultureInfo.InvariantCulture, Strings.UpdatedBanner, version.ToString());
            _ui.ShowBanner(text, _config.BannerDuration);
            UpdateMarkers.DeleteSuccess(_config.SettingsDirectory);
        }
    }

    private void StartDailyTimer()
    {
        if (_dailyTask is not null)
        {
            return;
        }

        var interval = _config.DailyCheckInterval < TimeSpan.FromMilliseconds(1)
            ? TimeSpan.FromMilliseconds(1)
            : _config.DailyCheckInterval;
        _dailyTask = Task.Run(() => DailyLoopAsync(interval));
    }

    private async Task DailyLoopAsync(TimeSpan interval)
    {
        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(_lifetime.Token).ConfigureAwait(false))
            {
                if (!UpdateFetchPolicy.ShouldRunAutomaticCheck(AutomaticEnabled(), _config.AppName))
                {
                    continue;
                }

                try
                {
                    await RunAutomaticCheckAsync(_lifetime.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task WaitUntilNotBusyAsync(CancellationToken cancellationToken)
    {
        var busy = _config.IsBusy;
        if (busy is null)
        {
            return;
        }

        var delay = _config.BusyPollInterval < TimeSpan.Zero ? TimeSpan.Zero : _config.BusyPollInterval;
        while (busy())
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    private bool IsCurrentlyBusy()
    {
        var busy = _config.IsBusy;
        return busy is not null && busy();
    }

    private bool IsSnoozed() => LaterSnooze.IsActive(UpdateState.Read(Store).LaterSnoozeTime, Now());

    private bool AutomaticEnabled() => _config.AutomaticChecksEnabled?.Invoke() ?? true;

    private DateTimeOffset Now() => _config.Clock?.Invoke() ?? DateTimeOffset.Now;

    private DateTime LocalNow() => _config.LocalClock?.Invoke() ?? DateTime.Now;

    private UpdateStrings Strings => _config.Strings ?? UpdateStrings.English;

    private IUpdateStateStore Store => _config.StateStore ?? (_ownedStore ??= new JsonFileStateStore(_config.SettingsDirectory));

    private IUpdateSource Source => _config.Source ?? (_ownedSource ??= CreateDefaultSource());

    private GitHubReleaseSource CreateDefaultSource() =>
        new(
            _config.AppName,
            _config.RunningVersion,
            _config.GitHubRepo,
            _config.Channel,
            _config.WorkerHost,
            stateStore: Store,
            localNow: LocalNow,
            unixTimeMilliseconds: () => Now().ToUnixTimeMilliseconds());

    private string RunningExe() =>
        string.IsNullOrWhiteSpace(_config.RunningExePath) ? Environment.ProcessPath ?? "" : _config.RunningExePath;

    private InstallMode DetectMode()
    {
        var exe = RunningExe();
        if (string.IsNullOrWhiteSpace(exe))
        {
            return InstallMode.Portable;
        }

        try
        {
            return InstallModeDetector.Detect(exe, _config.InnoAppId);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return InstallMode.Portable;
        }
    }

    private string AssetName(UpdateOffer offer) => AssetName(offer.Version, offer.Mode);

    private string AssetName(AppVersion version, InstallMode mode)
    {
        if (mode == InstallMode.Installed)
        {
            if (_config.InstalledAssetName is not null)
            {
                return _config.InstalledAssetName(version);
            }

            var beta = version.Beta || _config.Channel == UpdateChannel.Beta;
            return beta
                ? _config.AppName + "-Installer-v" + version.ToString() + "-beta.exe"
                : _config.AppName + "-Installer-v" + version.ToString() + ".exe";
        }

        if (_config.PortableAssetName is not null)
        {
            return _config.PortableAssetName(version);
        }

        var portableBeta = version.Beta || _config.Channel == UpdateChannel.Beta;
        var extension = _config.PortablePackage == PortablePackage.Zip ? ".zip" : ".exe";
        return _config.AppName + "-Portable" + (portableBeta ? "-beta" : "") + extension;
    }

    private static bool CopiesAreOpen(string exe)
    {
        try
        {
            return OtherInstancesChecker.HasOtherCopies(exe, Environment.ProcessId);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private string FormatUpToDate() =>
        string.Format(CultureInfo.InvariantCulture, Strings.UpToDate, _config.RunningVersion.ToString());

    private string FormatPrompt(UpdateOffer offer) =>
        string.Format(
            CultureInfo.InvariantCulture,
            Strings.PromptBody,
            _config.DisplayName,
            "v" + offer.Version.ToString(),
            "v" + _config.RunningVersion.ToString());

    private string FormatOtherCopies() =>
        string.Format(CultureInfo.InvariantCulture, Strings.OtherCopiesOpen, _config.DisplayName);

    private static string? Decode(byte[] body)
    {
        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(body);
        }
        catch (Exception exception) when (exception is DecoderFallbackException or ArgumentException)
        {
            return null;
        }
    }

    private static bool SameRelease(AppVersion left, AppVersion right) =>
        left.Major == right.Major
        && left.Minor == right.Minor
        && left.Patch == right.Patch
        && left.Beta == right.Beta;

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed != 0, this);

    private sealed class ByteProgress : IProgress<long>
    {
        private readonly IProgressView _view;
        private readonly long? _total;

        public ByteProgress(IProgressView view, long? total)
        {
            _view = view;
            _total = total;
        }

        public void Report(long value) => _view.Report(value, _total);
    }

    private sealed class Probe
    {
        public required ManualCheckStatus Status { get; init; }

        public UpdateOffer? Offer { get; init; }

        public static Probe UpToDate() => new() { Status = ManualCheckStatus.UpToDate };

        public static Probe Unreachable() => new() { Status = ManualCheckStatus.Unreachable };

        public static Probe Available(UpdateOffer offer) => new() { Status = ManualCheckStatus.UpdateAvailable, Offer = offer };
    }
}
