using System.Security.Cryptography;

namespace UpdateKit.Tests;

public class Download_ProgressAndCancel
{
    [Fact]
    public async Task Cancel_StopsDownload_DeletesPartial_LeavesAppUnchanged()
    {
        var directory = TestPaths.NewDirectory();
        var exe = Path.Combine(directory, "Running.exe");
        var original = new byte[] { 9, 8, 7, 6, 5 };
        File.WriteAllBytes(exe, original);
        using var flow = new FlowBuilder { RunningExe = exe }.Build();
        flow.Ui.CancelOnReport = true;
        flow.Source.DownloadOverride = async (destination, progress, ct) =>
        {
            var chunk = new byte[32];
            await destination.WriteAsync(chunk, ct);
            progress?.Report(chunk.Length);
            ct.ThrowIfCancellationRequested();
            await Task.Delay(Timeout.Infinite, ct);
        };
        var offer = new UpdateOffer(
            AppVersion.Parse("2.0.0"),
            false,
            false,
            InstallMode.Portable,
            ManifestAssetSize: 100);

        Assert.False(await flow.Updater.StartUpdateAsync(offer));
        Assert.Equal([(32L, (long?)100L)], flow.Ui.Reports);
        Assert.Equal("Downloading update\u2026", Assert.Single(flow.Ui.ProgressTitles));
        Assert.Empty(flow.Ui.Messages);
        Assert.Equal(0, flow.Exit.Count);
        Assert.Equal(original, File.ReadAllBytes(exe));
        Assert.Empty(Directory.EnumerateFiles(flow.Staging, "*", SearchOption.AllDirectories));
        Assert.True(flow.Ui.ProgressDisposed >= 1);
    }

    [Fact]
    public async Task VerificationFailure_IsShownAndLeavesAppUnchanged()
    {
        var directory = TestPaths.NewDirectory();
        var exe = Path.Combine(directory, "Running.exe");
        var original = "still-the-app"u8.ToArray();
        File.WriteAllBytes(exe, original);
        using var flow = new FlowBuilder { RunningExe = exe }.Build();
        var body = "not-a-real-update"u8.ToArray();
        flow.Source.DownloadBody = body;
        flow.Source.ChecksumText = new string('a', 64);
        var offer = new UpdateOffer(
            AppVersion.Parse("2.0.0"),
            false,
            false,
            InstallMode.Portable,
            ManifestAssetSha256: new string('a', 64),
            ManifestAssetSize: body.Length);

        Assert.False(await flow.Updater.StartUpdateAsync(offer));
        Assert.Equal("The update could not be downloaded. Nothing was changed.", Assert.Single(flow.Ui.Messages));
        Assert.Equal(0, flow.Exit.Count);
        Assert.Equal(original, File.ReadAllBytes(exe));
        Assert.Empty(Directory.EnumerateFiles(flow.Staging, "UpdateKit-helper-*.exe"));
        Assert.DoesNotContain(flow.Ui.Messages, message => message.Contains(exe, StringComparison.Ordinal));
        _ = SHA256.HashData(original);
    }
}
