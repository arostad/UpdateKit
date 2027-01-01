using System.Text;
using Microsoft.Win32;
using UpdateKit;
using System.Runtime.InteropServices;
using UpdateKit.WinForms;

namespace Sample.WinForms;

public sealed class MainWindow : Form
{
    private readonly LaunchOptions _options;
    private readonly SampleSession _session;
    private readonly FlowLayoutPanel _banner = new() { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
    private readonly ComboBox _theme = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private UpdateTheme _choice;

    public MainWindow(LaunchOptions options)
    {
        _options = options;
        _choice = options.Theme;
        Text = "UpdateKit Sample";
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;

        var source = new LocalUpdateSource(options.Prompt ? AppVersion.Parse("2.0.0") : SampleHost.Version, options.Prompt);
        _session = new SampleSession(source, options);
        var ui = new WinFormsUpdateUi(this, SampleHost.DisplayName, SampleHost.Version, () => _banner, () => _choice);
        _session.Ui = ui;
        _session.Updater = new Updater(SampleHost.CreateUpdateConfig(options, source), ui);
        SampleHost.RequestExit = () => BeginInvoke(Close);

        var root = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(24) };
        root.Controls.Add(_banner);
        root.Controls.Add(new Label { AutoSize = true, Text = "UpdateKit Sample", Font = new Font(Font.FontFamily, 16, FontStyle.Bold) });
        root.Controls.Add(new Label { AutoSize = true, Text = "Version " + SampleHost.Version });
        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var check = new Button { AutoSize = true, Text = "Check for updates" };
        var about = new Button { AutoSize = true, Text = "About" };
        check.Click += async (_, _) => await _session.Updater.CheckManuallyAsync();
        about.Click += (_, _) => { using var dialog = new AboutWindow(_session, _choice); dialog.ShowDialog(this); };
        _theme.Items.AddRange(["System", "Light", "Dark"]);
        _theme.SelectedItem = _choice.ToString();
        _theme.SelectedIndexChanged += (_, _) =>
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
        actions.Controls.Add(check);
        actions.Controls.Add(about);
        actions.Controls.Add(new Label { AutoSize = true, Text = "Theme", Padding = new Padding(8, 6, 4, 0) });
        actions.Controls.Add(_theme);
        root.Controls.Add(actions);
        Controls.Add(root);
        ApplyTheme();
        HandleCreated += (_, _) => ApplyTitleBar();
        Shown += async (_, _) => await RunStartupAsync();
        FormClosed += (_, _) => _session.Updater.Dispose();
    }

    private void ApplyTitleBar()
    {
        if (!IsHandleCreated) return;
        var useDark = IsDark() ? 1 : 0;
        _ = DwmSetWindowAttribute(Handle, 20, ref useDark, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    private void ApplyTheme()
    {
        var dark = IsDark();
        BackColor = dark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(249, 249, 249);
        ForeColor = dark ? Color.White : Color.FromArgb(28, 28, 28);
        ApplyTitleBar();
        PaintChildren(this, dark);
    }

    private static void PaintChildren(Control parent, bool dark)
    {
        foreach (Control child in parent.Controls)
        {
            if (child is Button or ComboBox)
            {
                child.BackColor = dark ? Color.FromArgb(48, 48, 48) : Color.White;
                child.ForeColor = dark ? Color.White : Color.FromArgb(28, 28, 28);
            }
            else
            {
                child.BackColor = parent.BackColor;
                child.ForeColor = parent.ForeColor;
            }
            PaintChildren(child, dark);
        }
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
        catch (Exception) { return false; }
    }

    private async Task RunStartupAsync()
    {
        try
        {
            if (_options.Banner) UpdateMarkers.WriteSuccess(SampleHost.SettingsDirectory, SampleHost.Version);
            _session.Updater.NotifyStartupHealthy();
            if (_options.About) new AboutWindow(_session, _choice).Show(this);
            if (_options.Prompt) await _session.Updater.CheckManuallyAsync();
            else if (!_options.WhatsNew) await _session.Updater.OnAppLaunchedAsync();
            if (_options.WhatsNew)
            {
                var parsed = WhatsNewParser.Parse(Encoding.UTF8.GetBytes(_session.Source.Notes), AppVersion.Parse("2.0.0"), SampleHost.GitHubRepo, null);
                if (parsed.Content is not null) await _session.Ui.ShowWhatsNewAsync(parsed.Content, CancellationToken.None);
            }
        }
        catch (OperationCanceledException) { }
    }
}

public sealed class SampleSession
{
    internal SampleSession(LocalUpdateSource source, LaunchOptions options) { Source = source; Options = options; }
    internal LocalUpdateSource Source { get; }
    public LaunchOptions Options { get; }
    public WinFormsUpdateUi Ui { get; set; } = null!;
    public Updater Updater { get; set; } = null!;
}
