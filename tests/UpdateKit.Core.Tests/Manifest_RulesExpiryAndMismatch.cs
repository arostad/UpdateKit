using System.Security.Cryptography;
using System.Text;

namespace UpdateKit.Tests;

public class Manifest_RulesExpiryAndMismatch
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly AppVersion Running = AppVersion.Parse("1.0.0");

    private const string Sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void ManifestAbsent_UsesVersionTextLine2()
    {
        var result = Evaluate("2.0.0\nmin=1.5.0 whatsnew=1", manifest: null, sig: null, state: new UpdateState());
        Assert.Equal(EvaluationStatus.Offer, result.Status);
        Assert.Equal(AppVersion.Parse("2.0.0"), result.Version);
        Assert.True(result.Mandatory);
        Assert.True(result.HasWhatsNew);
        Assert.False(result.UsePermanentTag);
        Assert.Equal(new UpdateState(), result.NextState);
    }

    [Fact]
    public void AgreedManifest_OffersAndRecordsHighestAndCapabilities()
    {
        var bytes = Manifest(version: "2.0.0", min: "1.5.0");
        var result = Evaluate("2.0.0\nwhatsnew=1 min=9.0.0", bytes, sig: null, new UpdateState());
        Assert.Equal(EvaluationStatus.Offer, result.Status);
        Assert.Equal(AppVersion.Parse("2.0.0"), result.Version);
        Assert.True(result.HasWhatsNew);
        Assert.True(result.Mandatory);
        Assert.False(result.SignedManifestAccepted());
        Assert.Equal(AppVersion.Parse("2.0.0"), result.NextState.HighestAcceptedManifestVersion);
    }

    [Fact]
    public void ManifestWithoutWhatsNew_IgnoresLine2Flag()
    {
        var bytes = Manifest(version: "2.0.0", capabilities: "[]");
        var result = Evaluate("2.0.0\nwhatsnew=1", bytes, null, new UpdateState());
        Assert.Equal(EvaluationStatus.Offer, result.Status);
        Assert.False(result.HasWhatsNew);
    }

    [Fact]
    public void DifferingFloors_UseTheLowerMinimum()
    {
        var bytes = Manifest(version: "4.0.0", min: "2.0.0");
        var result = Evaluate("4.0.0\nmin=1.0.0", bytes, null, new UpdateState(), running: AppVersion.Parse("1.5.0"));
        Assert.Equal(EvaluationStatus.Offer, result.Status);
        Assert.False(result.Mandatory);

        var onlyManifest = Evaluate("4.0.0\n", bytes, null, new UpdateState(), running: AppVersion.Parse("1.5.0"));
        Assert.True(onlyManifest.Mandatory);
    }

    [Fact]
    public void EqualVersion_IsNoUpdate_AndStillAcceptsTheManifest()
    {
        var bytes = Manifest(version: "1.0.0", min: null);
        var result = Evaluate("1.0.0", bytes, null, new UpdateState());
        Assert.Equal(EvaluationStatus.NoUpdate, result.Status);
        Assert.Null(result.Version);
        Assert.Equal(AppVersion.Parse("1.0.0"), result.NextState.HighestAcceptedManifestVersion);
    }

    [Fact]
    public void Disagreement_TakesTheLowerVersion_AndPermanentTagWhenRollingDoesNotMatch()
    {
        var bytes = Manifest(version: "3.0.0", min: "1.2.0");
        var lowerText = Evaluate("2.0.0b\nmin=0.5.0 whatsnew=1", bytes, null, new UpdateState());
        Assert.Equal(EvaluationStatus.Offer, lowerText.Status);
        Assert.Equal(AppVersion.Parse("2.0.0b"), lowerText.Version);
        Assert.True(lowerText.UsePermanentTag);
        Assert.Equal("v2.0.0b", lowerText.PermanentTag);
        Assert.True(lowerText.HasWhatsNew);
        Assert.False(lowerText.Mandatory);
        Assert.False(lowerText.NextState.SignedManifestAccepted);
        Assert.Equal(AppVersion.Parse("3.0.0"), lowerText.NextState.HighestAcceptedManifestVersion);

        var lowerManifest = Evaluate("4.0.0\nmin=1.0.0", bytes, null, new UpdateState());
        Assert.Equal(AppVersion.Parse("3.0.0"), lowerManifest.Version);
        Assert.False(lowerManifest.UsePermanentTag);
        Assert.False(lowerManifest.NextState.SignedManifestAccepted);
        Assert.Equal(AppVersion.Parse("3.0.0"), lowerManifest.NextState.HighestAcceptedManifestVersion);
    }

    [Fact]
    public void DisagreementDoesNotOfferAVersionThatIsNotNewer()
    {
        var bytes = Manifest(version: "1.0.0", min: null);
        var result = Evaluate("9.0.0", bytes, null, new UpdateState(), running: AppVersion.Parse("2.0.0"));
        Assert.Equal(EvaluationStatus.NoUpdate, result.Status);
        Assert.Null(result.Version);
        Assert.Equal(AppVersion.Parse("1.0.0"), result.NextState.HighestAcceptedManifestVersion);
    }

    [Fact]
    public void ExpiredManifest_FallsBackToVersionText_WhenSignaturePolicyPasses()
    {
        var bytes = Manifest(version: "9.0.0", min: "1.0.0", capabilities: "[]", expires: "2026-01-01T00:00:00Z");
        var result = Evaluate("3.0.0\nwhatsnew=1 min=2.0.0", bytes, null, new UpdateState());
        Assert.Equal(EvaluationStatus.Offer, result.Status);
        Assert.Equal(AppVersion.Parse("3.0.0"), result.Version);
        Assert.True(result.HasWhatsNew);
        Assert.True(result.Mandatory);
        Assert.False(result.UsePermanentTag);
        Assert.False(result.NextState.SignedManifestAccepted);
        Assert.Equal(AppVersion.Parse("9.0.0"), result.NextState.HighestAcceptedManifestVersion);
    }

    [Fact]
    public void ExpiredManifest_StillRejectsRevokedReplayAndBadSignature()
    {
        var expired = Manifest(version: "2.0.0", expires: "2026-01-01T00:00:00Z", revoked: "[\"2.0.0\"]");
        var revoked = Evaluate("3.0.0\nwhatsnew=1", expired, null, new UpdateState());
        Assert.Equal(EvaluationStatus.Failed, revoked.Status);
        Assert.Equal("revoked", revoked.Reason);

        var replay = Evaluate(
            "3.0.0",
            Manifest(version: "2.0.0", expires: "2026-01-01T00:00:00Z"),
            null,
            new UpdateState { HighestAcceptedManifestVersion = AppVersion.Parse("2.1.0") });
        Assert.Equal(EvaluationStatus.Failed, replay.Status);
        Assert.Equal("replay", replay.Reason);

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var signedBytes = Manifest(version: "2.0.0", expires: "2026-01-01T00:00:00Z", keyId: "k1");
        var signature = Sign(signedBytes, key);
        signature[^2] ^= 0x01;
        using var publication = ECDsa.Create(key.ExportParameters(false));
        var bad = Evaluate("3.0.0\nwhatsnew=1", signedBytes, signature, new UpdateState(), keys: Ring("k1", publication));
        Assert.Equal(EvaluationStatus.Failed, bad.Status);
        Assert.Equal("signature", bad.Reason);
        Assert.Null(bad.Version);
    }

    [Fact]
    public void ExpiredAcceptedManifest_RecordsHighestAndSignature()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var publication = ECDsa.Create(key.ExportParameters(false));
        var ring = Ring("k1", publication);
        var stored = new UpdateState { HighestAcceptedManifestVersion = AppVersion.Parse("2.0.0") };
        var bytes = Manifest(version: "4.0.0", expires: "2026-01-01T00:00:00Z", keyId: "k1");
        var signed = Evaluate("3.0.0\nwhatsnew=1", bytes, Sign(bytes, key), stored, keys: ring);
        Assert.Equal(EvaluationStatus.Offer, signed.Status);
        Assert.Equal(AppVersion.Parse("3.0.0"), signed.Version);
        Assert.Equal(AppVersion.Parse("4.0.0"), signed.NextState.HighestAcceptedManifestVersion);
        Assert.True(signed.NextState.SignedManifestAccepted);

        var quietBytes = Manifest(version: "2.0.0", expires: "2026-01-01T00:00:00Z", keyId: "k1");
        var quiet = Evaluate("1.0.0", quietBytes, Sign(quietBytes, key), new UpdateState(), keys: ring);
        Assert.Equal(EvaluationStatus.NoUpdate, quiet.Status);
        Assert.Equal(AppVersion.Parse("2.0.0"), quiet.NextState.HighestAcceptedManifestVersion);
        Assert.True(quiet.NextState.SignedManifestAccepted);

        var tied = Evaluate(
            "3.0.0",
            Manifest(version: "4.0.0", expires: "2026-01-01T00:00:00Z"),
            null,
            new UpdateState { HighestAcceptedManifestVersion = AppVersion.Parse("4.0.0b") });
        Assert.Equal(EvaluationStatus.Offer, tied.Status);
        Assert.Equal(AppVersion.Parse("4.0.0b"), tied.NextState.HighestAcceptedManifestVersion);
        Assert.False(tied.NextState.SignedManifestAccepted);

        var rejected = Evaluate(
            "3.0.0",
            Manifest(version: "4.0.0", expires: "2026-01-01T00:00:00Z", revoked: "[\"3.0.0\"]"),
            null,
            stored);
        Assert.Equal(EvaluationStatus.Failed, rejected.Status);
        Assert.Equal("revoked", rejected.Reason);
        Assert.Equal(stored, rejected.NextState);

        var replayBytes = Manifest(version: "3.5.0", keyId: "k1");
        var replay = Evaluate("3.0.0", replayBytes, Sign(replayBytes, key), signed.NextState, keys: ring);
        Assert.Equal("replay", replay.Reason);
        Assert.Equal(signed.NextState, replay.NextState);

        var unsignedLater = Evaluate("5.0.0", Manifest(version: "5.0.0"), null, signed.NextState, keys: ring);
        Assert.Equal(EvaluationStatus.Failed, unsignedLater.Status);
        Assert.Equal("signature", unsignedLater.Reason);
        Assert.Equal(signed.NextState, unsignedLater.NextState);
    }

    [Fact]
    public void Disagreement_RecordsManifestVersionEvenWhenOfferingTheLowerOne()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var publication = ECDsa.Create(key.ExportParameters(false));
        var ring = Ring("k1", publication);
        var stored = new UpdateState { HighestAcceptedManifestVersion = AppVersion.Parse("2.0.0") };
        var bytes = Manifest(version: "5.0.0", keyId: "k1");
        var result = Evaluate("3.0.0\nwhatsnew=1", bytes, Sign(bytes, key), stored, keys: ring);
        Assert.Equal(EvaluationStatus.Offer, result.Status);
        Assert.Equal(AppVersion.Parse("3.0.0"), result.Version);
        Assert.True(result.UsePermanentTag);
        Assert.Equal("v3.0.0", result.PermanentTag);
        Assert.Equal(AppVersion.Parse("5.0.0"), result.NextState.HighestAcceptedManifestVersion);
        Assert.True(result.NextState.SignedManifestAccepted);

        var kept = Evaluate(
            "9.0.0",
            Manifest(version: "4.0.0"),
            null,
            new UpdateState { HighestAcceptedManifestVersion = AppVersion.Parse("4.0.0b") });
        Assert.Equal(AppVersion.Parse("4.0.0"), kept.Version);
        Assert.False(kept.UsePermanentTag);
        Assert.Equal(AppVersion.Parse("4.0.0b"), kept.NextState.HighestAcceptedManifestVersion);
        Assert.False(kept.NextState.SignedManifestAccepted);

        var revokedOffer = Evaluate("3.0.0", Manifest(version: "5.0.0", revoked: "[\"3.0.0\"]"), null, stored);
        Assert.Equal(EvaluationStatus.Failed, revokedOffer.Status);
        Assert.Equal("revoked", revokedOffer.Reason);
        Assert.Equal(stored, revokedOffer.NextState);

        var replayBytes = Manifest(version: "4.9.0", keyId: "k1");
        var replay = Evaluate("6.0.0", replayBytes, Sign(replayBytes, key), result.NextState, keys: ring);
        Assert.Equal(result.NextState, replay.NextState);

        var unsignedLater = Evaluate("6.0.0", Manifest(version: "6.0.0"), null, result.NextState, keys: ring);
        Assert.Equal("signature", unsignedLater.Reason);
        Assert.Equal(result.NextState, unsignedLater.NextState);
    }

    [Theory]
    [InlineData(2, "schema")]
    [InlineData(0, "schema")]
    public void UnknownSchema_IsRejectedWithoutFallback(int schema, string reason)
    {
        var result = Evaluate("9.0.0\nwhatsnew=1", Manifest(schema: schema), null, new UpdateState());
        Assert.Equal(EvaluationStatus.Failed, result.Status);
        Assert.Equal(reason, result.Reason);
        Assert.Null(result.Version);
        Assert.Equal(new UpdateState(), result.NextState);
    }

    [Fact]
    public void WrongChannelAndWrongApp_AreRejected()
    {
        var channel = Evaluate("9.0.0", Manifest(channel: "beta"), null, new UpdateState());
        Assert.Equal(EvaluationStatus.Failed, channel.Status);
        Assert.Equal("channel", channel.Reason);

        var app = Evaluate("9.0.0", Manifest(app: "OtherApp"), null, new UpdateState());
        Assert.Equal("app", app.Reason);
        Assert.Equal(EvaluationStatus.Failed, app.Status);
    }

    [Fact]
    public void HashOrSizeMismatch_AndDuplicateAssets_AreRejected()
    {
        var badHash = Evaluate("9.0.0", Manifest(assets: Asset("abcd", 100)), null, new UpdateState());
        Assert.Equal(EvaluationStatus.Failed, badHash.Status);
        Assert.Equal("asset-hash", badHash.Reason);

        var badSize = Evaluate("9.0.0", Manifest(assets: Asset(Sha, -1)), null, new UpdateState());
        Assert.Equal("asset-size", badSize.Reason);

        var tooBig = ArtifactIntegrity.MaxBytes + 1;
        var oversize = Evaluate("9.0.0", Manifest(assets: Asset(Sha, tooBig)), null, new UpdateState());
        Assert.Equal("asset-size", oversize.Reason);

        var duplicate = "[" + AssetObject(Sha, 10) + "," + AssetObject(new string('b', 64), 11) + "]";
        var mismatch = Evaluate("9.0.0", Manifest(assets: duplicate), null, new UpdateState());
        Assert.Equal("asset-mismatch", mismatch.Reason);
        Assert.Null(mismatch.Version);
    }

    [Fact]
    public void RevokedAndReplayedManifest_AreRejected()
    {
        var revoked = Evaluate("2.0.0", Manifest(version: "2.0.0", revoked: "[\"2.0.0\"]"), null, new UpdateState());
        Assert.Equal(EvaluationStatus.Failed, revoked.Status);
        Assert.Equal("revoked", revoked.Reason);

        var state = new UpdateState { HighestAcceptedManifestVersion = AppVersion.Parse("3.0.0") };
        var replay = Evaluate("2.5.0", Manifest(version: "2.5.0"), null, state);
        Assert.Equal(EvaluationStatus.Failed, replay.Status);
        Assert.Equal("replay", replay.Reason);
        Assert.Equal(state, replay.NextState);
    }

    [Fact]
    public void Signature_VerifiesEs256_AndSignedOnceRequiresLaterSignatures()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var next = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var publication = ECDsa.Create(key.ExportParameters(false));
        using var nextPublication = ECDsa.Create(next.ExportParameters(false));
        var ring = new ManifestKeyRing(
        [
            new ManifestPublicKey("current", publication),
            new ManifestPublicKey("next", nextPublication),
        ]);

        var bytes = Manifest(version: "2.0.0", keyId: "next");
        var signature = Sign(bytes, next);
        var broken = WithNewlines(signature);
        var signed = Evaluate("2.0.0", bytes, broken, new UpdateState(), keys: ring);
        Assert.Equal(EvaluationStatus.Offer, signed.Status);
        Assert.True(signed.NextState.SignedManifestAccepted);
        Assert.Equal(AppVersion.Parse("2.0.0"), signed.NextState.HighestAcceptedManifestVersion);

        var flipped = (byte[])signature.Clone();
        flipped[^1] ^= 0x20;
        var bad = Evaluate("2.0.0", bytes, flipped, new UpdateState(), keys: ring);
        Assert.Equal(EvaluationStatus.Failed, bad.Status);
        Assert.Equal("signature", bad.Reason);
        Assert.False(bad.NextState.SignedManifestAccepted);

        var unknown = Evaluate("2.0.0", Manifest(version: "2.0.0", keyId: "missing"), signature, new UpdateState(), keys: ring);
        Assert.Equal("unknown-key", unknown.Reason);

        var noEmbeddedKeys = Evaluate("2.0.0", bytes, signature, new UpdateState());
        Assert.Equal(EvaluationStatus.Failed, noEmbeddedKeys.Status);
        Assert.Equal("unknown-key", noEmbeddedKeys.Reason);

        var required = Evaluate("2.0.0", Manifest(version: "2.1.0"), sig: null, signed.NextState, keys: ring);
        Assert.Equal(EvaluationStatus.Failed, required.Status);
        Assert.Equal("signature", required.Reason);

        var laterBytes = Manifest(version: "2.1.0", keyId: "current");
        var later = Evaluate("2.1.0", laterBytes, Sign(laterBytes, key), signed.NextState, keys: ring);
        Assert.Equal(EvaluationStatus.Offer, later.Status);
        Assert.True(later.NextState.SignedManifestAccepted);
        Assert.Equal(AppVersion.Parse("2.1.0"), later.NextState.HighestAcceptedManifestVersion);
    }

    [Fact]
    public void MissingSignature_IsAcceptedUntilASignedManifestWasAccepted()
    {
        var open = Evaluate("2.0.0", Manifest(version: "2.0.0"), null, new UpdateState());
        Assert.Equal(EvaluationStatus.Offer, open.Status);
        Assert.False(open.NextState.SignedManifestAccepted);

        var closed = Evaluate(
            "2.0.0",
            Manifest(version: "2.0.0"),
            null,
            new UpdateState { SignedManifestAccepted = true });
        Assert.Equal(EvaluationStatus.Failed, closed.Status);
        Assert.Equal("signature", closed.Reason);
    }

    [Fact]
    public void InvalidManifest_DoesNotFallBack_AndOversizedBytesFail()
    {
        var garbage = Evaluate("9.0.0\nwhatsnew=1", "{not json"u8.ToArray(), null, new UpdateState());
        Assert.Equal(EvaluationStatus.Failed, garbage.Status);
        Assert.Equal("manifest-json", garbage.Reason);
        Assert.Null(garbage.Version);

        var huge = new byte[(256 * 1024) + 1];
        var over = Evaluate("9.0.0", huge, null, new UpdateState());
        Assert.Equal("manifest-size", over.Reason);
    }

    [Fact]
    public void ManifestWithoutExpires_IsRejectedAsInvalid()
    {
        var omitted = UpdateManifest.Parse(Manifest(expires: null));
        Assert.False(omitted.Ok);
        Assert.Null(omitted.Manifest);
        Assert.Equal("expires", omitted.Reason);

        var json = Encoding.UTF8.GetString(Manifest());
        var nulled = UpdateManifest.Parse(Encoding.UTF8.GetBytes(
            json.Replace("\"expires\":\"2027-01-01T00:00:00Z\"", "\"expires\":null", StringComparison.Ordinal)));
        Assert.False(nulled.Ok);
        Assert.Equal("expires", nulled.Reason);

        var result = Evaluate("9.0.0\nwhatsnew=1", Manifest(expires: null), null, new UpdateState());
        Assert.Equal(EvaluationStatus.Failed, result.Status);
        Assert.Equal("expires", result.Reason);
        Assert.Null(result.Version);
        Assert.Equal(new UpdateState(), result.NextState);
    }

    private static EvaluationResult Evaluate(
        string versionTxt,
        byte[]? manifest,
        byte[]? sig,
        UpdateState state,
        ManifestKeyRing? keys = null,
        AppVersion? running = null) =>
        UpdateEvaluator.Evaluate(
            running ?? Running,
            versionTxt,
            manifest,
            sig,
            state,
            Now,
            "BatchMuxer",
            UpdateChannel.Stable,
            keys);

    private static ManifestKeyRing Ring(string keyId, ECDsa key) =>
        new([new ManifestPublicKey(keyId, key)]);

    private static byte[] Sign(byte[] manifest, ECDsa key)
    {
        var raw = key.SignData(
            manifest,
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        Assert.Equal(64, raw.Length);
        return Encoding.ASCII.GetBytes(Convert.ToBase64String(raw));
    }

    private static byte[] WithNewlines(byte[] signature)
    {
        var text = Encoding.ASCII.GetString(signature);
        return Encoding.ASCII.GetBytes(text[..20] + "\n" + text[20..] + "\n");
    }

    private static byte[] Manifest(
        string version = "2.0.0",
        string app = "BatchMuxer",
        string channel = "stable",
        string? min = "1.0.0",
        string? expires = "2027-01-01T00:00:00Z",
        string capabilities = "[\"whatsnew\"]",
        string revoked = "[]",
        string assets = "[]",
        string? keyId = null,
        int schema = 1)
    {
        var json = new StringBuilder();
        json.Append("{\"schema\":").Append(schema);
        json.Append(",\"app\":\"").Append(app).Append('"');
        json.Append(",\"channel\":\"").Append(channel).Append('"');
        json.Append(",\"version\":\"").Append(version).Append('"');
        if (min is not null)
        {
            json.Append(",\"min_version\":\"").Append(min).Append('"');
        }

        json.Append(",\"published\":\"2026-01-01T00:00:00Z\"");
        if (expires is not null)
        {
            json.Append(",\"expires\":\"").Append(expires).Append('"');
        }

        json.Append(",\"capabilities\":").Append(capabilities);
        json.Append(",\"library_sha\":\"abc123\",\"assets\":").Append(assets);
        json.Append(",\"revoked\":").Append(revoked);
        if (keyId is not null)
        {
            json.Append(",\"key_id\":\"").Append(keyId).Append('"');
        }

        json.Append(",\"ignored\":{\"ok\":true}}");
        return Encoding.UTF8.GetBytes(json.ToString());
    }

    private static string Asset(string sha, long size) => "[" + AssetObject(sha, size) + "]";

    private static string AssetObject(string sha, long size) =>
        "{\"name\":\"BatchMuxer-Installer-v2.0.0.exe\",\"kind\":\"installer\",\"sha256\":\""
        + sha + "\",\"size\":" + size.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";
}

file static class EvaluationResultExtensions
{
    public static bool SignedManifestAccepted(this EvaluationResult result) => result.NextState.SignedManifestAccepted;
}
