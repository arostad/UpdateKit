using System.IO;
using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UpdateKit;
using UpdateKit.WinUI;

namespace Sample.WinUI;

public sealed partial class MainWindow : Window
{
    private readonly LaunchOptions _options;
    private readonly SampleSession _session;
    private bool _themeReady;
    private bool _sized;

    public MainWindow(LaunchOptions options)
    {
        InitializeComponent();
        _options = options;
        VersionText.Text = "Version " + SampleHost.Version.ToString();
        ApplyTheme(options.Theme, updateSelector: true);

#if UPDATEKIT_TEST
        var localFolder = Environment.GetEnvironmentVariable("UPDATEKIT_LOCAL_SOURCE");
        IUpdateSource source = !string.IsNullOrWhiteSpace(localFolder) && Directory.Exists(localFolder)
            ? new FolderUpdateSource(localFolder)
            : new LocalUpdateSource(
                options.Prompt ? AppVersion.Parse("2.0.0") : SampleHost.Version,
                advertiseWhatsNew: options.Prompt);
#else
        var source = new LocalUpdateSource(
            options.Prompt ? AppVersion.Parse("2.0.0") : SampleHost.Version,
            advertiseWhatsNew: options.Prompt);
#endif
        _session = new SampleSession(source, options);
        var ui = new WinUiUpdateUi(
            () => (_session.DialogHost ?? Root).XamlRoot,
            DispatcherQueue,
            () => BannerHost,
            UpdateStrings.English,
            SampleHost.DisplayName,
            SampleHost.Version,
            () => ThemeOf(_session.DialogHost ?? Root));
        _session.Ui = ui;
        _session.Updater = new Updater(SampleHost.CreateUpdateConfig(options, source), ui);
        SampleHost.RequestExit = () => DispatcherQueue.TryEnqueue(() => Application.Current.Exit());

        Root.ActualThemeChanged += (_, _) => WindowChrome.ApplyTitleBar(this, Root);
        Root.Loaded += OnLoaded;
        Closed += (_, _) => _session.Updater.Dispose();
    }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        WindowChrome.ApplyTitleBar(this, Root);
        if (Root.XamlRoot is not null)
        {
            Root.XamlRoot.Changed += (_, _) => SizeToContent();
        }

        if (_options.Banner)
        {
            UpdateMarkers.WriteSuccess(SampleHost.SettingsDirectory, SampleHost.Version);
        }

        _session.Updater.NotifyStartupHealthy();
        SizeToContent();
        await RunStartupAsync().ConfigureAwait(true);
    }

    private async Task RunStartupAsync()
    {
        try
        {
            if (_options.About)
            {
                try
                {
                    await ShowAboutAsync().ConfigureAwait(true);
                }
                catch (Exception exception)
                {
                    SampleHost.WriteStartupError(exception);
                }
            }

            if (_options.Prompt)
            {
                await _session.Updater.CheckManuallyAsync().ConfigureAwait(true);
            }
            else if (!_options.WhatsNew)
            {
                await _session.Updater.OnAppLaunchedAsync().ConfigureAwait(true);
            }

            if (_options.WhatsNew)
            {
                await ShowDemoWhatsNewAsync().ConfigureAwait(true);
            }

            if (_options.Progress)
            {
                ShowDemoProgress();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async void OnCheckClick(object sender, RoutedEventArgs args)
    {
        CheckButton.IsEnabled = false;
        try
        {
            await _session.Updater.CheckManuallyAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            CheckButton.IsEnabled = true;
        }
    }

    private async void OnAboutClick(object sender, RoutedEventArgs args)
    {
        AboutButton.IsEnabled = false;
        try
        {
            await ShowAboutAsync().ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            SampleHost.WriteStartupError(exception);
        }
        finally
        {
            AboutButton.IsEnabled = true;
        }
    }

    private Task ShowAboutAsync()
    {
        var about = new AboutWindow(_session, Root, this);
        return about.ShowModalAsync();
    }

    private Task ShowDemoWhatsNewAsync()
    {
        var parsed = WhatsNewParser.Parse(
            Encoding.UTF8.GetBytes(SampleHost.DemoNotes),
            AppVersion.Parse("2.0.0"),
            SampleHost.GitHubRepo,
            null);
        return parsed.Content is null
            ? Task.CompletedTask
            : _session.Ui.ShowWhatsNewAsync(parsed.Content, CancellationToken.None);
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_themeReady || ThemeSelector.SelectedItem is not ComboBoxItem item || item.Tag is not string tag)
        {
            return;
        }

        ApplyTheme(tag switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        }, updateSelector: false);
        SizeToContent();
    }

    private void ApplyTheme(ElementTheme theme, bool updateSelector)
    {
        Root.RequestedTheme = theme;
        if (updateSelector)
        {
            var tag = theme switch
            {
                ElementTheme.Light => "Light",
                ElementTheme.Dark => "Dark",
                _ => "System",
            };
            foreach (var item in ThemeSelector.Items)
            {
                if (item is ComboBoxItem combo && string.Equals(combo.Tag as string, tag, StringComparison.Ordinal))
                {
                    ThemeSelector.SelectedItem = combo;
                    break;
                }
            }

            _themeReady = true;
        }

        WindowChrome.ApplyTitleBar(this, Root);
    }

    private void SizeToContent()
    {
        if (Root.XamlRoot is null)
        {
            return;
        }

        var scale = Root.XamlRoot.RasterizationScale is > 0 and var raster ? raster : 1;
        var work = WindowChrome.WorkArea(this);
        var maxWidth = work.Width / scale;
        var maxHeight = work.Height / scale;
        if (maxWidth <= 1 || maxHeight <= 1)
        {
            return;
        }

        Root.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = Root.DesiredSize.Width;
        var height = Root.DesiredSize.Height;
        if (width < 1 || height < 1)
        {
            return;
        }

        width = Math.Min(width, maxWidth * 0.92);
        height = Math.Min(height, maxHeight * 0.9);
        WindowChrome.ResizeClient(this, width, height, scale);
        if (!_sized)
        {
            _sized = true;
            WindowChrome.CenterInWorkArea(this);
        }
    }

    private IProgressView? _demoProgress;

    private void ShowDemoProgress()
    {
        var cancel = new CancellationTokenSource();
        _demoProgress = _session.Ui.ShowProgress("Downloading update", cancel);
        _demoProgress.Report(4200000, 10000000);
    }

    private static ElementTheme ThemeOf(FrameworkElement element)
    {
        return element.RequestedTheme switch
        {
            ElementTheme.Light => ElementTheme.Light,
            ElementTheme.Dark => ElementTheme.Dark,
            _ => element.ActualTheme,
        };
    }
}

public sealed class SampleSession
{
    internal SampleSession(IUpdateSource source, LaunchOptions options)
    {
        Source = source;
        Options = options;
    }

    internal IUpdateSource Source { get; }

    public LaunchOptions Options { get; }

    public FrameworkElement? DialogHost { get; set; }

    public WinUiUpdateUi Ui { get; set; } = null!;

    public Updater Updater { get; set; } = null!;
}
