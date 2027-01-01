using System.Globalization;
using System.Text.Json;

namespace UpdateKit;

public sealed record ManifestAsset(string Name, string Kind, string Sha256, long Size);

public sealed class UpdateManifest
{
    public const int MaxBytes = 256 * 1024;

    public const int SupportedSchema = 1;

    public required int Schema { get; init; }

    public required string App { get; init; }

    public required UpdateChannel Channel { get; init; }

    public required AppVersion Version { get; init; }

    public AppVersion? MinVersion { get; init; }

    public string? Published { get; init; }

    public required DateTimeOffset Expires { get; init; }

    public IReadOnlyList<string> Capabilities { get; init; } = [];

    public string? LibrarySha { get; init; }

    public IReadOnlyList<ManifestAsset> Assets { get; init; } = [];

    public string? WhatsNewSha256 { get; init; }

    public string? KeyId { get; init; }

    public IReadOnlyList<AppVersion> Revoked { get; init; } = [];

    public static ManifestParseResult Parse(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length > MaxBytes)
        {
            return ManifestParseResult.Fail("manifest-size");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(bytes);
        }
        catch (JsonException)
        {
            return ManifestParseResult.Fail("manifest-json");
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return ManifestParseResult.Fail("manifest-json");
            }

            var root = document.RootElement;
            if (!root.TryGetProperty("schema", out var schemaElement)
                || schemaElement.ValueKind != JsonValueKind.Number
                || !schemaElement.TryGetInt32(out var schema)
                || schema != SupportedSchema)
            {
                return ManifestParseResult.Fail("schema");
            }

            if (!TryString(root, "app", out var app) || app.Length == 0)
            {
                return ManifestParseResult.Fail("app");
            }

            if (!TryString(root, "channel", out var channelText))
            {
                return ManifestParseResult.Fail("channel");
            }

            UpdateChannel channel;
            if (channelText.Equals("stable", StringComparison.OrdinalIgnoreCase))
            {
                channel = UpdateChannel.Stable;
            }
            else if (channelText.Equals("beta", StringComparison.OrdinalIgnoreCase))
            {
                channel = UpdateChannel.Beta;
            }
            else
            {
                return ManifestParseResult.Fail("channel");
            }

            if (!TryString(root, "version", out var versionText) || !AppVersion.TryParse(versionText, out var version))
            {
                return ManifestParseResult.Fail("manifest-version");
            }

            AppVersion? minimum = null;
            if (root.TryGetProperty("min_version", out var minimumElement) && minimumElement.ValueKind != JsonValueKind.Null)
            {
                if (minimumElement.ValueKind != JsonValueKind.String
                    || !AppVersion.TryParse(minimumElement.GetString(), out var parsedMinimum))
                {
                    return ManifestParseResult.Fail("min-version");
                }

                minimum = parsedMinimum;
            }

            string? published = null;
            if (root.TryGetProperty("published", out var publishedElement) && publishedElement.ValueKind != JsonValueKind.Null)
            {
                if (publishedElement.ValueKind != JsonValueKind.String)
                {
                    return ManifestParseResult.Fail("published");
                }

                published = publishedElement.GetString();
            }

            if (!root.TryGetProperty("expires", out var expiresElement) || expiresElement.ValueKind == JsonValueKind.Null)
            {
                return ManifestParseResult.Fail("expires");
            }

            if (expiresElement.ValueKind != JsonValueKind.String
                || !DateTimeOffset.TryParse(
                    expiresElement.GetString(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var expires))
            {
                return ManifestParseResult.Fail("expires");
            }

            var capabilities = new List<string>();
            if (root.TryGetProperty("capabilities", out var capabilitiesElement)
                && capabilitiesElement.ValueKind != JsonValueKind.Null)
            {
                if (capabilitiesElement.ValueKind != JsonValueKind.Array)
                {
                    return ManifestParseResult.Fail("capabilities");
                }

                foreach (var item in capabilitiesElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String)
                    {
                        return ManifestParseResult.Fail("capabilities");
                    }

                    var capability = item.GetString();
                    if (!string.IsNullOrEmpty(capability))
                    {
                        capabilities.Add(capability);
                    }
                }
            }

            string? librarySha = null;
            if (root.TryGetProperty("library_sha", out var libraryElement) && libraryElement.ValueKind != JsonValueKind.Null)
            {
                if (libraryElement.ValueKind != JsonValueKind.String)
                {
                    return ManifestParseResult.Fail("library-sha");
                }

                librarySha = libraryElement.GetString();
            }

