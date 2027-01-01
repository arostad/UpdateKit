namespace UpdateKit;

/// <summary>
/// Opens a downloaded file with read sharing only (deny write and delete), then hashes and
/// verifies it through that handle. If the deny-write open fails, the file is copied and the copy is verified.
/// A refused file is never marked usable.
/// </summary>
public sealed class PendingFile : IDisposable
{
    private FileStream? _stream;
    private bool _disposed;

    private PendingFile(FileStream stream, string path, bool copiedToPrivate)
    {
        _stream = stream;
        Path = path;
        CopiedToPrivate = copiedToPrivate;
    }

    public string Path { get; }

    public bool CopiedToPrivate { get; }

    public bool IsUsable { get; private set; }

    public bool HashMatched { get; private set; }

    public string? Sha256 { get; private set; }

    public string? Reason { get; private set; }

    public FileStream? Handle => _disposed ? null : _stream;

    public static PendingFile OpenAndVerify(string path, string privateDirectory, ArtifactExpectation expectation) =>
        OpenAndVerify(path, privateDirectory, expectation, verifySignatureAndVersion: true);

    /// <param name="verifySignatureAndVersion">
    /// False for a zip container. The hash is still checked through the locked handle.
    /// The helper checks Authenticode and file version on the executable inside the archive.
    /// </param>
    public static PendingFile OpenAndVerify(
        string path,
        string privateDirectory,
        ArtifactExpectation expectation,
        bool verifySignatureAndVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(privateDirectory);
        ArgumentNullException.ThrowIfNull(expectation);

        var opened = TryOpenStrict(path);
        var copied = false;
        var verifyPath = path;
        if (opened is null)
        {
            Directory.CreateDirectory(privateDirectory);
            var privateFolder = System.IO.Path.Combine(privateDirectory, "private-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(privateFolder);
            verifyPath = System.IO.Path.Combine(privateFolder, System.IO.Path.GetFileName(path));
            CopyPermissive(path, verifyPath);
            opened = TryOpenStrict(verifyPath)
                ?? throw new IOException("The update file could not be locked.");
            copied = true;
        }

        var pending = new PendingFile(opened, verifyPath, copied);
        try
        {
            pending.Evaluate(expectation, verifySignatureAndVersion);
            return pending;
        }
        catch
        {
            pending.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stream?.Dispose();
        _stream = null;
    }

    private void Evaluate(ArtifactExpectation expectation, bool verifySignatureAndVersion)
    {
        var integrity = ArtifactIntegrity.Check(
            _stream!,
            expectation.SidecarText,
            expectation.AssetName,
            expectation.ManifestSha256,
            expectation.ManifestSize);
        Sha256 = integrity.ActualHash;
        HashMatched = integrity.HashMatched;
        if (!integrity.Ok)
        {
            Reason = integrity.Reason;
            IsUsable = false;
            return;
        }

        if (!verifySignatureAndVersion)
        {
            IsUsable = true;
            Reason = null;
            return;
        }

        var authenticode = AuthenticodeVerifier.Verify(_stream!, Path);
        if (!authenticode.Accepted)
        {
            Reason = "authenticode";
            IsUsable = false;
            return;
        }

        if (!FileVersionCheck.MatchesAdvertised(Path, expectation.Advertised, expectation.Running))
        {
            Reason = "file-version";
            IsUsable = false;
            return;
        }

        IsUsable = true;
        Reason = null;
    }

    private static FileStream? TryOpenStrict(string path)
    {
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void CopyPermissive(string source, string destination)
    {
        using var input = new FileStream(
            source,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
    }
}
