using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace UpdateKit.WinForms;

public enum UpdateTheme
{
    System,
    Light,
    Dark,
}

/// <summary>WinForms <see cref="IUpdateUi"/>. Prompts and notes are owned modal forms sized to their content.</summary>
public sealed class WinFormsUpdateUi : IUpdateUi
{
    private readonly Form _owner;
    private readonly Func<Control?>? _bannerHost;
    private readonly Func<UpdateTheme>? _theme;
    private readonly UpdateStrings _strings;
    private readonly string _displayName;
    private readonly AppVersion _runningVersion;
    private readonly List<ModalForm> _open = new();

    public WinFormsUpdateUi(
        Form owner,
        string displayName,
        AppVersion runningVersion,
        Func<Control?>? bannerHost = null,
        Func<UpdateTheme>? theme = null,
        UpdateStrings? strings = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        _owner = owner;
        _displayName = displayName;
        _runningVersion = runningVersion;
        _bannerHost = bannerHost;
        _theme = theme;
        _strings = strings ?? UpdateStrings.English;
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        owner.FormClosed += (_, _) => SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
    }

    public object? DispatcherTarget => _owner;

    public Task<PromptChoice> ShowPromptAsync(
        UpdateOffer offer,
        Func<CancellationToken, Task<WhatsNewFetchResult>>? fetchWhatsNew,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(offer);
        return OnUi(() => ShowPromptCoreAsync(offer, fetchWhatsNew, cancellationToken));
    }

