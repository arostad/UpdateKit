using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace UpdateKit.Tests;

public class WhatsNew_SanitizesAndLinks
{
    private static readonly AppVersion Offered = AppVersion.Parse("2.0.0");

    [Fact]
    public void StripsControlsBidiAndZeroWidth_KeepsNewlineTabAndText()
    {
        var raw = string.Concat(
            "2.0.0\n",
            "A", "\u0000", "B", "\u0001", "\t", "C", "\n",
            "D", "\u007F", "E", "\u0080", "F", "\u009F", "G",
            "\u202A", "\u202B", "\u202C", "\u202D", "\u202E",
            "H",
            "\u2066", "\u2067", "\u2068", "\u2069",
            "I",
            "\u200B", "\u200C", "\u200D", "\u2060", "\uFEFF",
            "J é",
            "\U0001F600");
        var result = WhatsNewParser.Parse(Encoding.UTF8.GetBytes(raw), Offered, "arostad/BatchMuxer", null);
        var content = AssertOk(result);
        Assert.Equal("2.0.0\nAB\tC\nDEFGHIJ é\U0001F600", content.Text);
        Assert.Equal("https://github.com/arostad/BatchMuxer/releases/tag/v2.0.0", content.FullReleaseNotesUrl);
        Assert.DoesNotContain('\r', content.Text);
    }

    [Fact]
    public void AcceptsBomWhitespaceAndOptionalV_AndStripsCarriageReturn()
    {
        var bom = WhatsNewParser.Parse(Encoding.UTF8.GetBytes("\uFEFFv2.0.0\nHi"), Offered, "arostad/BatchMuxer", null);
        Assert.Equal("v2.0.0\nHi", AssertOk(bom).Text);
        Assert.DoesNotContain('\uFEFF', AssertOk(bom).Text);

        var spaced = WhatsNewParser.Parse(Encoding.UTF8.GetBytes("  V2.0.0  \nHi"), Offered, "arostad/BatchMuxer", null);
        Assert.Equal("  V2.0.0  \nHi", AssertOk(spaced).Text);

        var crlf = WhatsNewParser.Parse(Encoding.UTF8.GetBytes("2.0.0\r\nHi\r\n"), Offered, "arostad/BatchMuxer", null);
        Assert.Equal("2.0.0\nHi\n", AssertOk(crlf).Text);
    }

