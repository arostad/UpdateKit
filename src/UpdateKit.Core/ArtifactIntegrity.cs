using System.Security.Cryptography;

namespace UpdateKit;

public readonly record struct IntegrityResult(
    bool Ok,
    bool HashMatched,
    bool SizeOk,
    bool SidecarOk,
    string ActualHash,
    string? Reason)
{
    public bool ShouldRetry => SidecarOk && !HashMatched;
}

public sealed record ArtifactExpectation(
    string AssetName,
    string SidecarText,
    string? ManifestSha256,
    long? ManifestSize,
    AppVersion Advertised,
    AppVersion Running);

/// <summary>Shared hash and size check used by the app and, later, the helper.</summary>
public static class ArtifactIntegrity
{
    public const long DefaultMinBytes = 1_000_000;

    public const long MaxBytes = 500L * 1024 * 1024;

    public static long MinimumSize(long? manifestSize) => manifestSize ?? DefaultMinBytes;

    public static bool SizeAllowed(long length, long? manifestSize)
    {
        if (length < 0 || length > MaxBytes)
        {
            return false;
        }

        if (manifestSize is long exact)
        {
            return length == exact && exact >= 0 && exact <= MaxBytes;
        }

        return length >= DefaultMinBytes;
    }

    public static string Hash(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek)
        {
            throw new ArgumentException("The file stream must be seekable.", nameof(stream));
        }

        stream.Position = 0;
        var hash = SHA256.HashData(stream);
        stream.Position = 0;
        return Convert.ToHexStringLower(hash);
    }

    public static IntegrityResult Check(
        Stream stream,
        string sidecarText,
        string assetName,
        string? manifestSha256,
        long? manifestSize)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var length = stream.CanSeek ? stream.Length : -1;
        if (!SizeAllowed(length, manifestSize) && length > MaxBytes)
        {
            return new IntegrityResult(false, false, false, false, "", "size");
        }

        string actual;
        try
        {
            actual = Hash(stream);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or CryptographicException)
        {
            return new IntegrityResult(false, false, false, false, "", "hash");
        }

        if (!Sha256Sidecar.TryParse(sidecarText, assetName, out var expected))
        {
            return new IntegrityResult(false, false, SizeAllowed(length, manifestSize), false, actual, "sidecar");
        }

        var hashMatched = string.Equals(actual, expected, StringComparison.Ordinal);
        if (!string.IsNullOrEmpty(manifestSha256)
            && !string.Equals(actual, manifestSha256, StringComparison.OrdinalIgnoreCase))
        {
            hashMatched = false;
        }

        var sizeOk = SizeAllowed(length, manifestSize);
        if (hashMatched && sizeOk)
        {
            return new IntegrityResult(true, true, true, true, actual, null);
        }

        return new IntegrityResult(false, hashMatched, sizeOk, true, actual, hashMatched ? "size" : "hash");
    }
}
