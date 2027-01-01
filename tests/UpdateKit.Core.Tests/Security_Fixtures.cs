using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace UpdateKit.Tests;

public class Security_Fixtures
{
    [Fact]
    public void Allowlist_IsExactHostMatch()
    {
        var allow = new HostAllowlist("worker.example", ["license.example"]);
        Assert.True(allow.IsAllowed(new Uri("https://GitHub.com/a")));
        Assert.True(allow.IsAllowed(new Uri("https://objects.githubusercontent.com/a/b")));
        Assert.True(allow.IsAllowed(new Uri("https://release-assets.githubusercontent.com/a")));
        Assert.True(allow.IsAllowed(new Uri("https://worker.example/version.txt")));
        Assert.True(allow.IsAllowed(new Uri("https://license.example/asset")));
        Assert.False(allow.IsAllowed(new Uri("https://github.com.evil.com/a")));
        Assert.False(allow.IsAllowed(new Uri("https://foo.github.com/a")));
        Assert.False(allow.IsAllowed(new Uri("https://evil.objects.githubusercontent.com/a")));
        Assert.False(allow.IsAllowed(new Uri("https://objects.githubusercontent.com.evil.com/a")));
        Assert.False(allow.IsAllowed(new Uri("http://github.com/a")));
        Assert.False(allow.IsAllowed(new Uri("https://user:pass@github.com/a")));
        Assert.False(allow.IsAllowed(new Uri("https://user@github.com/a")));
        Assert.False(allow.IsAllowed(new Uri("https://github.com:8443/a")));
        Assert.False(allow.IsAllowed(new Uri("https://notgithub.com/github.com")));
    }

    [Fact]
    public void RedirectFollower_DisablesAutomaticRedirects()
    {
        using var sockets = new SocketsHttpHandler { AllowAutoRedirect = true };
        var allow = new HostAllowlist(null);
        using var follower = new RedirectFollower(sockets, allow, disposeHandler: false);
        Assert.False(sockets.AllowAutoRedirect);
        Assert.Equal(0x1000u, AuthenticodeVerifier.ProviderFlags);
        Assert.Equal(0u, AuthenticodeVerifier.ProviderFlags & 0x4u);
        Assert.False(AuthenticodeVerifier.UnsignedTestEscapeCompiled);
    }