    public IProgressView ShowProgress(string title, CancellationTokenSource cancelSource)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(cancelSource);
        return OnUi(() =>
        {
            var view = new ProgressFormView(this, title, cancelSource);
            view.Show();
            return (IProgressView)view;
        });
    }

    public Task ShowWhatsNewAsync(WhatsNewContent content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        return OnUi(() => ShowNotesAsync(content, cancellationToken));
    }

    public void ShowBanner(string text, TimeSpan visibleFor)
    {
        ArgumentNullException.ThrowIfNull(text);
        OnUi(() => { ShowBannerCore(text, visibleFor); return true; });
    }

    public Task ShowMessageAsync(string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        return OnUi(() => ShowMessageCoreAsync(text, cancellationToken));
    }

    public void ApplyThemeToOpen()
    {
        foreach (var form in _open.ToArray()) form.ApplyTheme(IsDark());
    }

    internal bool IsDark()
    {
        var choice = _theme?.Invoke() ?? UpdateTheme.System;
        if (choice == UpdateTheme.Dark) return true;
        if (choice == UpdateTheme.Light) return false;
        try
        {
            var value = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            return value is int light && light == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal Form OwnerForm => _owner;
    internal void Track(ModalForm form) { if (!_open.Contains(form)) _open.Add(form); }
    internal void Untrack(ModalForm form) => _open.Remove(form);

    private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle or UserPreferenceCategory.Color)
        {
            if (_owner.IsHandleCreated) _owner.BeginInvoke(ApplyThemeToOpen);
        }
    }

    private async Task<PromptChoice> ShowPromptCoreAsync(UpdateOffer offer, Func<CancellationToken, Task<WhatsNewFetchResult>>? fetchWhatsNew, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return PromptChoice.Dismissed;
        var body = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Padding = new Padding(24, 8, 24, 12) };
        var heading = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(520, 0),
            Text = _strings.PromptTitle,
            Margin = new Padding(3, 4, 3, 8),
        };
        heading.Font = new Font(heading.Font.FontFamily, 20f, FontStyle.Regular, GraphicsUnit.Point);
        body.Controls.Add(heading);
        body.Controls.Add(new Label
        {
            AutoSize = true,
            MaximumSize = new Size(520, 0),
            Text = string.Format(CultureInfo.CurrentCulture, _strings.PromptBody, _displayName, "v" + offer.Version, "v" + _runningVersion),
        });
        var notes = new Label { AutoSize = true, MaximumSize = new Size(520, 0), Visible = false };
        var error = new Label { AutoSize = true, MaximumSize = new Size(520, 0), Visible = false };
        LinkLabel? link = null;
        if (offer.HasWhatsNew && fetchWhatsNew is not null)
        {
            link = new LinkLabel { AutoSize = true, Text = _strings.WhatsNew };
            body.Controls.Add(link);
            body.Controls.Add(error);
            body.Controls.Add(notes);
        }

        var choice = PromptChoice.Later;
        ModalForm? dialog = null;
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        var update = MakeButton(_strings.Update, accent: true);
        update.Click += (_, _) => { choice = PromptChoice.Update; dialog?.Close(); };
        buttons.Controls.Add(update);
        if (!offer.Mandatory)
        {
            var later = MakeButton(_strings.Later);
            later.Click += (_, _) => { choice = PromptChoice.Later; dialog?.Close(); };
            buttons.Controls.Add(later);
        }
        dialog = new ModalForm(this, _strings.PromptTitle, body, buttons);
        dialog.AcceptButton = update;
        if (link is not null)
        {
            link.LinkClicked += async (_, _) =>
            {
                try
                {
                    var result = await fetchWhatsNew!(cancellationToken).ConfigureAwait(true);
                    if (result.Status == WhatsNewFetchStatus.Ok && result.Content is not null)
                    {
                        notes.Text = result.Content.Text;
                        notes.Visible = true;
                        error.Visible = false;
                    }
                    else if (result.Status == WhatsNewFetchStatus.InlineError)
                    {
                        error.Text = result.Message ?? _strings.WhatsNewUnavailable;
                        error.Visible = true;
                    }
                    dialog.Reflow();
                }
                catch (OperationCanceledException) { }
            };
        }
        using var reg = cancellationToken.Register(() => { if (_owner.IsHandleCreated) _owner.BeginInvoke(() => dialog.Close()); });
        dialog.ShowModal();
        if (cancellationToken.IsCancellationRequested) return PromptChoice.Dismissed;
        if (offer.Mandatory && choice != PromptChoice.Update) return PromptChoice.Dismissed;
        return choice;
    }

    private Task ShowNotesAsync(WhatsNewContent content, CancellationToken cancellationToken)
    {
        var body = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Padding = new Padding(24, 8, 24, 12) };
        body.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(520, 0), Text = content.Text });
        if (!string.IsNullOrWhiteSpace(content.FullReleaseNotesUrl))
        {
            var link = new LinkLabel { AutoSize = true, Text = _strings.FullReleaseNotes };
            var url = content.FullReleaseNotesUrl;
            link.LinkClicked += (_, _) => OpenUrl(url);
            body.Controls.Add(link);
        }
        ModalForm? dialog = null;
        var close = MakeButton("Close");
        close.Click += (_, _) => dialog?.Close();
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.Add(close);
        dialog = new ModalForm(this, _strings.WhatsNew, body, buttons);
        dialog.AcceptButton = close;
        dialog.CancelButton = close;
        using var reg = cancellationToken.Register(() => { if (_owner.IsHandleCreated) _owner.BeginInvoke(() => dialog.Close()); });
        dialog.ShowModal();
        return Task.CompletedTask;
    }

    private Task ShowMessageCoreAsync(string text, CancellationToken cancellationToken)
    {
        var body = new Label { AutoSize = true, MaximumSize = new Size(520, 0), Text = text, Padding = new Padding(24, 16, 24, 12) };
        ModalForm? dialog = null;
        var ok = MakeButton("OK");
        ok.Click += (_, _) => dialog?.Close();
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.Add(ok);
        dialog = new ModalForm(this, _displayName, body, buttons);
        dialog.AcceptButton = ok;
        dialog.CancelButton = ok;
        using var reg = cancellationToken.Register(() => { if (_owner.IsHandleCreated) _owner.BeginInvoke(() => dialog.Close()); });
        dialog.ShowModal();
        return Task.CompletedTask;
    }

    private void ShowBannerCore(string text, TimeSpan visibleFor)
    {
        var host = _bannerHost?.Invoke();
        if (host is null) return;
        var dark = IsDark();
        var bar = new Label
        {
            AutoSize = true,
            Text = text,
            Padding = new Padding(14, 10, 14, 10),
            BackColor = dark ? Color.FromArgb(40, 60, 40) : Color.FromArgb(223, 246, 221),
            ForeColor = dark ? Color.FromArgb(230, 230, 230) : Color.FromArgb(20, 20, 20),
        };
        host.Controls.Add(bar);
        host.Controls.SetChildIndex(bar, 0);
        var timer = new System.Windows.Forms.Timer { Interval = (int)Math.Clamp((visibleFor <= TimeSpan.Zero ? TimeSpan.FromSeconds(4) : visibleFor).TotalMilliseconds, 1, int.MaxValue) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            timer.Dispose();
            host.Controls.Remove(bar);
            bar.Dispose();
        };
        timer.Start();
    }

    internal static Button MakeButton(string text, bool accent = false)
    {
        var button = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12, 4, 12, 4), FlatStyle = FlatStyle.System };
        if (accent)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.BackColor = Color.FromArgb(0, 120, 212);
            button.ForeColor = Color.White;
        }
        return button;
    }

    internal static void OpenUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private T OnUi<T>(Func<T> action)
    {
        if (!_owner.InvokeRequired) return action();
        return (T)_owner.Invoke(action);
    }

    private Task<T> OnUi<T>(Func<Task<T>> action)
    {
        if (!_owner.InvokeRequired) return action();
        return (Task<T>)_owner.Invoke(action)!;
    }

    private Task OnUi(Func<Task> action)
    {
        if (!_owner.InvokeRequired) return action();
        return (Task)_owner.Invoke(action)!;
    }
}

