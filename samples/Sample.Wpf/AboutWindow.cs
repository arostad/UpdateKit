using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using UpdateKit;
using UpdateKit.Wpf;

namespace Sample.Wpf;

public sealed class AboutWindow : Window
{
    private readonly SampleSession _session;

    public AboutWindow(SampleSession session, Window owner, UpdateTheme theme)
    {
        _session = session;
        Title = "About UpdateKit Sample";
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;

        var body = new StackPanel { Margin = new Thickness(28, 22, 28, 16) };
        body.Children.Add(new TextBlock { Text = "UpdateKit Sample", FontWeight = FontWeights.Bold, FontSize = 20, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = "Version " + SampleHost.Version, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(Link("GitHub project page", SampleHost.ProjectUrl));
        body.Children.Add(new TextBlock
        {
            Text = "A small sample of UpdateKit: the update prompt, download progress, What's new notes, and the success banner.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12, 0, 12),
        });
        body.Children.Add(Link("Andy Rostad", SampleHost.AuthorUrl, "App created by "));
        body.Children.Add(Link("MIT License", SampleHost.LicenseUrl, "Released under the "));
        var launch = new CheckBox
        {
            Content = "Check for updates at launch (recommended)",
            IsChecked = SampleSettings.LaunchChecksEnabled,
            Margin = new Thickness(0, 12, 0, 12),
        };
        launch.Checked += (_, _) => SampleSettings.LaunchChecksEnabled = true;
        launch.Unchecked += (_, _) => SampleSettings.LaunchChecksEnabled = false;
        body.Children.Add(launch);
        body.Children.Add(new TextBlock { Text = SampleHost.PrivacyText, TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });

        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var footer = new DockPanel { Margin = new Thickness(28, 12, 28, 16) };
        var check = new Button { Content = "Check for updates", Padding = new Thickness(12, 6, 12, 6) };
        var close = new Button { Content = "Close", Padding = new Thickness(12, 6, 12, 6), IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        check.Click += async (_, _) => await _session.Updater.CheckManuallyAsync();
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        footer.Children.Add(close);
        footer.Children.Add(check);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(footer, 1);
        root.Children.Add(scroll);
        root.Children.Add(footer);
        Content = root;

        var dark = theme == UpdateTheme.Dark || (theme == UpdateTheme.System && owner is MainWindow main && IsOwnerDark(main));
        Background = new SolidColorBrush(dark ? Color.FromRgb(32, 32, 32) : Color.FromRgb(249, 249, 249));
        Foreground = new SolidColorBrush(dark ? Colors.White : Color.FromRgb(28, 28, 28));
        Loaded += (_, _) =>
        {
            MaxWidth = SystemParameters.WorkArea.Width * 0.9;
            MaxHeight = SystemParameters.WorkArea.Height * 0.9;
        };
    }

    private static bool IsOwnerDark(MainWindow main)
    {
        return main.Background is SolidColorBrush brush && brush.Color.R < 80;
    }

    private static TextBlock Link(string label, string url, string prefix = "")
    {
        var link = new Hyperlink(new Run(label));
        link.Click += (_, _) => SampleHost.Open(url);
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
        if (prefix.Length > 0) text.Inlines.Add(new Run(prefix));
        text.Inlines.Add(link);
        return text;
    }
}
