namespace UpdateKit;

public interface IUpdateSource
{
    Task<SourceResponse> GetVersionTextAsync(VersionRequest request, CancellationToken cancellationToken);

    Task<SourceResponse> GetManifestAsync(CancellationToken cancellationToken);

    Task<SourceResponse?> GetManifestSignatureAsync(CancellationToken cancellationToken);

    Task<SourceResponse> GetWhatsNewAsync(CancellationToken cancellationToken);

    Task DownloadAssetAsync(
        string assetName,
        string? permanentTag,
        Stream destination,
        IProgress<long>? progress,
        CancellationToken cancellationToken);

    Task<string> GetAssetChecksumAsync(string assetName, string? permanentTag, CancellationToken cancellationToken);

    IReadOnlyCollection<string> AllowedHosts { get; }
}

public sealed record VersionRequest(bool Counted);

public sealed record SourceResponse(int StatusCode, byte[] Body)
{
    /// <summary>True when this body is the Worker response that was actually used.</summary>
    public bool FromWorker { get; init; }
}
