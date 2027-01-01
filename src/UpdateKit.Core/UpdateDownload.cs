namespace UpdateKit;

public static class UpdateDownload
{
    public static async Task<PendingFile> DownloadVerifiedAsync(
        IUpdateSource source,
        string assetName,
        string? permanentTag,
        string stagingDirectory,
        AppVersion advertised,
        AppVersion running,
        string? manifestSha256,
        long? manifestSize,
        IProgress<long>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(assetName);
        ArgumentException.ThrowIfNullOrWhiteSpace(stagingDirectory);
        Directory.CreateDirectory(stagingDirectory);

        string? pendingPath = null;
        PendingFile? pending = null;
        try
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                pendingPath = NewPendingPath(stagingDirectory, assetName);
                var sidecar = await source.GetAssetChecksumAsync(assetName, permanentTag, cancellationToken)
                    .ConfigureAwait(false);
                await using (var output = new FileStream(pendingPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    await source.DownloadAssetAsync(assetName, permanentTag, output, progress, cancellationToken)
                        .ConfigureAwait(false);
                }

                var expectation = new ArtifactExpectation(
                    assetName,
                    SidecarText(sidecar, assetName),
                    manifestSha256,
                    manifestSize,
                    advertised,
                    running);
                // Zip containers are hashed and sized here. The helper checks the executable inside.
                var isZip = assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
                pending = PendingFile.OpenAndVerify(
                    pendingPath,
                    Path.Combine(stagingDirectory, "private"),
                    expectation,
                    verifySignatureAndVersion: !isZip);
                if (pending.IsUsable)
                {
                    return pending;
                }

                var retry = pending.Reason == "hash" && attempt == 0;
                var copy = pending.CopiedToPrivate ? pending.Path : null;
                pending.Dispose();
                pending = null;
                TryDelete(pendingPath);
                TryDelete(copy);
                pendingPath = null;
                if (retry)
                {
                    continue;
                }

                throw new InvalidDataException("The downloaded update failed verification.");
            }

            throw new InvalidDataException("The downloaded update failed its integrity check.");
        }
        catch (OperationCanceledException)
        {
            pending?.Dispose();
            TryDelete(pendingPath);
            throw;
        }
        catch
        {
            pending?.Dispose();
            TryDelete(pendingPath);
            throw;
        }
    }

    private static string SidecarText(string checksumOrText, string assetName)
    {
        if (Sha256Sidecar.TryParse(checksumOrText, assetName, out _))
        {
            return checksumOrText;
        }

        if (checksumOrText.Length == 64 && UpdateManifest.IsSha256Hex(checksumOrText))
        {
            return checksumOrText.ToLowerInvariant() + "  " + assetName + "\n";
        }

        return checksumOrText;
    }

    private static string NewPendingPath(string directory, string assetName)
    {
        var extension = Path.GetExtension(assetName);
        if (!extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            extension = string.IsNullOrEmpty(extension) ? ".bin" : extension;
        }

        var stem = Path.GetFileNameWithoutExtension(assetName);
        return Path.Combine(directory, stem + "." + Guid.NewGuid().ToString("N") + extension);
    }

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // The caller already failed the download. A locked partial file is left for a later cleanup.
        }
    }
}
