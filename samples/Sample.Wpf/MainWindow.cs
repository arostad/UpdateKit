using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using UpdateKit;
using UpdateKit.Wpf;

namespace Sample.Wpf;

public sealed class MainWindow : Window
{
    private readonly LaunchOptions _options;
    private readonly SampleSession _session;
    private readonly StackPanel _banner = new();
    private readonly TextBlock _version = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox _theme = new();
    private readonly Grid _root = new();
    private UpdateTheme _choice;

    public MainWindow(LaunchOptions options)
    {
        _options = options;
        _choice = options.Theme;
        Title = "UpdateKit Sample";
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var source = new LocalUpdateSource(options.Prompt ? AppVersion.Parse("2.0.0") : SampleHost.Version, options.Prompt);
        _session = new SampleSession(source, options);
        var ui = new WpfUpdateUi(this, SampleHost.DisplayName, SampleHost.Version, () => _banner, () => _choice);
        _session.Ui = ui;
        _session.Updater = new Updater(SampleHost.CreateUpdateConfig(options, source), ui);
        SampleHost.RequestExit = () => Dispatcher.BeginInvoke(Close);

        _root.Margin = new Thickness(24);
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_banner, 0);
        var heading = new TextBlock { Text = "UpdateKit Sample", FontWeight = FontWeights.Bold, FontSize = 22, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        Grid.SetRow(heading, 1);
        _version.Text = "Version " + SampleHost.Version;
        _version.Margin = new Thickness(0, 0, 0, 12);
        Grid.SetRow(_version, 2);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        var check = new Button { Content = "Check for updates", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
        var about = new Button { Content = "About", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 16, 0) };
        check.Click += async (_, _) => await _session.Updater.CheckManuallyAsync();
        about.Click += (_, _) => new AboutWindow(_session, this, _choice).ShowDialog();
        _theme.Items.Add("System");
        _theme.Items.Add("Light");
        _theme.Items.Add("Dark");
        _theme.SelectedItem = _choice.ToString();
        _theme.SelectionChanged += (_, _) =>
        {
            _choice = (_theme.SelectedItem as string) switch
            {
                "Light" => UpdateTheme.Light,
                "Dark" => UpdateTheme.Dark,
                _ => UpdateTheme.System,
            };
            ApplyTheme();
            ui.ApplyThemeToOpen();
        };
        actions.Children.Add(check);
        actions.Children.Add(about);
        actions.Children.Add(new TextBlock { Text = "Theme", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        actions.Children.Add(_theme);
        Grid.SetRow(actions, 3);
        _root.Children.Add(_banner);
        _root.Children.Add(heading);
        _root.Children.Add(_version);
        _root.Children.Add(actions);
        Content = _root;
        ApplyTheme();
        Loaded += async (_, _) => await RunStartupAsync();
        Closed += (_, _) => _session.Updater.Dispose();
    }

    internal void ApplyTheme()
    {
        var dark = IsDark();
        Background = new SolidColorBrush(dark ? Color.FromRgb(32, 32, 32) : Color.FromRgb(249, 249, 249));
        Foreground = new SolidColorBrush(dark ? Colors.White : Color.FromRgb(28, 28, 28));
    }

    private bool IsDark()
    {
        if (_choice == UpdateTheme.Dark) return true;
        if (_choice == UpdateTheme.Light) return false;
        try
        {
            var value = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            return value is int light && light == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private async Task RunStartupAsync()
    {
        try
        {
            if (_options.Banner) UpdateMarkers.WriteSuccess(SampleHost.SettingsDirectory, SampleHost.Version);
            _session.Updater.NotifyStartupHealthy();
            if (_options.About) new AboutWindow(_session, this, _choice).Show();
            if (_options.Prompt) await _session.Updater.CheckManuallyAsync();
            else if (!_options.WhatsNew) await _session.Updater.OnAppLaunchedAsync();
            if (_options.WhatsNew)
            {
                var parsed = WhatsNewParser.Parse(Encoding.UTF8.GetBytes(_session.Source.Notes), AppVersion.Parse("2.0.0"), SampleHost.GitHubRepo, null);
                if (parsed.Content is not null) await _session.Ui.ShowWhatsNewAsync(parsed.Content, CancellationToken.None);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}

public sealed class SampleSession
{
    internal SampleSession(LocalUpdateSource source, LaunchOptions options)
    {
        Source = source;
        Options = options;
    }
    internal LocalUpdateSource Source { get; }
    public LaunchOptions Options { get; }
    public WpfUpdateUi Ui { get; set; } = null!;
    public Updater Updater { get; set; } = null!;
}