    [Fact]
    public async Task Redirects_RejectDisallowedHopsUserinfoHttpAndTooMany()
    {
        var allow = new HostAllowlist("worker.example", ["license.example"]);

        await AssertRejected(allow, "http://github.com/start", calls: 0);
        await AssertRejected(allow, "https://github.com.evil.com/start", calls: 0);
        await AssertRejected(allow, "https://foo.github.com/start", calls: 0);
        await AssertRejected(allow, "https://user:pass@github.com/start", calls: 0);

        await AssertRejected(allow, "https://github.com/start", calls: 1, next: "https://github.com.evil.com/stolen");
        await AssertRejected(allow, "https://github.com/start", calls: 1, next: "https://foo.github.com/stolen");
        await AssertRejected(allow, "https://github.com/start", calls: 1, next: "https://user:pass@github.com/stolen");
        await AssertRejected(allow, "https://github.com/start", calls: 1, next: "http://github.com/stolen");

        var allowed = new[]
        {
            "https://github.com/hop/0",
            "https://objects.githubusercontent.com/hop/1",
            "https://release-assets.githubusercontent.com/hop/2",
            "https://worker.example/hop/3",
            "https://license.example/hop/4",
            "https://github.com/hop/5",
        };
        var five = await Follow(allow, allowed);
        Assert.Equal("done", five.Body);
        Assert.Equal(allowed.Length, five.Calls);

        var tooMany = Enumerable.Range(0, 7).Select(index => $"https://github.com/many/{index}").ToArray();
        var failed = await Follow(allow, tooMany, expectSuccess: false);
        Assert.Equal(6, failed.Calls);
        Assert.DoesNotContain(failed.Urls, url => url.StartsWith(tooMany[6], StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  App.exe\n", true)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  App.exe", true)]
    [InlineData("0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF  App.exe\r\n", true)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", true)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  Other.exe\n", false)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef App.exe\n", false)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  App.exe\nsecond\n", false)]
    [InlineData("abcd", false)]
    public void Sidecar_ParsesGnuHashAndOptionalName(string text, bool ok)
    {
        var parsed = Sha256Sidecar.TryParse(text, "App.exe", out var hash);
        Assert.Equal(ok, parsed);
        if (ok)
        {
            Assert.Equal("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", hash);
        }
    }

    [Fact]
    public void HashAndSize_UseTheOpenHandle_AndManifest()
    {
        var directory = TestPaths.NewDirectory();
        var path = Path.Combine(directory, "hello.bin");
        File.WriteAllBytes(path, "hello"u8.ToArray());
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        const string hello = "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824";
        Assert.Equal(hello, ArtifactIntegrity.Hash(stream));
        Assert.Equal(0, stream.Position);

        var sidecar = hello + "  hello.bin\n";
        var match = ArtifactIntegrity.Check(stream, sidecar, "hello.bin", hello, 5);
        Assert.True(match.Ok);

        var wrongManifest = ArtifactIntegrity.Check(stream, sidecar, "hello.bin", new string('b', 64), 5);
        Assert.False(wrongManifest.HashMatched);
        Assert.Equal("hash", wrongManifest.Reason);
        Assert.True(wrongManifest.ShouldRetry);

        var wrongSize = ArtifactIntegrity.Check(stream, sidecar, "hello.bin", hello, 4);
        Assert.True(wrongSize.HashMatched);
        Assert.False(wrongSize.SizeOk);
        Assert.Equal("size", wrongSize.Reason);

        Assert.False(ArtifactIntegrity.SizeAllowed(999_999, null));
        Assert.True(ArtifactIntegrity.SizeAllowed(1_000_000, null));
        Assert.False(ArtifactIntegrity.SizeAllowed(ArtifactIntegrity.MaxBytes + 1, null));
        Assert.True(ArtifactIntegrity.SizeAllowed(50, 50));
        Assert.Equal(50, ArtifactIntegrity.MinimumSize(50));
        Assert.Equal(ArtifactIntegrity.DefaultMinBytes, ArtifactIntegrity.MinimumSize(null));
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("foo/../../outside.txt")]
    [InlineData("..\\outside.txt")]
    [InlineData("/etc/passwd")]
    [InlineData("C:/Windows/note.txt")]
    [InlineData("\\\\server\\share\\note.txt")]
    [InlineData("//server/share/note.txt")]
    [InlineData("folder/file.txt:zone")]
    [InlineData("CON")]
    [InlineData("COM1")]
    [InlineData("LPT9.txt")]
    [InlineData("foo/NUL.txt")]
    [InlineData("aux.txt")]
    [InlineData("prn")]
    public void Zip_RejectsUnsafeEntryNames(string name)
    {
        var root = TestPaths.NewDirectory();
        var destination = Path.Combine(root, "dest");
        var zip = RawZip.Create(name, "x"u8.ToArray());
        Assert.Throws<InvalidDataException>(() => ZipExtractor.Extract(new MemoryStream(zip), destination));
        Assert.False(File.Exists(Path.Combine(root, "outside.txt")));
        Assert.False(File.Exists(Path.Combine(destination, "outside.txt")));
    }

    [Fact]
    public void Zip_RejectsSymlinksReparsePointsTooManyEntriesAndDeclaredSize()
    {
        var destination = TestPaths.NewDirectory();
        var symlink = RawZip.Create("link.txt", "target"u8.ToArray(), externalAttributes: 0xA000 << 16);
        Assert.Throws<InvalidDataException>(() => ZipExtractor.Extract(new MemoryStream(symlink), destination));

        var reparse = RawZip.Create("junction", [], externalAttributes: 0x400);
        Assert.Throws<InvalidDataException>(() => ZipExtractor.Extract(new MemoryStream(reparse), destination));

        var huge = RawZip.Create("big.bin", [], uncompressedSize: (uint)ZipExtractor.MaxExtractedBytes + 1);
        Assert.Throws<InvalidDataException>(() => ZipExtractor.Extract(new MemoryStream(huge), destination));

        using var many = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(many, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var index = 0; index < ZipExtractor.MaxEntries + 1; index++)
            {
                archive.CreateEntry($"f{index}.txt");
            }
        }

        many.Position = 0;
        Assert.Throws<InvalidDataException>(() => ZipExtractor.Extract(many, destination));
    }

    [Fact]
    public void Zip_ExtractsANormalEntryUnderTheDestination()
    {
        var destination = TestPaths.NewDirectory();
        using var stream = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("dir/hello.txt");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("hi");
        }

        stream.Position = 0;
        ZipExtractor.Extract(stream, destination);
        Assert.Equal("hi", File.ReadAllText(Path.Combine(destination, "dir", "hello.txt")));
    }

    [Fact]
    public void LockedHandle_PreventsSwapAfterVerification()
    {
        var directory = TestPaths.NewDirectory();
        var path = Path.Combine(directory, "App.exe");
        var body = Encoding.UTF8.GetBytes("pending-bytes");
        File.WriteAllBytes(path, body);
        using var pending = PendingFile.OpenAndVerify(path, Path.Combine(directory, "private"), Expectation(body, "App.exe"));
        Assert.False(pending.IsUsable);
        Assert.Equal("authenticode", pending.Reason);
        Assert.NotNull(pending.Handle);
        Assert.Throws<IOException>(() => File.WriteAllBytes(path, "swapped"u8.ToArray()));
        Assert.Throws<IOException>(() => File.Delete(path));
        Assert.Throws<IOException>(() => File.Move(path, path + ".moved"));
        Assert.Equal(body, File.ReadAllBytes(path));
    }

    [Fact]
    public void LockFailure_CopiesToAPrivateFolderAndVerifiesTheCopy()
    {
        var directory = TestPaths.NewDirectory();
        var path = Path.Combine(directory, "App.exe");
        var body = Encoding.UTF8.GetBytes("original-bytes");
        File.WriteAllBytes(path, body);
        using var writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        using var pending = PendingFile.OpenAndVerify(path, Path.Combine(directory, "private"), Expectation(body, "App.exe"));
        Assert.True(pending.CopiedToPrivate);
        Assert.NotEqual(path, pending.Path);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(body)), pending.Sha256);
        Assert.False(pending.IsUsable);
        writer.WriteByte(1);
        Assert.Equal(body, File.ReadAllBytes(pending.Path));
    }

    [Fact]
    public async Task HashMismatch_RetriesOnceThenFailsClosed()
    {
        var good = Encoding.UTF8.GetBytes("good-update-bytes");
        var bad = Encoding.UTF8.GetBytes("bad");
        var hash = Convert.ToHexStringLower(SHA256.HashData(good));
        var source = new SequenceSource { Bodies = [bad, good], Hash = hash };
        var directory = TestPaths.NewDirectory();
        await Assert.ThrowsAsync<InvalidDataException>(() => UpdateDownload.DownloadVerifiedAsync(
            source,
            "App.exe",
            null,
            directory,
            AppVersion.Parse("2.0.0"),
            AppVersion.Parse("1.0.0"),
            hash,
            good.Length,
            new Progress<long>(),
            CancellationToken.None));
        Assert.Equal(2, source.Downloads);
        Assert.Empty(Directory.EnumerateFiles(directory, "*.exe", SearchOption.AllDirectories));

        var alwaysBad = new SequenceSource { Bodies = [bad, bad], Hash = hash };
        await Assert.ThrowsAsync<InvalidDataException>(() => UpdateDownload.DownloadVerifiedAsync(
            alwaysBad,
            "App.exe",
            null,
            directory,
            AppVersion.Parse("2.0.0"),
            AppVersion.Parse("1.0.0"),
            hash,
            good.Length,
            null,
            CancellationToken.None));
        Assert.Equal(2, alwaysBad.Downloads);

        var broken = new SequenceSource { DownloadError = new HttpRequestException("nope"), Hash = hash, Bodies = [good] };
        await Assert.ThrowsAsync<HttpRequestException>(() => UpdateDownload.DownloadVerifiedAsync(
            broken,
            "App.exe",
            null,
            directory,
            AppVersion.Parse("2.0.0"),
            AppVersion.Parse("1.0.0"),
            hash,
            good.Length,
            null,
            CancellationToken.None));
        Assert.Equal(1, broken.Downloads);
    }

    private static ArtifactExpectation Expectation(byte[] body, string name)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(body));
        return new ArtifactExpectation(name, hash + "  " + name + "\n", hash, body.Length, AppVersion.Parse("2.0.0"), AppVersion.Parse("1.0.0"));
    }

    private static async Task AssertRejected(HostAllowlist allow, string initial, int calls, string? next = null)
    {
        var handler = new ScriptedHandler
        {
            Respond = _ => next is null
                ? ScriptedHandler.Text(HttpStatusCode.OK, "no")
                : ScriptedHandler.Redirect(next),
        };
        using var follower = new RedirectFollower(handler, allow);
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            follower.GetAsync(new Uri(initial), "BatchMuxer/1.0.0", CancellationToken.None));
        Assert.Equal(calls, handler.Calls.Count);
    }

    private static async Task<(string? Body, int Calls, List<string> Urls)> Follow(
        HostAllowlist allow,
        string[] hops,
        bool expectSuccess = true)
    {
        var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                var index = Array.FindIndex(hops, hop => request.RequestUri!.AbsoluteUri.StartsWith(hop, StringComparison.Ordinal));
                if (index >= 0 && index < hops.Length - 1)
                {
                    return ScriptedHandler.Redirect(hops[index + 1]);
                }

                return ScriptedHandler.Text(HttpStatusCode.OK, "done");
            },
        };
        using var follower = new RedirectFollower(handler, allow);
        if (!expectSuccess)
        {
            await Assert.ThrowsAsync<HttpRequestException>(() =>
                follower.GetAsync(new Uri(hops[0]), null, CancellationToken.None));
            return (null, handler.Calls.Count, handler.Calls.Select(call => call.Url).ToList());
        }

        using var response = await follower.GetAsync(new Uri(hops[0]), "BatchMuxer/1.0.0", CancellationToken.None);
        var body = await response.Content.ReadAsStringAsync();
        return (body, handler.Calls.Count, handler.Calls.Select(call => call.Url).ToList());
    }

    private sealed class SequenceSource : IUpdateSource
    {
        public int Downloads;
        public byte[][] Bodies { get; init; } = [];
        public string Hash { get; init; } = "";
        public Exception? DownloadError { get; init; }
        public IReadOnlyCollection<string> AllowedHosts { get; } = [];

        public Task<SourceResponse> GetVersionTextAsync(VersionRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SourceResponse> GetManifestAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SourceResponse?> GetManifestSignatureAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SourceResponse> GetWhatsNewAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<string> GetAssetChecksumAsync(string assetName, string? permanentTag, CancellationToken cancellationToken) =>
            Task.FromResult(Hash);

        public async Task DownloadAssetAsync(
            string assetName,
            string? permanentTag,
            Stream destination,
            IProgress<long>? progress,
            CancellationToken cancellationToken)
        {
            if (DownloadError is not null && Downloads == 0)
            {
                Downloads++;
                throw DownloadError;
            }

            var body = Bodies[Math.Min(Downloads, Bodies.Length - 1)];
            Downloads++;
            await destination.WriteAsync(body, cancellationToken);
            progress?.Report(body.Length);
        }
    }
}

internal static class RawZip
{
    public static byte[] Create(string entryName, byte[] data, int externalAttributes = 0, uint? uncompressedSize = null)
    {
        var name = Encoding.UTF8.GetBytes(entryName);
        var uncompressed = uncompressedSize ?? (uint)data.Length;
        var compressed = (uint)data.Length;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0x04034b50);
        writer.Write((ushort)20);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write(0);
        writer.Write(compressed);
        writer.Write(uncompressed);
        writer.Write((ushort)name.Length);
        writer.Write((ushort)0);
        writer.Write(name);
        writer.Write(data);
        var centralOffset = (uint)stream.Position;
        writer.Write(0x02014b50);
        writer.Write((ushort)20);
        writer.Write((ushort)20);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write(0);
        writer.Write(compressed);
        writer.Write(uncompressed);
        writer.Write((ushort)name.Length);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write(externalAttributes);
        writer.Write(0u);
        writer.Write(name);
        var centralSize = (uint)stream.Position - centralOffset;
        writer.Write(0x06054b50);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        writer.Write(centralSize);
        writer.Write(centralOffset);
        writer.Write((ushort)0);
        writer.Flush();
        return stream.ToArray();
    }
}
