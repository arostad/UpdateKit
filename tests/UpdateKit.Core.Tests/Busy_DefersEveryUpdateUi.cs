using System.Diagnostics;
using System.Security.Cryptography;

namespace UpdateKit.Tests;

public class Busy_DefersEveryUpdateUi
{
    [Fact]
    public async Task Prompt_IsHeldUntilIdle()
    {
        var hold = 1;
        var polls = 0;
        using var flow = new FlowBuilder
        {
            IsBusy = () =>
            {
                if (Volatile.Read(ref hold) == 1)
                {
                    Interlocked.Increment(ref polls);
                }

                return Volatile.Read(ref hold) == 1;
            },
        }.Build();

        var launch = flow.Updater.OnAppLaunchedAsync();
        await PromptFlowSupport.WaitUntil(() => flow.Source.VersionCalls >= 1 && Volatile.Read(ref polls) >= 1, "prompt busy wait");
        Assert.Equal(0, flow.Ui.PromptCount);
        Volatile.Write(ref hold, 0);
        await launch;
        Assert.Equal(1, flow.Ui.PromptCount);
    }

    [Fact]
    public async Task Banner_IsHeldUntilIdle()
    {
        var hold = 1;
        var polls = 0;
        using var flow = new FlowBuilder
        {
            Automatic = false,
            Running = AppVersion.Parse("1.2.3"),
            IsBusy = () =>
            {
                if (Volatile.Read(ref hold) == 1)
                {
                    Interlocked.Increment(ref polls);
                }

                return Volatile.Read(ref hold) == 1;
            },
        }.Build();
        UpdateMarkers.WriteSuccess(flow.Settings, AppVersion.Parse("1.2.3"));
        var marker = Path.Combine(flow.Settings, UpdateMarkers.SuccessFileName);

        flow.Updater.NotifyStartupHealthy();
        await PromptFlowSupport.WaitUntil(() => Volatile.Read(ref polls) >= 1, "banner busy wait");
        Assert.Empty(flow.Ui.Banners);
        Assert.True(File.Exists(marker));
        Volatile.Write(ref hold, 0);
        await PromptFlowSupport.WaitUntil(() => flow.Ui.Banners.Length == 1, "banner shown");
        Assert.False(File.Exists(marker));
        Assert.Equal(0, flow.Source.TotalFetches);
    }

    [Fact]
    public async Task Download_IsHeldUntilIdle()
    {
        var hold = 1;
        var polls = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var flow = new FlowBuilder
        {
            IsBusy = () =>
            {
                if (Volatile.Read(ref hold) == 1)
                {
                    Interlocked.Increment(ref polls);
                }

                return Volatile.Read(ref hold) == 1;
            },
        }.Build();
        flow.Source.DownloadOverride = async (_, _, ct) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        };
        var offer = new UpdateOffer(AppVersion.Parse("2.0.0"), false, false, InstallMode.Portable, ManifestAssetSize: 100);
        var update = flow.Updater.StartUpdateAsync(offer);

        await PromptFlowSupport.WaitUntil(() => Volatile.Read(ref polls) >= 1, "download busy wait");
        Assert.Equal(0, flow.Source.DownloadCalls);
        Assert.Empty(flow.Ui.ProgressTitles);
        Volatile.Write(ref hold, 0);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Downloading update\u2026", Assert.Single(flow.Ui.ProgressTitles));
        flow.Ui.ProgressCancel!.Cancel();
        Assert.False(await update);
        Assert.Empty(flow.Ui.Messages);
        Assert.Equal(0, flow.Exit.Count);
        Assert.Empty(Directory.EnumerateFiles(flow.Staging, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task HelperLaunch_IsHeldUntilIdle()
    {
        var directory = TestPaths.NewDirectory();
        var stub = Path.Combine(directory, "Running.exe");
        File.WriteAllBytes(stub, NativeExitExe.Create());
        using (var probe = Process.Start(new ProcessStartInfo { FileName = stub, UseShellExecute = false }))
        {
            Assert.NotNull(probe);
            Assert.True(probe.WaitForExit(5000));
            Assert.Equal(0, probe.ExitCode);
        }

        var zip = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        var hash = Convert.ToHexStringLower(SHA256.HashData(zip));
        var stage = 0;
        var pollsAtStart = 0;
        var pollsAtLaunch = 0;
        using var flow = new FlowBuilder
        {
            RunningExe = stub,
            Package = PortablePackage.Zip,
            PortableAssetName = static _ => "App-Portable.zip",
            IsBusy = () =>
            {
                var current = Volatile.Read(ref stage);
                if (current == 0)
                {
                    Interlocked.Increment(ref pollsAtStart);
                }

                if (current == 2)
                {
                    Interlocked.Increment(ref pollsAtLaunch);
                }

                return current is 0 or 2;
            },
        }.Build();
        flow.Source.DownloadBody = zip;
        flow.Source.DownloadOverride = async (destination, _, ct) =>
        {
            Volatile.Write(ref stage, 2);
            await destination.WriteAsync(zip, ct);
        };
        var before = SHA256.HashData(File.ReadAllBytes(stub));
        var offer = new UpdateOffer(
            AppVersion.Parse("2.0.0"),
            false,
            false,
            InstallMode.Portable,
            ManifestAssetSha256: hash,
            ManifestAssetSize: zip.Length);

        try
        {
            var update = flow.Updater.StartUpdateAsync(offer);
            await PromptFlowSupport.WaitUntil(() => Volatile.Read(ref pollsAtStart) >= 1, "launch busy wait");
            Assert.Equal(0, flow.Source.DownloadCalls);
            Assert.Empty(flow.Ui.ProgressTitles);
            Volatile.Write(ref stage, 1);
            await PromptFlowSupport.WaitUntil(() => Volatile.Read(ref pollsAtLaunch) >= 1, "pre-launch busy wait");
            Assert.Empty(Directory.EnumerateFiles(flow.Staging, "UpdateKit-helper-*.exe"));
            Assert.Equal(0, flow.Exit.Count);
            Volatile.Write(ref stage, 3);
            Assert.True(await update);
            var helper = Assert.Single(Directory.EnumerateFiles(flow.Staging, "UpdateKit-helper-*.exe"));
            Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(helper)));
            Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(stub)));
            Assert.Equal(1, flow.Exit.Count);
        }
        finally
        {
            PromptFlowSupport.StopHelpers(flow.Staging);
        }
    }
}
