namespace UpdateKit.Tests;

public class Banner_ShowsOnceAndFades
{
    [Fact]
    public void ShowsAfterHealthyStart_EvenWhenAutomaticChecksAreOff_ThenDeletesTheMarker()
    {
        using var flow = new FlowBuilder
        {
            Automatic = false,
            Running = AppVersion.Parse("1.2.3"),
        }.Build();
        flow.Source.VersionError = new InvalidOperationException("no automatic fetch");
        UpdateMarkers.WriteSuccess(flow.Settings, AppVersion.Parse("1.2.3"));

        flow.Updater.NotifyStartupHealthy();
        var banner = Assert.Single(flow.Ui.Banners);
        Assert.Equal("Updated to v1.2.3", banner.Text);
        Assert.Equal(TimeSpan.FromSeconds(4), banner.VisibleFor);
        Assert.False(File.Exists(Path.Combine(flow.Settings, UpdateMarkers.SuccessFileName)));
        Assert.Equal(AppVersion.Parse("1.2.3"), UpdateMarkers.ReadHealthy(flow.Settings));
        Assert.Equal(0, flow.Source.TotalFetches);

        flow.Updater.NotifyStartupHealthy();
        Assert.Single(flow.Ui.Banners);
    }

    [Fact]
    public void MismatchedMarker_IsDeletedWithNoBanner()
    {
        using var flow = new FlowBuilder
        {
            Automatic = false,
            Running = AppVersion.Parse("1.2.3"),
        }.Build();
        UpdateMarkers.WriteSuccess(flow.Settings, AppVersion.Parse("9.9.9"));

        flow.Updater.NotifyStartupHealthy();
        Assert.Empty(flow.Ui.Banners);
        Assert.False(File.Exists(Path.Combine(flow.Settings, UpdateMarkers.SuccessFileName)));
        Assert.Equal(0, flow.Source.TotalFetches);
    }

    [Fact]
    public void BetaBanner_IncludesTheBetaFlag()
    {
        using var flow = new FlowBuilder
        {
            Automatic = false,
            Running = AppVersion.Parse("1.2.3b"),
        }.Build();
        UpdateMarkers.WriteSuccess(flow.Settings, AppVersion.Parse("1.2.3b"));

        flow.Updater.NotifyStartupHealthy();
        Assert.Equal("Updated to v1.2.3b", Assert.Single(flow.Ui.Banners).Text);
    }
}