            var assets = new List<ManifestAsset>();
            var assetNames = new HashSet<string>(StringComparer.Ordinal);
            if (root.TryGetProperty("assets", out var assetsElement) && assetsElement.ValueKind != JsonValueKind.Null)
            {
                if (assetsElement.ValueKind != JsonValueKind.Array)
                {
                    return ManifestParseResult.Fail("asset");
                }

                foreach (var item in assetsElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        return ManifestParseResult.Fail("asset");
                    }

                    if (!TryString(item, "name", out var name) || !ReleaseNames.IsValidAssetName(name))
                    {
                        return ManifestParseResult.Fail("asset");
                    }

                    if (!TryString(item, "kind", out var kind) || kind.Length == 0)
                    {
                        return ManifestParseResult.Fail("asset");
                    }

                    if (!TryString(item, "sha256", out var sha) || !IsSha256Hex(sha))
                    {
                        return ManifestParseResult.Fail("asset-hash");
                    }

                    if (!item.TryGetProperty("size", out var sizeElement)
                        || sizeElement.ValueKind != JsonValueKind.Number
                        || !sizeElement.TryGetInt64(out var size)
                        || size < 0
                        || size > ArtifactIntegrity.MaxBytes)
                    {
                        return ManifestParseResult.Fail("asset-size");
                    }

                    if (!assetNames.Add(name))
                    {
                        return ManifestParseResult.Fail("asset-mismatch");
                    }

                    assets.Add(new ManifestAsset(name, kind, sha.ToLowerInvariant(), size));
                }
            }

            string? whatsNewSha = null;
            if (root.TryGetProperty("whatsnew_sha256", out var whatsNewElement)
                && whatsNewElement.ValueKind != JsonValueKind.Null)
            {
                if (whatsNewElement.ValueKind != JsonValueKind.String
                    || !IsSha256Hex(whatsNewElement.GetString() ?? ""))
                {
                    return ManifestParseResult.Fail("whatsnew-hash");
                }

                whatsNewSha = (whatsNewElement.GetString() ?? "").ToLowerInvariant();
            }

            string? keyId = null;
            if (root.TryGetProperty("key_id", out var keyElement) && keyElement.ValueKind != JsonValueKind.Null)
            {
                if (keyElement.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(keyElement.GetString()))
                {
                    return ManifestParseResult.Fail("key-id");
                }

                keyId = keyElement.GetString();
            }

            var revoked = new List<AppVersion>();
            if (root.TryGetProperty("revoked", out var revokedElement) && revokedElement.ValueKind != JsonValueKind.Null)
            {
                if (revokedElement.ValueKind != JsonValueKind.Array)
                {
                    return ManifestParseResult.Fail("revoked");
                }

                foreach (var item in revokedElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String || !AppVersion.TryParse(item.GetString(), out var revokedVersion))
                    {
                        return ManifestParseResult.Fail("revoked");
                    }

                    revoked.Add(revokedVersion);
                }
            }

            return ManifestParseResult.Success(new UpdateManifest
            {
                Schema = schema,
                App = app,
                Channel = channel,
                Version = version,
                MinVersion = minimum,
                Published = published,
                Expires = expires,
                Capabilities = capabilities,
                LibrarySha = librarySha,
                Assets = assets,
                WhatsNewSha256 = whatsNewSha,
                KeyId = keyId,
                Revoked = revoked,
            });
        }
    }

    internal static bool IsSha256Hex(string text)
    {
        if (text.Length != 64)
        {
            return false;
        }

        foreach (var character in text)
        {
            if (character is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F'))
            {
                continue;
            }

            return false;
        }

        return true;
    }

    private static bool TryString(JsonElement element, string name, out string value)
    {
        value = "";
        if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = property.GetString() ?? "";
        return true;
    }
}

public sealed class ManifestParseResult
{
    private ManifestParseResult(UpdateManifest? manifest, string? reason)
    {
        Manifest = manifest;
        Reason = reason;
    }

    public bool Ok => Manifest is not null;

    public UpdateManifest? Manifest { get; }

    public string? Reason { get; }

    public static ManifestParseResult Success(UpdateManifest manifest) => new(manifest, null);

    public static ManifestParseResult Fail(string reason) => new(null, reason);
}
