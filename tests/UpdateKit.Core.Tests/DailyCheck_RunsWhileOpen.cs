namespace UpdateKit.Tests;

public class DailyCheck_RunsWhileOpen
{
    [Fact]
    public async Task AutomaticCheck_FiresAgain_AndCountsOncePerLocalDay()
    {
        using var flow = new FlowBuilder
        {
            Running = AppVersion.Parse("1.2.3"),
            VersionText = "1.2.3\n",
            Daily = TimeSpan.FromMilliseconds(40),
        }.Build();

        await flow.Updater.OnAppLaunchedAsync();
        await PromptFlowSupport.WaitUntil(() => flow.Source.VersionCalls >= 2, "daily check");
        var counted = flow.Source.Counted;
        Assert.True(counted[0]);
        Assert.All(counted.Skip(1), value => Assert.False(value));
        Assert.Equal("2026-06-15", flow.Store.Read(UpdateStateKeys.LastCountedLocalDate));
        Assert.Empty(flow.Ui.Prompts);
        Assert.Empty(flow.Ui.Messages);
        Assert.Equal(0, flow.Source.WhatsNewCalls);
    }
}
