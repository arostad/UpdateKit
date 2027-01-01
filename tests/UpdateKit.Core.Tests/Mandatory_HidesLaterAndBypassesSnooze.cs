namespace UpdateKit.Tests;

public class Mandatory_HidesLaterAndBypassesSnooze
{
    [Fact]
    public async Task MandatoryOffer_OmitsLater_AndShowsDuringSnooze()
    {
        using var flow = new FlowBuilder
        {
            Daily = TimeSpan.FromMilliseconds(30),
            VersionText = "2.0.0\n",
        }.Build();
        var phase = 0;
        flow.Ui.Choose = offer =>
        {
            if (phase == 0)
            {
                phase = 1;
                Assert.False(offer.Mandatory);
                Assert.Contains(PromptChoice.Later, PromptFlowSupport.ChoicesFor(offer));
                flow.Source.VersionText = "3.0.0\nmin=2.0.0\n";
                return PromptChoice.Later;
            }

            Assert.True(offer.Mandatory);
            Assert.DoesNotContain(PromptChoice.Later, PromptFlowSupport.ChoicesFor(offer));
            return PromptChoice.Later;
        };

        await flow.Updater.OnAppLaunchedAsync();
        await PromptFlowSupport.WaitUntil(() => flow.Ui.PromptCount >= 2, "mandatory prompt");
        Assert.True(flow.Ui.Prompts[1].Mandatory);
        Assert.NotNull(flow.Store.Read(UpdateStateKeys.LaterSnoozeTime));

        flow.Dispose();
        using var ignored = new FlowBuilder
        {
            VersionText = "3.0.0\nmin=3.0.0\n",
        }.Build();
        LaterSnooze.Record(ignored.Store, ignored.Clock.Utc);
        ignored.Ui.Choose = offer =>
        {
            Assert.True(offer.Mandatory);
            return PromptChoice.Later;
        };
        await ignored.Updater.OnAppLaunchedAsync();
        Assert.Equal(1, ignored.Ui.PromptCount);
        Assert.Null(ignored.Store.Read(UpdateStateKeys.LaterSnoozeTime));
    }
}
