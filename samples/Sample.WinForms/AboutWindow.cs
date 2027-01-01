using UpdateKit;
using System.Runtime.InteropServices;
using UpdateKit.WinForms;

namespace Sample.WinForms;

public sealed class AboutWindow : Form
{
    public AboutWindow(SampleSession session, UpdateTheme theme)
    {
        Text = "About UpdateKit Sample";
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;

        var body = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(28, 22, 28, 12), AutoScroll = true };
        body.Controls.Add(new Label { AutoSize = true, Text = "UpdateKit Sample", Font = new Font(Font.FontFamily, 14, FontStyle.Bold) });
        body.Controls.Add(new Label { AutoSize = true, Text = "Version " + SampleHost.Version, Font = new Font(Font, FontStyle.Bold) });
        body.Controls.Add(Link("GitHub project page", SampleHost.ProjectUrl));
        body.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(520, 0), Text = "A small sample of UpdateKit: the update prompt, download progress, What's new notes, and the success banner." });
        body.Controls.Add(Link("Andy Rostad", SampleHost.AuthorUrl));
        body.Controls.Add(Link("MIT License", SampleHost.LicenseUrl));
        var launch = new CheckBox { AutoSize = true, Text = "Check for updates at launch (recommended)", Checked = SampleSettings.LaunchChecksEnabled };
        launch.CheckedChanged += (_, _) => SampleSettings.LaunchChecksEnabled = launch.Checked;
        body.Controls.Add(launch);
        body.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(520, 0), Text = SampleHost.PrivacyText });

        var footer = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(28, 12, 28, 16) };
        var check = new Button { AutoSize = true, Text = "Check for updates" };
        var close = new Button { AutoSize = true, Text = "Close", DialogResult = DialogResult.Cancel };
        check.Click += async (_, _) => await session.Updater.CheckManuallyAsync();
        close.Click += (_, _) => Close();
        footer.Controls.Add(check);
        footer.Controls.Add(close);
        CancelButton = close;

        var root = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, RowCount = 2 };
        root.Controls.Add(body, 0, 0);
        root.Controls.Add(footer, 0, 1);
        Controls.Add(root);
        HandleCreated += (_, _) =>
        {
            var useDark = theme == UpdateTheme.Dark ? 1 : 0;
            _ = DwmSetWindowAttribute(Handle, 20, ref useDark, sizeof(int));
        };
        Load += (_, _) =>
        {
            var work = Screen.FromControl(this).WorkingArea;
            MaximumSize = new Size((int)(work.Width * 0.9), (int)(work.Height * 0.9));
        };
    }

    private static LinkLabel Link(string text, string url)
    {
        var link = new LinkLabel { AutoSize = true, Text = text };
        link.LinkClicked += (_, _) => SampleHost.Open(url);
        return link;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
