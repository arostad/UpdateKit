namespace UpdateKit;

public enum PromptChoice
{
    Update,
    Later,
    Dismissed,
}

public enum ManualCheckStatus
{
    UpToDate,
    UpdateAvailable,
    Unreachable,
}

public sealed record UpdateOffer(
    AppVersion Version,
    bool Mandatory,
    bool HasWhatsNew,
    InstallMode Mode,
    bool UsePermanentTag = false,
    string? PermanentTag = null,
    string? WhatsNewSha256 = null,
    string? ManifestAssetSha256 = null,
    long? ManifestAssetSize = null);

public sealed record ManualCheckResult(
    ManualCheckStatus Status,
    AppVersion? Version,
    UpdateOffer? Offer,
    string Message);

/// <summary>
/// Progress window with Cancel. Disposing it closes the window.
/// </summary>
public interface IProgressView : IDisposable
{
    void Report(long bytesReceived, long? totalBytes = null);
}

/// <summary>
/// UI surface implemented by each adapter. The library does not reference a UI framework.
/// </summary>
public interface IUpdateUi
{
    /// <summary>
    /// Later is hidden when <see cref="UpdateOffer.Mandatory"/> is true.
    /// The What's new link is shown only when <see cref="UpdateOffer.HasWhatsNew"/> is true.
    /// <paramref name="fetchWhatsNew"/> runs only when that link is clicked.
    /// </summary>
    Task<PromptChoice> ShowPromptAsync(
        UpdateOffer offer,
        Func<CancellationToken, Task<WhatsNewFetchResult>>? fetchWhatsNew,
        CancellationToken cancellationToken);

    IProgressView ShowProgress(string title, CancellationTokenSource cancelSource);

    Task ShowWhatsNewAsync(WhatsNewContent content, CancellationToken cancellationToken);

    void ShowBanner(string text, TimeSpan visibleFor);

    Task ShowMessageAsync(string text, CancellationToken cancellationToken);

    /// <summary>Adapter-specific object used to marshal back to the UI thread. Null in headless tests.</summary>
    object? DispatcherTarget { get; }
}