internal sealed class ModalForm : Form
{
    private readonly WinFormsUpdateUi _ui;
    private readonly Panel _scroll;
    private readonly Control _body;
    private readonly Control _footer;
    private readonly TableLayoutPanel _root;

    public ModalForm(WinFormsUpdateUi ui, string title, Control body, Control footer)
    {
        _ui = ui;
        _body = body;
        _footer = footer;
        Text = title;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowIcon = false;

        _scroll = new Panel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            AutoScroll = false,
            Margin = Padding.Empty,
        };
        body.Margin = Padding.Empty;
        _scroll.Controls.Add(body);

        footer.Margin = Padding.Empty;
        footer.Anchor = AnchorStyles.Right | AnchorStyles.Top;
        footer.Padding = new Padding(24, 12, 24, 16);

        _root = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 3,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        _root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var header = new Panel { AutoSize = true, Height = 0, Margin = Padding.Empty, Visible = false };
        _root.Controls.Add(header, 0, 0);
        _root.Controls.Add(_scroll, 0, 1);
        _root.Controls.Add(footer, 0, 2);
        Controls.Add(_root);
        ApplyTheme(ui.IsDark());
        _ui.Track(this);
        FormClosed += (_, _) => _ui.Untrack(this);
        Load += (_, _) => Reflow();
        Shown += (_, _) => Reflow();
    }

    public void ShowModal()
    {
        Reflow();
        ShowDialog(_ui.OwnerForm);
    }

    public void ApplyTheme(bool dark)
    {
        BackColor = dark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(249, 249, 249);
        ForeColor = dark ? Color.White : Color.FromArgb(28, 28, 28);
        ApplyColors(this, dark);
        if (IsHandleCreated)
        {
            ApplyTitleBar(dark);
            ApplyScrollTheme(dark);
        }
    }

    private static void ApplyColors(Control parent, bool dark)
    {
        foreach (Control child in parent.Controls)
        {
            if (child is Button button && button.FlatStyle == FlatStyle.Flat)
            {
                button.BackColor = Color.FromArgb(0, 120, 212);
                button.ForeColor = Color.White;
            }
            else if (child is LinkLabel link)
            {
                link.LinkColor = dark ? Color.FromArgb(96, 180, 255) : Color.FromArgb(0, 90, 180);
                link.BackColor = Color.Transparent;
            }
            else
            {
                child.BackColor = parent.BackColor;
                child.ForeColor = parent.ForeColor;
            }
            ApplyColors(child, dark);
        }
    }

    public void Reflow()
    {
        var work = Screen.FromControl(_ui.OwnerForm).WorkingArea;
        var maxWidth = Math.Max(1, (int)(work.Width * 0.9));
        var maxHeight = Math.Max(1, (int)(work.Height * 0.9));
        MaximumSize = new Size(maxWidth, maxHeight);

        _scroll.MaximumSize = Size.Empty;
        _scroll.AutoScroll = false;
        _body.MaximumSize = Size.Empty;
        var preferred = _body.PreferredSize;
        var footerHeight = _footer.PreferredSize.Height;
        var chrome = Height - ClientSize.Height;
        var bodyCap = Math.Max(1, maxHeight - footerHeight - Math.Max(0, chrome));
        if (preferred.Height > bodyCap)
        {
            _scroll.AutoScroll = true;
            _scroll.MaximumSize = new Size(0, bodyCap);
            _scroll.AutoScrollMinSize = preferred;
        }
        else
        {
            _scroll.AutoScrollMinSize = Size.Empty;
        }

        AutoSize = true;
        PerformLayout();

        var owner = _ui.OwnerForm;
        if (owner.IsHandleCreated && IsHandleCreated)
        {
            Left = owner.Left + (owner.Width - Width) / 2;
            Top = owner.Top + (owner.Height - Height) / 2;
        }

        var dark = _ui.IsDark();
        ApplyTitleBar(dark);
        ApplyScrollTheme(dark);
    }

    private void ApplyTitleBar(bool dark)
    {
        if (!IsHandleCreated) return;
        var useDark = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(Handle, 20, ref useDark, sizeof(int));
    }

    private void ApplyScrollTheme(bool dark)
    {
        if (!_scroll.IsHandleCreated) return;
        var theme = dark ? "DarkMode_Explorer" : "Explorer";
        _ = SetWindowTheme(_scroll.Handle, theme, null);
        foreach (Control child in _scroll.Controls)
        {
            if (child.IsHandleCreated) _ = SetWindowTheme(child.Handle, theme, null);
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(nint hwnd, string pszSubAppName, string? pszSubIdList);
}
internal sealed class ProgressFormView : IProgressView
{
    private readonly WinFormsUpdateUi _ui;
    private readonly CancellationTokenSource _cancel;
    private readonly string _title;
    private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 100, Style = ProgressBarStyle.Marquee, Width = 280 };
    private readonly Label _status;
    private ModalForm? _form;

    public ProgressFormView(WinFormsUpdateUi ui, string title, CancellationTokenSource cancel)
    {
        _ui = ui;
        _title = title;
        _cancel = cancel;
        _status = new Label { AutoSize = true, Text = title };
    }

    public void Show()
    {
        if (_form is not null) return;
        var body = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Padding = new Padding(24, 8, 24, 12) };
        body.Controls.Add(_status);
        body.Controls.Add(_bar);
        var cancel = WinFormsUpdateUi.MakeButton("Cancel");
        cancel.Click += (_, _) =>
        {
            try { _cancel.Cancel(); } catch (ObjectDisposedException) { }
            _form?.Close();
        };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.Add(cancel);
        _form = new ModalForm(_ui, _title, body, buttons);
        _form.Show(_ui.OwnerForm);
    }

    public void Report(long bytesReceived, long? totalBytes = null)
    {
        void Apply()
        {
            if (_form is null || _form.IsDisposed) return;
            if (totalBytes is > 0)
            {
                _bar.Style = ProgressBarStyle.Continuous;
                _bar.Value = (int)Math.Clamp(bytesReceived * 100.0 / totalBytes.Value, 0, 100);
                _status.Text = _bar.Value.ToString(CultureInfo.CurrentCulture) + "%";
            }
        }
        if (_ui.OwnerForm.InvokeRequired) _ui.OwnerForm.BeginInvoke(Apply);
        else Apply();
    }

    public void Dispose()
    {
        var form = _form;
        if (form is null || form.IsDisposed) return;
        if (form.InvokeRequired) form.BeginInvoke(form.Close);
        else form.Close();
    }
}
