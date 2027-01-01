using System.Net;

namespace UpdateKit.Tests;

public class Check_DailyWhileRunning
{
    private static readonly DateTime Today = new(2026, 6, 15, 22, 0, 0, DateTimeKind.Local);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("yesterday")]
    [InlineData("2026/06/15")]
    [InlineData("2026-13-40")]
    [InlineData("15-06-2026")]
    public void MissingOrUnreadableDate_IsCounted(string? stored)
    {
        Assert.True(UpdateFetchPolicy.IsFirstCountedCheck(stored, Today));
    }

    [Fact]
    public void FirstCheckOfTheLocalDay_IsCounted_LaterAndManualAreNot()
    {
        Assert.False(UpdateFetchPolicy.IsFirstCountedCheck("2026-06-15", Today));
        Assert.True(UpdateFetchPolicy.IsFirstCountedCheck("2026-06-14", Today));
        Assert.Equal("2026-06-15", UpdateFetchPolicy.FormatLocalDate(Today));

        var directory = TestPaths.NewDirectory();
        var store = new JsonFileStateStore(directory);
        var first = UpdateFetchPolicy.CreateVersionRequest(store, Today, "BatchMuxer");
        Assert.True(first.Counted);

        UpdateFetchPolicy.RecordCountedWorkerSuccess(store, Today, counted: true, workerSucceeded: true);
        var later = UpdateFetchPolicy.CreateVersionRequest(store, Today, "BatchMuxer");
        var manual = UpdateFetchPolicy.CreateVersionRequest(store, Today, "BatchMuxer");
        Assert.False(later.Counted);
        Assert.False(manual.Counted);

        UpdateFetchPolicy.RecordCountedWorkerSuccess(store, Today, counted: false, workerSucceeded: true);
        Assert.Equal("2026-06-15", store.Read(UpdateStateKeys.LastCountedLocalDate));
    }

    [Fact]
    public void FailedWorker_DoesNotRecordTheDate_SoTheNextCheckIsCounted()
    {
        var store = new JsonFileStateStore(TestPaths.NewDirectory());
        UpdateFetchPolicy.RecordCountedWorkerSuccess(store, Today, counted: true, workerSucceeded: false);
        Assert.Null(store.Read(UpdateStateKeys.LastCountedLocalDate));
        Assert.True(UpdateFetchPolicy.CreateVersionRequest(store, Today, "BatchMuxer").Counted);
    }

    [Fact]
    public void UserAgent_AndCountQuery_AndAutomaticSkip()
    {
        Assert.Equal("BatchMuxer/1.2.3", UpdateFetchPolicy.UserAgent("BatchMuxer", AppVersion.Parse("1.2.3")));
        Assert.Equal("BatchMuxer/1.2.3b", UpdateFetchPolicy.UserAgent("BatchMuxer", AppVersion.Parse("1.2.3b")));
        Assert.Equal("BATCHMUXER_SKIP_UPDATE_PING", UpdateFetchPolicy.SkipUpdatePingVariable("Batch Muxer!"));
        Assert.Equal(
            "https://worker.example/version.txt?t=1700000000000",
            UpdateFetchPolicy.WorkerVersionUrl("worker.example", 1_700_000_000_000, counted: true));
        Assert.Equal(
            "https://worker.example/version.txt?t=1700000000000&count=0",
            UpdateFetchPolicy.WorkerVersionUrl("worker.example", 1_700_000_000_000, counted: false));
        Assert.Equal("https://example.com/version.txt?count=0", UpdateFetchPolicy.WithCountZero("https://example.com/version.txt"));
        Assert.Equal(
            "https://example.com/version.txt?t=5&count=0",
            UpdateFetchPolicy.WithCountZero("https://example.com/version.txt?t=5"));
        Assert.False(UpdateFetchPolicy.ShouldRunAutomaticCheck(automaticChecksEnabled: false, "BatchMuxer"));
        Assert.True(UpdateFetchPolicy.ShouldRunAutomaticCheck(automaticChecksEnabled: true, "BatchMuxer"));
    }

    [Fact]
    public void SkipUpdatePing_ForcesNotCounted_AndDisablesAutomaticChecks()
    {
        var name = "SkipPingZz";
        var variable = UpdateFetchPolicy.SkipUpdatePingVariable(name);
        var previous = Environment.GetEnvironmentVariable(variable);
        try
        {
            Environment.SetEnvironmentVariable(variable, "1");
            Assert.True(UpdateFetchPolicy.IsSkipUpdatePingSet(name));
            Assert.False(UpdateFetchPolicy.ShouldRunAutomaticCheck(true, name));
            var store = new JsonFileStateStore(TestPaths.NewDirectory());
            Assert.False(UpdateFetchPolicy.CreateVersionRequest(store, Today, name).Counted);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }

    [Fact]
    public async Task WorkerSuccess_IsCountedOnce_LaterManualChecksSendCountZero()
    {
        var directory = TestPaths.NewDirectory();
        var store = new JsonFileStateStore(directory);
        var handler = new ScriptedHandler
        {
            Respond = request => ScriptedHandler.Text(HttpStatusCode.OK, "2.0.0\n"),
        };
        var now = Today;
        using var source = Source(handler, store, () => now, "batchmuxer-update.example");

        var first = await source.GetVersionTextAsync(new VersionRequest(true), CancellationToken.None);
        Assert.True(first.FromWorker);
        Assert.True(source.LastWorkerResponseSucceeded);
        Assert.Equal("2026-06-15", store.Read(UpdateStateKeys.LastCountedLocalDate));
        Assert.Contains("version.txt?t=42", handler.Calls[0].Url, StringComparison.Ordinal);
        Assert.DoesNotContain("count=0", handler.Calls[0].Url, StringComparison.Ordinal);
        Assert.Equal("BatchMuxer/1.2.3", handler.Calls[0].UserAgent);
        Assert.Single(handler.Calls);

        handler.Calls.Clear();
        var manual = UpdateFetchPolicy.CreateVersionRequest(store, now, "BatchMuxer");
        Assert.False(manual.Counted);
        var second = await source.GetVersionTextAsync(manual, CancellationToken.None);
        Assert.True(second.FromWorker);
        Assert.Contains("count=0", handler.Calls[0].Url, StringComparison.Ordinal);
        Assert.Contains("?t=42&count=0", handler.Calls[0].Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FailedWorker_FallsBackToGitHub_AndDoesNotRecordTheDate()
    {
        var store = new JsonFileStateStore(TestPaths.NewDirectory());
        var handler = new ScriptedHandler
        {
            Respond = request => request.RequestUri!.Host.Contains("github.com", StringComparison.OrdinalIgnoreCase)
                ? ScriptedHandler.Text(HttpStatusCode.OK, "4.0.0\n")
                : ScriptedHandler.Text(HttpStatusCode.BadGateway, ""),
        };
        using var source = Source(handler, store, () => Today, "batchmuxer-update.example");
        var response = await source.GetVersionTextAsync(new VersionRequest(true), CancellationToken.None);
        Assert.False(response.FromWorker);
        Assert.False(source.LastWorkerResponseSucceeded);
        Assert.Null(store.Read(UpdateStateKeys.LastCountedLocalDate));
        Assert.Equal(2, handler.Calls.Count);
        Assert.Contains("/releases/download/latest/version.txt?t=42", handler.Calls[1].Url, StringComparison.Ordinal);
        Assert.DoesNotContain("count=", handler.Calls[1].Url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnreadableStoredDate_StillCountsTheWorker()
    {
        var store = new JsonFileStateStore(TestPaths.NewDirectory());
        store.Write(UpdateStateKeys.LastCountedLocalDate, "not-a-date");
        var handler = new ScriptedHandler
        {
            Respond = _ => ScriptedHandler.Text(HttpStatusCode.OK, "2.0.0\n"),
        };
        using var source = Source(handler, store, () => Today, "batchmuxer-update.example");
        var request = UpdateFetchPolicy.CreateVersionRequest(store, Today, "BatchMuxer");
        Assert.True(request.Counted);
        await source.GetVersionTextAsync(request, CancellationToken.None);
        Assert.DoesNotContain("count=0", handler.Calls[0].Url, StringComparison.Ordinal);
        Assert.Equal("2026-06-15", store.Read(UpdateStateKeys.LastCountedLocalDate));
    }

    [Fact]
    public async Task BetaChannel_UsesTheBetaTag_AndSkipsTheWorkerWhenUnset()
    {
        var handler = new ScriptedHandler
        {
            Respond = _ => ScriptedHandler.Text(HttpStatusCode.OK, "1.0.0b\n"),
        };
        using var source = new GitHubReleaseSource(
            "BatchMuxer",
            AppVersion.Parse("1.0.0"),
            "arostad/BatchMuxer",
            UpdateChannel.Beta,
            workerHost: null,
            handler,
            unixTimeMilliseconds: () => 42);
        await source.GetVersionTextAsync(new VersionRequest(true), CancellationToken.None);
        Assert.Single(handler.Calls);
        Assert.Equal(
            "https://github.com/arostad/BatchMuxer/releases/download/beta/version.txt?t=42",
            handler.Calls[0].Url);
    }

    [Fact]
    public async Task AssetUrls_UseTheFixedRepoAndRejectBadNames()
    {
        var handler = new ScriptedHandler
        {
            Respond = request => request.RequestUri!.AbsolutePath.EndsWith(".sha256", StringComparison.Ordinal)
                ? ScriptedHandler.Text(HttpStatusCode.OK, new string('a', 64) + "  App.exe\n")
                : ScriptedHandler.Bytes(HttpStatusCode.OK, [1, 2, 3]),
        };
        using var source = new GitHubReleaseSource(
            "BatchMuxer",
            AppVersion.Parse("1.0.0"),
            "arostad/BatchMuxer",
            UpdateChannel.Stable,
            workerHost: null,
            handler,
            unixTimeMilliseconds: () => 7);
        using var buffer = new MemoryStream();
        await source.DownloadAssetAsync("App.exe", "v1.2.3", buffer, new Progress<long>(), CancellationToken.None);
        var hash = await source.GetAssetChecksumAsync("App.exe", "v1.2.3b", CancellationToken.None);
        Assert.Equal(new string('a', 64), hash);
        Assert.Equal(
            "https://github.com/arostad/BatchMuxer/releases/download/v1.2.3/App.exe?t=7",
            handler.Calls[0].Url);
        Assert.Equal(
            "https://github.com/arostad/BatchMuxer/releases/download/v1.2.3b/App.exe.sha256?t=7",
            handler.Calls[1].Url);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            source.DownloadAssetAsync("../App.exe", null, buffer, null, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            source.DownloadAssetAsync("App.exe", "v1.2.3/../../evil", buffer, null, CancellationToken.None));
    }

    [Fact]
    public void StateStore_AtomicallyRoundTripsKeys()
    {
        var directory = TestPaths.NewDirectory();
        var store = new JsonFileStateStore(directory);
        var snooze = new DateTimeOffset(2026, 6, 16, 8, 0, 0, TimeSpan.Zero);
        var state = new UpdateState
        {
            HighestAcceptedManifestVersion = AppVersion.Parse("1.2.3b"),
            SignedManifestAccepted = true,
            LastCountedLocalDate = "2026-06-15",
            LaterSnoozeTime = snooze,
        };
        state.Write(store);
        var loaded = UpdateState.Read(store);
        Assert.Equal(state, loaded);
        Assert.False(Directory.EnumerateFiles(directory, "*.tmp").Any());

        store.Write(UpdateStateKeys.SignedManifestAccepted, null);
        Assert.Null(store.Read(UpdateStateKeys.SignedManifestAccepted));
        Assert.False(UpdateState.Read(store).SignedManifestAccepted);

        File.WriteAllText(store.FilePath, "{");
        Assert.Null(store.Read(UpdateStateKeys.LastCountedLocalDate));
        store.Write(UpdateStateKeys.LastCountedLocalDate, "2026-06-01");
        Assert.Equal("2026-06-01", store.Read(UpdateStateKeys.LastCountedLocalDate));
    }

    private static GitHubReleaseSource Source(
        HttpMessageHandler handler,
        IUpdateStateStore store,
        Func<DateTime> now,
        string workerHost) =>
        new(
            "BatchMuxer",
            AppVersion.Parse("1.2.3"),
            "arostad/BatchMuxer",
            UpdateChannel.Stable,
            workerHost,
            handler,
            store,
            localNow: now,
            unixTimeMilliseconds: () => 42);
}