    [Fact]
    public void RejectsWrongVersion_TooLarge_BadUtf8_AndBadHash()
    {
        Assert.Equal(
            WhatsNewFetchStatus.HideLink,
            WhatsNewParser.Parse("9.9.9\nHi"u8.ToArray(), Offered, "arostad/BatchMuxer", null).Status);

        var exact = new byte[WhatsNewParser.MaxBytes];
        "2.0.0\n"u8.CopyTo(exact);
        for (var index = 6; index < exact.Length; index++)
        {
            exact[index] = (byte)'a';
        }

        Assert.Equal(WhatsNewFetchStatus.Ok, WhatsNewParser.Parse(exact, Offered, "arostad/BatchMuxer", null).Status);
        Assert.Equal(
            WhatsNewFetchStatus.HideLink,
            WhatsNewParser.Parse(new byte[WhatsNewParser.MaxBytes + 1], Offered, "arostad/BatchMuxer", null).Status);

        var badUtf8 = new byte[] { (byte)'2', (byte)'.', (byte)'0', (byte)'.', (byte)'0', (byte)'\n', 0xFF };
        Assert.Equal(WhatsNewFetchStatus.HideLink, WhatsNewParser.Parse(badUtf8, Offered, "arostad/BatchMuxer", null).Status);

        var body = "2.0.0\nHello"u8.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(body));
        Assert.Equal(WhatsNewFetchStatus.Ok, WhatsNewParser.Parse(body, Offered, "arostad/BatchMuxer", hash).Status);
        Assert.Equal(
            WhatsNewFetchStatus.HideLink,
            WhatsNewParser.Parse(body, Offered, "arostad/BatchMuxer", new string('a', 64)).Status);
        Assert.Equal(
            WhatsNewFetchStatus.HideLink,
            WhatsNewParser.Parse(body, Offered, "arostad/BatchMuxer", "not-a-hash").Status);
        Assert.Equal(WhatsNewFetchStatus.HideLink, WhatsNewParser.Parse(body, Offered, "not a repo", null).Status);
    }

    [Fact]
    public void CapsTheReadAt16KibPlusOne()
    {
        var stream = new CountingStream(200_000);
        Assert.False(WhatsNewParser.TryReadLimited(stream, out _));
        Assert.Equal(WhatsNewParser.MaxBytes + 1, stream.Given);

        var exact = new CountingStream(WhatsNewParser.MaxBytes);
        Assert.True(WhatsNewParser.TryReadLimited(exact, out var body));
        Assert.Equal(WhatsNewParser.MaxBytes, body.Length);
        Assert.Equal(WhatsNewParser.MaxBytes, exact.Given);
    }

    [Fact]
    public void BuildsExactReleaseNotesUrl_IncludingBeta()
    {
        var beta = AppVersion.Parse("2.0.0b");
        var result = WhatsNewParser.Parse("v2.0.0b\nNotes"u8.ToArray(), beta, "arostad/BatchMuxer", null);
        Assert.Equal("https://github.com/arostad/BatchMuxer/releases/tag/v2.0.0b", AssertOk(result).FullReleaseNotesUrl);
    }

    [Fact]
    public async Task Fetcher_404AndOversizeHide_500AndNetworkAreInline()
    {
        var source = new FakeSource
        {
            WhatsNewStatus = 404,
            WhatsNewBody = "2.0.0\nHidden"u8.ToArray(),
        };
        var hidden = await WhatsNewFetcher.FetchAsync(
            source, Offered, "arostad/BatchMuxer", null, UpdateStrings.English.WhatsNewUnavailable, CancellationToken.None);
        Assert.Equal(WhatsNewFetchStatus.HideLink, hidden.Status);

        source.WhatsNewStatus = 200;
        source.WhatsNewBody = new byte[WhatsNewParser.MaxBytes + 1];
        var oversized = await WhatsNewFetcher.FetchAsync(
            source, Offered, "arostad/BatchMuxer", null, UpdateStrings.English.WhatsNewUnavailable, CancellationToken.None);
        Assert.Equal(WhatsNewFetchStatus.HideLink, oversized.Status);

        source.WhatsNewStatus = 500;
        source.WhatsNewBody = "2.0.0\nNope"u8.ToArray();
        var failed = await WhatsNewFetcher.FetchAsync(
            source, Offered, "arostad/BatchMuxer", null, UpdateStrings.English.WhatsNewUnavailable, CancellationToken.None);
        Assert.Equal(WhatsNewFetchStatus.InlineError, failed.Status);
        Assert.Equal("What's new isn't available.", failed.Message);
        Assert.Null(failed.Content);

        source.WhatsNewError = new HttpRequestException("reset");
        var network = await WhatsNewFetcher.FetchAsync(
            source, Offered, "arostad/BatchMuxer", null, UpdateStrings.English.WhatsNewUnavailable, CancellationToken.None);
        Assert.Equal(WhatsNewFetchStatus.InlineError, network.Status);

        source.WhatsNewError = new InvalidDataException("cap");
        var capped = await WhatsNewFetcher.FetchAsync(
            source, Offered, "arostad/BatchMuxer", null, UpdateStrings.English.WhatsNewUnavailable, CancellationToken.None);
        Assert.Equal(WhatsNewFetchStatus.HideLink, capped.Status);
    }

    [Fact]
    public async Task Check_DoesNotFetchUntilTheLinkIsClicked_AndFailureDoesNotBlockUpdate()
    {
        var notes = "2.0.0\nShipped the prompt.\n"u8.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(notes));
        using var flow = new FlowBuilder
        {
            VersionText = "2.0.0\nwhatsnew=1\n",
        }.Build();
        flow.Source.ManifestStatus = 200;
        flow.Source.ManifestBody = PromptFlowSupport.Manifest("2.0.0", hash);
        flow.Source.WhatsNewStatus = 200;
        flow.Source.WhatsNewBody = notes;

        await flow.Updater.OnAppLaunchedAsync();
        Assert.Equal(0, flow.Source.WhatsNewCalls);
        var offer = Assert.Single(flow.Ui.Prompts);
        Assert.True(offer.HasWhatsNew);
        Assert.Equal(hash, offer.WhatsNewSha256);
        var fetch = Assert.Single(flow.Ui.Fetches);
        Assert.NotNull(fetch);

        var shown = await fetch!(CancellationToken.None);
        Assert.Equal(1, flow.Source.WhatsNewCalls);
        Assert.Equal("2.0.0\nShipped the prompt.\n", AssertOk(shown).Text);
        Assert.Equal("https://github.com/arostad/BatchMuxer/releases/tag/v2.0.0", AssertOk(shown).FullReleaseNotesUrl);

        flow.Dispose();
        using var manual = new FlowBuilder { VersionText = "2.0.0\nwhatsnew=1\n" }.Build();
        manual.Source.WhatsNewStatus = 500;
        manual.Source.DownloadBody = [1, 2, 3, 4];
        manual.Source.ChecksumText = new string('b', 64);
        manual.Ui.ChooseAsync = async (_, fetchWhatsNew, ct) =>
        {
            var result = await fetchWhatsNew!(ct);
            Assert.Equal(WhatsNewFetchStatus.InlineError, result.Status);
            Assert.Equal(UpdateStrings.English.WhatsNewUnavailable, result.Message);
            return PromptChoice.Update;
        };

        var check = await manual.Updater.CheckManuallyAsync();
        Assert.Equal(ManualCheckStatus.UpdateAvailable, check.Status);
        Assert.True(manual.Source.WhatsNewCalls >= 1);
        Assert.True(manual.Source.DownloadCalls >= 1);
        Assert.Equal(0, manual.Exit.Count);
        Assert.Contains("Nothing was changed.", Assert.Single(manual.Ui.Messages));
    }

    private static WhatsNewContent AssertOk(WhatsNewFetchResult result)
    {
        Assert.Equal(WhatsNewFetchStatus.Ok, result.Status);
        Assert.NotNull(result.Content);
        return result.Content;
    }

    private sealed class CountingStream : Stream
    {
        private readonly int _length;

        public CountingStream(int length) => _length = length;

        public int Given { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => _length;

        public override long Position { get => Given; set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var amount = Math.Min(count, _length - Given);
            if (amount <= 0)
            {
                return 0;
            }

            Given += amount;
            return amount;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
