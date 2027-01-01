using System.Security.Cryptography;
using System.Text;

namespace UpdateKit;

public enum WhatsNewFetchStatus
{
    Ok,
    HideLink,
    InlineError,
}

public sealed record WhatsNewContent(string Text, string FullReleaseNotesUrl);

public sealed record WhatsNewFetchResult(WhatsNewFetchStatus Status, WhatsNewContent? Content, string? Message)
{
    public static WhatsNewFetchResult Ok(WhatsNewContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return new WhatsNewFetchResult(WhatsNewFetchStatus.Ok, content, null);
    }

    public static WhatsNewFetchResult HideLink() =>
        new(WhatsNewFetchStatus.HideLink, null, null);

    public static WhatsNewFetchResult InlineError(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return new WhatsNewFetchResult(WhatsNewFetchStatus.InlineError, null, message);
    }
}

/// <summary>
/// Reads and checks whatsnew.txt. Nothing here contacts the network.
/// Over 16 KB, invalid UTF-8, a hash mismatch, or a wrong first-line version hides the link.
/// </summary>
public static class WhatsNewParser
{
    public const int MaxBytes = 16 * 1024;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static WhatsNewFetchResult Parse(
        byte[] body,
        AppVersion offeredVersion,
        string? gitHubRepo,
        string? expectedSha256)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (body.Length > MaxBytes)
        {
            return WhatsNewFetchResult.HideLink();
        }

        return ParseAccepted(body, offeredVersion, gitHubRepo, expectedSha256);
    }

    /// <summary>
    /// Reads at most 16 KB + 1 byte. Returns false when the stream is longer than 16 KB
    /// and does not read past that extra byte.
    /// </summary>
    public static bool TryReadLimited(Stream stream, out byte[] body)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var cap = MaxBytes + 1;
        var buffer = new byte[cap];
        var total = 0;
        while (total < cap)
        {
            var read = stream.Read(buffer, total, cap - total);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        if (total > MaxBytes)
        {
            body = [];
            return false;
        }

        body = buffer.AsSpan(0, total).ToArray();
        return true;
    }

    private static WhatsNewFetchResult ParseAccepted(
        byte[] body,
        AppVersion offeredVersion,
        string? gitHubRepo,
        string? expectedSha256)
    {
        if (!HashMatches(body, expectedSha256))
        {
            return WhatsNewFetchResult.HideLink();
        }

        string text;
        try
        {
            text = Utf8.GetString(body);
        }
        catch (Exception exception) when (exception is DecoderFallbackException or ArgumentException)
        {
            return WhatsNewFetchResult.HideLink();
        }

        var lineEnd = text.IndexOf('\n');
        var firstLine = lineEnd >= 0 ? text[..lineEnd] : text;
        if (!AppVersion.TryParse(firstLine, out var parsed) || !SameRelease(parsed, offeredVersion))
        {
            return WhatsNewFetchResult.HideLink();
        }

        if (!ReleaseNames.IsValidRepo(gitHubRepo))
        {
            return WhatsNewFetchResult.HideLink();
        }

        var url = "https://github.com/" + gitHubRepo + "/releases/tag/" + parsed.PermanentTag;
        return WhatsNewFetchResult.Ok(new WhatsNewContent(Sanitize(text), url));
    }

    private static bool HashMatches(byte[] body, string? expectedSha256)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256))
        {
            return true;
        }

        var expected = expectedSha256.Trim();
        if (!UpdateManifest.IsSha256Hex(expected))
        {
            return false;
        }

        var actual = Convert.ToHexStringLower(SHA256.HashData(body));
        return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
    }

    private static string Sanitize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (!IsRemoved(character))
            {
                builder.Append(character);
            }
        }

        return builder.ToString();
    }

    private static bool IsRemoved(char character)
    {
        if (character is '\n' or '\t')
        {
            return false;
        }

        if (character <= '\u001F' || character is >= '\u007F' and <= '\u009F')
        {
            return true;
        }

        if (character is >= '\u202A' and <= '\u202E' || character is >= '\u2066' and <= '\u2069')
        {
            return true;
        }

        return character is '\u200B' or '\u200C' or '\u200D' or '\u2060' or '\uFEFF';
    }

    private static bool SameRelease(AppVersion left, AppVersion right) =>
        left.Major == right.Major
        && left.Minor == right.Minor
        && left.Patch == right.Patch
        && left.Beta == right.Beta;
}

/// <summary>
/// Downloads whatsnew.txt when the user clicks What's new. A background check never calls this.
/// </summary>
public static class WhatsNewFetcher
{
    public static async Task<WhatsNewFetchResult> FetchAsync(
        IUpdateSource source,
        AppVersion offeredVersion,
        string? gitHubRepo,
        string? expectedSha256,
        string unavailableMessage,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(unavailableMessage);

        SourceResponse response;
        try
        {
            response = await source.GetWhatsNewAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidDataException)
        {
            // The source stops at 16 KB + 1 byte and rejects anything larger.
            return WhatsNewFetchResult.HideLink();
        }
        catch
        {
            return WhatsNewFetchResult.InlineError(unavailableMessage);
        }

        if (response.StatusCode == 404)
        {
            return WhatsNewFetchResult.HideLink();
        }

        if (response.StatusCode is < 200 or >= 300)
        {
            return WhatsNewFetchResult.InlineError(unavailableMessage);
        }

        if (response.Body.Length > WhatsNewParser.MaxBytes)
        {
            return WhatsNewFetchResult.HideLink();
        }

        return WhatsNewParser.Parse(response.Body, offeredVersion, gitHubRepo, expectedSha256);
    }
}
