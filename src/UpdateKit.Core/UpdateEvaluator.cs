namespace UpdateKit;

public enum EvaluationStatus
{
    NoUpdate,
    Offer,
    Failed,
}

public sealed record EvaluationResult
{
    public required EvaluationStatus Status { get; init; }

    public AppVersion? Version { get; init; }

    public bool Mandatory { get; init; }

    public bool HasWhatsNew { get; init; }

    public bool UsePermanentTag { get; init; }

    public string? PermanentTag { get; init; }

    public required UpdateState NextState { get; init; }

    public string? Reason { get; init; }
}

public static class UpdateEvaluator
{
    public static EvaluationResult Evaluate(
        AppVersion running,
        string? versionTxt,
        byte[]? manifestBytes,
        byte[]? sig,
        UpdateState state,
        DateTimeOffset now,
        string app,
        UpdateChannel channel,
        ManifestKeyRing? keys = null)
    {
        state ??= new UpdateState();
        keys ??= ManifestKeyRing.None;

        if (!VersionText.TryParse(versionTxt, out var versionText) || versionText is null)
        {
            return Fail(state, "version-text");
        }

        if (manifestBytes is null)
        {
            return FromVersionText(running, versionText, state);
        }

        if (manifestBytes.Length > UpdateManifest.MaxBytes)
        {
            return Fail(state, "manifest-size");
        }

        var parsed = UpdateManifest.Parse(manifestBytes);
        if (!parsed.Ok || parsed.Manifest is null)
        {
            return Fail(state, parsed.Reason ?? "manifest");
        }

        var manifest = parsed.Manifest;
        if (!string.Equals(manifest.App, app, StringComparison.Ordinal))
        {
            return Fail(state, "app");
        }

        if (manifest.Channel != channel)
        {
            return Fail(state, "channel");
        }

        var signature = ManifestSignature.Verify(manifestBytes, sig, manifest.KeyId, keys);
        if (signature == ManifestSignature.Status.Missing && state.SignedManifestAccepted)
        {
            return Fail(state, "signature");
        }

        if (signature == ManifestSignature.Status.UnknownKey)
        {
            return Fail(state, "unknown-key");
        }

        if (signature == ManifestSignature.Status.Invalid)
        {
            return Fail(state, "signature");
        }

        if (ContainsRelease(manifest.Revoked, manifest.Version))
        {
            return Fail(state, "revoked");
        }

        if (state.HighestAcceptedManifestVersion is AppVersion highest && manifest.Version < highest)
        {
            return Fail(state, "replay");
        }

        var signatureValid = signature == ManifestSignature.Status.Valid;
        var expired = now > manifest.Expires;
        if (expired)
        {
            // Signature, revocation, and replay already ran. The offer comes from version.txt.
            // The expired manifest itself was accepted, so its version and signature ratchet are stored.
            if (ContainsRelease(manifest.Revoked, versionText.Version))
            {
                return Fail(state, "revoked");
            }

            return FromVersionText(running, versionText, AcceptManifest(state, manifest.Version, signatureValid));
        }

        return Decide(running, versionText, manifest, state, signatureValid);
    }

    private static EvaluationResult Decide(
        AppVersion running,
        VersionText versionText,
        UpdateManifest manifest,
        UpdateState state,
        bool signatureValid)
    {
        var agreed = SameRelease(manifest.Version, versionText.Version);
        AppVersion chosen;
        var permanent = false;
        if (agreed || manifest.Version < versionText.Version)
        {
            chosen = manifest.Version;
        }
        else if (manifest.Version > versionText.Version)
        {
            chosen = versionText.Version;
            permanent = true;
        }
        else
        {
            // Same three numbers, different beta flag. Rolling assets match the manifest.
            chosen = manifest.Version;
        }

        if (ContainsRelease(manifest.Revoked, chosen))
        {
            return Fail(state, "revoked");
        }

        var floor = LowerFloor(manifest.MinVersion, versionText.Minimum);
        var offer = chosen.IsNewerThan(running);
        // Agreed or not, the manifest was accepted. Record its own version, which may be higher than the offer.
        var next = AcceptManifest(state, manifest.Version, signatureValid);

        return new EvaluationResult
        {
            Status = offer ? EvaluationStatus.Offer : EvaluationStatus.NoUpdate,
            Version = offer ? chosen : null,
            Mandatory = offer && floor is AppVersion minimum && running < minimum,
            HasWhatsNew = manifest.Capabilities.Contains("whatsnew", StringComparer.Ordinal),
            UsePermanentTag = offer && permanent,
            PermanentTag = offer && permanent ? chosen.PermanentTag : null,
            NextState = next,
        };
    }

    private static UpdateState AcceptManifest(UpdateState state, AppVersion manifestVersion, bool signatureValid)
    {
        var highest = manifestVersion;
        if (state.HighestAcceptedManifestVersion is AppVersion stored && stored >= manifestVersion)
        {
            highest = stored;
        }

        return state with
        {
            HighestAcceptedManifestVersion = highest,
            SignedManifestAccepted = state.SignedManifestAccepted || signatureValid,
        };
    }

    private static EvaluationResult FromVersionText(AppVersion running, VersionText versionText, UpdateState state)
    {
        var offer = versionText.Version.IsNewerThan(running);
        return new EvaluationResult
        {
            Status = offer ? EvaluationStatus.Offer : EvaluationStatus.NoUpdate,
            Version = offer ? versionText.Version : null,
            Mandatory = offer && versionText.Minimum is AppVersion minimum && running < minimum,
            HasWhatsNew = versionText.WhatsNew,
            NextState = state,
        };
    }

    private static AppVersion? LowerFloor(AppVersion? manifestMinimum, AppVersion? lineMinimum)
    {
        if (manifestMinimum is AppVersion manifest && lineMinimum is AppVersion line)
        {
            return manifest <= line ? manifest : line;
        }

        return manifestMinimum;
    }

    private static bool ContainsRelease(IReadOnlyList<AppVersion> versions, AppVersion candidate)
    {
        foreach (var version in versions)
        {
            if (SameRelease(version, candidate))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SameRelease(AppVersion left, AppVersion right) =>
        left.Major == right.Major
        && left.Minor == right.Minor
        && left.Patch == right.Patch
        && left.Beta == right.Beta;

    private static EvaluationResult Fail(UpdateState state, string reason) => new()
    {
        Status = EvaluationStatus.Failed,
        NextState = state,
        Reason = reason,
    };
}
