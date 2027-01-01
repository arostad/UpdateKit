namespace UpdateKit.Tests;

public class Errors_ShowOnceOnNextLaunch
{
    [Fact]
    public async Task ShowsPlainTextOnce_AndDeletesLegacyPaths()
    {
        var legacyDirectory = TestPaths.NewDirectory();
        var legacy = Path.Combine(legacyDirectory, "old-update-error.txt");
        using var flow = new FlowBuilder
        {
            Automatic = false,
            Legacy = [legacy],
        }.Build();
        flow.Source.VersionError = new InvalidOperationException("no automatic fetch");
        const string primary = "The installer returned an error.\nThe previous version is still in place.";
        UpdateMarkers.WriteError(flow.Settings, primary);
        File.WriteAllText(legacy, "Legacy helper: restore kept C:\\updates\\not-a-path.txt\n");

        await flow.Updater.OnAppLaunchedAsync();
        var message = Assert.Single(flow.Ui.Messages);
        Assert.Equal(
            primary + "\n\nLegacy helper: restore kept C:\\updates\\not-a-path.txt",
            message);
        Assert.DoesNotContain('<', message);
        Assert.False(File.Exists(Path.Combine(flow.Settings, UpdateMarkers.ErrorFileName)));
        Assert.False(File.Exists(legacy));
        Assert.Equal(0, flow.Source.TotalFetches);

        await flow.Updater.OnAppLaunchedAsync();
        Assert.Single(flow.Ui.Messages);
    }
}
