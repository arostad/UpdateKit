namespace UpdateKit.Tests;

public class Privacy_OptOutSkipsAllFetches
{
    [Fact]
    public async Task AutomaticOff_MakesNoSourceCalls_ManualCheckStillWorks()
    {
        using var flow = new FlowBuilder
        {
            Automatic = false,
            VersionText = "2.0.0\nwhatsnew=1\n",
        }.Build();
        flow.Source.WhatsNewStatus = 200;
        flow.Source.WhatsNewBody = "2.0.0\nNotes\n"u8.ToArray();
        flow.Source.ManifestStatus = 200;
        flow.Source.ManifestBody = PromptFlowSupport.Manifest("2.0.0", null);

        await flow.Updater.OnAppLaunchedAsync();
        Assert.Equal(0, flow.Source.VersionCalls);
        Assert.Equal(0, flow.Source.ManifestCalls);
        Assert.Equal(0, flow.Source.SignatureCalls);
        Assert.Equal(0, flow.Source.WhatsNewCalls);
        Assert.Equal(0, flow.Source.DownloadCalls);
        Assert.Equal(0, flow.Source.TotalFetches);
        Assert.Empty(flow.Ui.Prompts);

        var result = await flow.Updater.CheckManuallyAsync();
        Assert.Equal(ManualCheckStatus.UpdateAvailable, result.Status);
        Assert.True(flow.Source.VersionCalls >= 1);
        Assert.True(flow.Source.ManifestCalls >= 1);
        Assert.Equal(0, flow.Source.WhatsNewCalls);
        Assert.Equal(AppVersion.Parse("2.0.0"), result.Offer!.Version);
        Assert.True(result.Offer.HasWhatsNew);
    }
}
