namespace UpdateKit.Tests;

public class Later_SnoozesUntilLaunchOr24h
{
    [Fact]
    public async Task WhileOpen_DailyCheckSkipsPromptUntil24Hours()
    {
        using var flow = new FlowBuilder
        {
            Daily = TimeSpan.FromMilliseconds(30),
        }.Build();
        flow.Ui.Choose = static _ => PromptChoice.Later;
        var start = flow.Clock.Utc;

        await flow.Updater.OnAppLaunchedAsync();
        Assert.Equal(1, flow.Ui.PromptCount);
        Assert.NotNull(flow.Store.Read(UpdateStateKeys.LaterSnoozeTime));

        await PromptFlowSupport.WaitUntil(
            () => flow.Source.VersionCalls >= 2 && flow.Ui.PromptCount == 1,
            "snoozed daily check");

        var afterSnooze = flow.Source.VersionCalls;
        flow.Clock.Utc = start.AddHours(23);
        await PromptFlowSupport.WaitUntil(() => flow.Source.VersionCalls > afterSnooze, "check inside 23h");
        Assert.Equal(1, flow.Ui.PromptCount);

        flow.Clock.Utc = start.AddHours(24);
        await PromptFlowSupport.WaitUntil(() => flow.Ui.PromptCount >= 2, "prompt after 24h");
    }

    [Fact]
    public async Task NewLaunch_ClearsSnoozeAndShowsAgain()
    {
        using var flow = new FlowBuilder().Build();
        var seen = 0;
        flow.Ui.Choose = _ => ++seen == 1 ? PromptChoice.Later : PromptChoice.Dismissed;
        LaterSnooze.Record(flow.Store, flow.Clock.Utc);

        await flow.Updater.OnAppLaunchedAsync();
        Assert.Equal(1, flow.Ui.PromptCount);
        Assert.NotNull(flow.Store.Read(UpdateStateKeys.LaterSnoozeTime));

        using var second = new Updater(flow.Config, flow.Ui);
        await second.OnAppLaunchedAsync();
        Assert.Equal(2, flow.Ui.PromptCount);
        Assert.Null(flow.Store.Read(UpdateStateKeys.LaterSnoozeTime));
    }

    [Fact]
    public async Task ManualCheck_IgnoresSnooze()
    {
        using var flow = new FlowBuilder().Build();
        flow.Ui.Choose = static _ => PromptChoice.Later;
        await flow.Updater.OnAppLaunchedAsync();
        Assert.Equal(1, flow.Ui.PromptCount);

        var result = await flow.Updater.CheckManuallyAsync();
        Assert.Equal(ManualCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal(2, flow.Ui.PromptCount);
    }

    [Fact]
    public async Task MandatoryUpdate_BypassesSnooze()
    {
        using var flow = new FlowBuilder
        {
            Daily = TimeSpan.FromMilliseconds(30),
        }.Build();
        var phase = 0;
        flow.Ui.Choose = offer =>
        {
            if (phase == 0)
            {
                phase = 1;
                flow.Source.VersionText = "3.0.0\nmin=3.0.0\n";
                Assert.Contains(PromptChoice.Later, PromptFlowSupport.ChoicesFor(offer));
                return PromptChoice.Later;
            }

            Assert.True(offer.Mandatory);
            Assert.DoesNotContain(PromptChoice.Later, PromptFlowSupport.ChoicesFor(offer));
            return PromptChoice.Dismissed;
        };

        await flow.Updater.OnAppLaunchedAsync();
        await PromptFlowSupport.WaitUntil(() => flow.Ui.PromptCount >= 2, "mandatory prompt during snooze");
        Assert.True(flow.Ui.Prompts[1].Mandatory);
    }
}
