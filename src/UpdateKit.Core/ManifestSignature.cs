using System.Security.Cryptography;
using System.Text;

namespace UpdateKit;

public sealed record ManifestPublicKey(string KeyId, ECDsa Key);

/// <summary>Public keys used to verify manifest signatures. v1 ships with none.</summary>
public sealed class ManifestKeyRing
{
    public static ManifestKeyRing None { get; } = new(Array.Empty<ManifestPublicKey>());

    private readonly Dictionary<string, ECDsa> _keys;

    public ManifestKeyRing(IEnumerable<ManifestPublicKey> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        _keys = new Dictionary<string, ECDsa>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentException.ThrowIfNullOrWhiteSpace(key.KeyId);
            ArgumentNullException.ThrowIfNull(key.Key);
            if (!_keys.TryAdd(key.KeyId, key.Key))
            {
                throw new ArgumentException("Duplicate manifest key id '" + key.KeyId + "'.", nameof(keys));
            }
        }
    }

    public ECDsa? Find(string? keyId) =>
        keyId is not null && _keys.TryGetValue(keyId, out var key) ? key : null;
}

public static class ManifestSignature
{
    public const int SignatureLength = 64;

    public enum Status
    {
        Missing,
        Valid,
        Invalid,
        UnknownKey,
    }

    public static bool TryDecode(byte[] signatureFile, out byte[] raw)
    {
        raw = [];
        if (signatureFile.Length == 0)
        {
            return false;
        }

        var text = Encoding.UTF8.GetString(signatureFile);
        var compact = new string(text.Where(static character => !char.IsWhiteSpace(character)).ToArray());
        if (compact.Length == 0)
        {
            return false;
        }

        try
        {
            raw = Convert.FromBase64String(compact);
        }
        catch (FormatException)
        {
            return false;
        }

        return raw.Length == SignatureLength;
    }

    /// <summary>
    /// Verifies an ES256 signature over the exact manifest bytes.
    /// The signature file is base64 of IEEE P1363 r||s (64 bytes). key_id selects the key.
    /// </summary>
    public static Status Verify(byte[] manifestBytes, byte[]? signatureFile, string? keyId, ManifestKeyRing keys)
    {
        ArgumentNullException.ThrowIfNull(manifestBytes);
        ArgumentNullException.ThrowIfNull(keys);
        if (signatureFile is null)
        {
            return Status.Missing;
        }

        if (!TryDecode(signatureFile, out var raw))
        {
            return Status.Invalid;
        }

        var key = keys.Find(keyId);
        if (key is null)
        {
            return Status.UnknownKey;
        }

        var ok = key.VerifyData(
            manifestBytes,
            raw,
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return ok ? Status.Valid : Status.Invalid;
    }
}
