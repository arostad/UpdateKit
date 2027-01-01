using System.Net.Http;

namespace UpdateKit.Tests;

public class Check_ManualResults
{
    [Fact]
    public void EnglishDefaults_MatchTheStandard()
    {
        var text = UpdateStrings.English;
        Assert.Equal("Update available", text.PromptTitle);
        Assert.Equal("{0} {1} is available. You have {2}.", text.PromptBody);
        Assert.Equal("Update", text.Update);
        Assert.Equal("Later", text.Later);
        Assert.Equal("Cancel", text.Cancel);
        Assert.Equal("What's new", text.WhatsNew);
        Assert.Equal("Full release notes", text.FullReleaseNotes);
        Assert.Equal("Downloading update\u2026", text.Downloading);
        Assert.Equal("Updating {0}\u2026", text.UpdatingNotice);
        Assert.Equal("Updated to v{0}", text.UpdatedBanner);
        Assert.Equal("You're up to date (v{0})", text.UpToDate);
        Assert.Equal("Couldn't reach the update server", text.Unreachable);
        Assert.Equal("Close the other open copies of {0} to update.", text.OtherCopiesOpen);
        Assert.Equal("What's new isn't available.", text.WhatsNewUnavailable);

        var config = new UpdateKitConfig
        {
            AppName = "BatchMuxer",
            DisplayName = "BatchMuxer",
            GitHubRepo = "arostad/BatchMuxer",
            RunningVersion = AppVersion.Parse("1.0.0"),
            SettingsDirectory = "settings",
            StagingDirectory = "staging",
            InnoAppId = "id",
            RunningMutexName = "BatchMuxer.Running",
        };
        Assert.Equal(UpdateChannel.Stable, config.Channel);
        Assert.Equal(PortablePackage.SingleExe, config.PortablePackage);
        Assert.Equal(TimeSpan.FromHours(24), config.DailyCheckInterval);
        Assert.Equal(TimeSpan.FromSeconds(5), config.BusyPollInterval);
        Assert.Equal(TimeSpan.FromSeconds(4), config.BannerDuration);
        Assert.Same(UpdateStrings.English, config.Strings);
        Assert.Empty(config.LegacyErrorFilePaths);
    }

    [Fact]
    public async Task UpToDate_ShowsTheRunningVersion()
    {
        using var flow = new FlowBuilder
        {
            Running = AppVersion.Parse("1.2.3"),
            VersionText = "1.2.3\n",
        }.Build();

        var result = await flow.Updater.CheckManuallyAsync();
        Assert.Equal(ManualCheckStatus.UpToDate, result.Status);
        Assert.Equal(AppVersion.Parse("1.2.3"), result.Version);
        Assert.Null(result.Offer);
        Assert.Equal("You're up to date (v1.2.3)", result.Message);
        Assert.Equal(["You're up to date (v1.2.3)"], flow.Ui.Messages);
        Assert.Empty(flow.Ui.Prompts);
        Assert.Equal(0, flow.Source.WhatsNewCalls);
    }

    [Fact]
    public async Task Unreachable_ShowsTheStandardMessage()
    {
        using var flow = new FlowBuilder().Build();
        flow.Source.VersionError = new HttpRequestException("offline");

        var result = await flow.Updater.CheckManuallyAsync();
        Assert.Equal(ManualCheckStatus.Unreachable, result.Status);
        Assert.Null(result.Version);
        Assert.Null(result.Offer);
        Assert.Equal("Couldn't reach the update server", result.Message);
        Assert.Equal(["Couldn't reach the update server"], flow.Ui.Messages);
        Assert.Empty(flow.Ui.Prompts);
    }

    [Fact]
    public async Task UpdateAvailable_IgnoresLaterSnooze()
    {
        using var flow = new FlowBuilder().Build();
        LaterSnooze.Record(flow.Store, flow.Clock.Utc);

        var result = await flow.Updater.CheckManuallyAsync();
        Assert.Equal(ManualCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal(AppVersion.Parse("2.0.0"), result.Version);
        var offer = Assert.Single(flow.Ui.Prompts);
        Assert.Same(offer, result.Offer);
        Assert.False(offer.Mandatory);
        Assert.Equal("BatchMuxer v2.0.0 is available. You have v1.0.0.", result.Message);
        Assert.Equal(0, flow.Source.WhatsNewCalls);
    }

    [Fact]
    public async Task TwoManualChecks_CountOnlyTheFirstOfTheLocalDay()
    {
        using var flow = new FlowBuilder
        {
            Running = AppVersion.Parse("1.2.3"),
            VersionText = "1.2.3\n",
        }.Build();

        await flow.Updater.CheckManuallyAsync();
        await flow.Updater.CheckManuallyAsync();
        Assert.Equal([true, false], flow.Source.Counted);
        Assert.Equal("2026-06-15", flow.Store.Read(UpdateStateKeys.LastCountedLocalDate));
    }

    [Fact]
    public async Task AutomaticFailure_StaysSilent()
    {
        using var flow = new FlowBuilder().Build();
        flow.Source.VersionError = new HttpRequestException("offline");

        await flow.Updater.OnAppLaunchedAsync();
        Assert.Equal(1, flow.Source.VersionCalls);
        Assert.Empty(flow.Ui.Messages);
        Assert.Empty(flow.Ui.Prompts);
    }
}
