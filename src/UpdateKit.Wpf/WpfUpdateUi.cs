using System.IO;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;

namespace UpdateKit.Wpf;

public enum UpdateTheme
{
    System,
    Light,
    Dark,
}

/// <summary>WPF <see cref="IUpdateUi"/>. Prompts and notes are owned modal windows sized to their content.</summary>
public sealed class WpfUpdateUi : IUpdateUi
{
    private readonly Window _owner;
    private readonly Func<Panel?>? _bannerHost;
    private readonly Func<UpdateTheme>? _theme;
    private readonly UpdateStrings _strings;
    private readonly string _displayName;
    private readonly AppVersion _runningVersion;
    private readonly List<WpfModalWindow> _open = new();
    private WpfModalWindow? _current;

    public WpfUpdateUi(
        Window owner,
        string displayName,
        AppVersion runningVersion,
        Func<Panel?>? bannerHost = null,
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
        owner.Closed += (_, _) => SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
    }

    public object? DispatcherTarget => _owner.Dispatcher;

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
            var view = new WpfProgressView(this, title, cancelSource);
            view.Show();
            return (IProgressView)view;
        });
    }

    public Task ShowWhatsNewAsync(WhatsNewContent content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        return OnUi(async () =>
        {
            await ShowNotesAsync(content, cancellationToken).ConfigureAwait(true);
        });
    }

    public void ShowBanner(string text, TimeSpan visibleFor)
    {
        ArgumentNullException.ThrowIfNull(text);
        OnUi(() =>
        {
            ShowBannerCore(text, visibleFor);
            return true;
        });
    }

    public Task ShowMessageAsync(string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        return OnUi(() => ShowMessageCoreAsync(text, cancellationToken));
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

    internal Window OwnerWindow => _owner;

    internal void Track(WpfModalWindow window)
    {
        if (!_open.Contains(window)) _open.Add(window);
    }

    internal void Untrack(WpfModalWindow window) => _open.Remove(window);

    public void ApplyThemeToOpen()
    {
        foreach (var window in _open.ToArray())
        {
            window.ApplyTheme(IsDark());
        }
    }

    private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle or UserPreferenceCategory.Color)
        {
            _owner.Dispatcher.BeginInvoke(ApplyThemeToOpen);
        }
    }

    private async Task<PromptChoice> ShowPromptCoreAsync(
        UpdateOffer offer,
        Func<CancellationToken, Task<WhatsNewFetchResult>>? fetchWhatsNew,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return PromptChoice.Dismissed;

        var body = new StackPanel { Margin = new Thickness(24, 8, 24, 12) };
        body.Children.Add(new TextBlock
        {
            Text = _strings.PromptTitle,
            FontSize = 28,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 12),
        });
        body.Children.Add(new TextBlock
        {
            Text = string.Format(CultureInfo.CurrentCulture, _strings.PromptBody, _displayName, "v" + offer.Version, "v" + _runningVersion),
            TextWrapping = TextWrapping.Wrap,
        });

        var notesHost = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
        Hyperlink? link = null;
        if (offer.HasWhatsNew && fetchWhatsNew is not null)
        {
            link = new Hyperlink(new Run(_strings.WhatsNew));
            var linkText = new TextBlock { Margin = new Thickness(0, 8, 0, 0) };
            linkText.Inlines.Add(link);
            body.Children.Add(linkText);
            body.Children.Add(error);
            body.Children.Add(notesHost);
        }

        var choice = PromptChoice.Later;
        WpfModalWindow? dialog = null;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        if (!offer.Mandatory)
        {
            var later = MakeButton(_strings.Later);
            later.Margin = new Thickness(0, 0, 8, 0);
            later.Click += (_, _) => { choice = PromptChoice.Later; dialog?.Close(); };
            buttons.Children.Add(later);
        }
        var update = MakeButton(_strings.Update, accent: true);
        update.IsDefault = true;
        update.Click += (_, _) => { choice = PromptChoice.Update; dialog?.Close(); };
        buttons.Children.Add(update);

        dialog = new WpfModalWindow(this, _strings.PromptTitle, body, buttons);
        if (link is not null)
        {
            link.Click += async (_, _) =>
            {
                try
                {
                    var result = await fetchWhatsNew!(cancellationToken).ConfigureAwait(true);
                    if (result.Status == WhatsNewFetchStatus.Ok && result.Content is not null)
                    {
                        notesHost.Children.Clear();
                        notesHost.Children.Add(new TextBlock { Text = result.Content.Text, TextWrapping = TextWrapping.Wrap });
                        notesHost.Visibility = Visibility.Visible;
                        error.Visibility = Visibility.Collapsed;
                    }
                    else if (result.Status == WhatsNewFetchStatus.InlineError)
                    {
                        error.Text = result.Message ?? _strings.WhatsNewUnavailable;
                        error.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        link.IsEnabled = false;
                    }
                    dialog.Reflow();
                }
                catch (OperationCanceledException)
                {
                }
            };
        }

        using var reg = cancellationToken.Register(() => _owner.Dispatcher.BeginInvoke(() => dialog.Close()));
        await ShowModalAsync(dialog).ConfigureAwait(true);
        if (cancellationToken.IsCancellationRequested) return PromptChoice.Dismissed;
        if (offer.Mandatory && choice != PromptChoice.Update) return PromptChoice.Dismissed;
        return choice;
    }

    private async Task ShowNotesAsync(WhatsNewContent content, CancellationToken cancellationToken)
    {
        var body = new StackPanel { Margin = new Thickness(24, 8, 24, 12) };
        body.Children.Add(new TextBlock { Text = content.Text, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(content.FullReleaseNotesUrl))
        {
            var link = new Hyperlink(new Run(_strings.FullReleaseNotes));
            var url = content.FullReleaseNotesUrl;
            link.Click += (_, _) => OpenUrl(url);
            var text = new TextBlock { Margin = new Thickness(0, 12, 0, 0) };
            text.Inlines.Add(link);
            body.Children.Add(text);
        }

        WpfModalWindow? dialog = null;
        var close = MakeButton("Close");
        close.IsDefault = true;
        close.IsCancel = true;
        close.Click += (_, _) => dialog?.Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(close);
        dialog = new WpfModalWindow(this, _strings.WhatsNew, body, buttons);
        using var reg = cancellationToken.Register(() => _owner.Dispatcher.BeginInvoke(() => dialog.Close()));
        await ShowModalAsync(dialog).ConfigureAwait(true);
    }

    private async Task ShowMessageCoreAsync(string text, CancellationToken cancellationToken)
    {
        var body = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(24, 16, 24, 12) };
        WpfModalWindow? dialog = null;
        var ok = MakeButton("OK");
        ok.IsDefault = true;
        ok.IsCancel = true;
        ok.Click += (_, _) => dialog?.Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        dialog = new WpfModalWindow(this, _displayName, body, buttons);
        using var reg = cancellationToken.Register(() => _owner.Dispatcher.BeginInvoke(() => dialog.Close()));
        await ShowModalAsync(dialog).ConfigureAwait(true);
    }

    private Task ShowModalAsync(WpfModalWindow dialog)
    {
        if (_current is not null)
        {
            try { _current.Close(); } catch (InvalidOperationException) { }
        }
        _current = dialog;
        dialog.ShowModal();
        if (ReferenceEquals(_current, dialog)) _current = null;
        return Task.CompletedTask;
    }

    private void ShowBannerCore(string text, TimeSpan visibleFor)
    {
        var host = _bannerHost?.Invoke();
        if (host is null) return;
        var dark = IsDark();
        var bar = new Border
        {
            Background = new SolidColorBrush(dark ? Color.FromRgb(40, 60, 40) : Color.FromRgb(223, 246, 221)),
            BorderBrush = new SolidColorBrush(dark ? Color.FromRgb(70, 110, 70) : Color.FromRgb(160, 210, 160)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 8),
            Child = new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(dark ? Color.FromRgb(230, 230, 230) : Color.FromRgb(20, 20, 20)),
            },
        };
        host.Children.Insert(0, bar);
        var timer = new DispatcherTimer { Interval = visibleFor <= TimeSpan.Zero ? TimeSpan.FromSeconds(4) : visibleFor };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(400));
            fade.Completed += (_, _) => host.Children.Remove(bar);
            bar.BeginAnimation(UIElement.OpacityProperty, fade);
        };
        timer.Start();
    }

    internal static Button MakeButton(string text, bool accent = false)
    {
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(16, 6, 16, 6),
            MinWidth = 0,
        };
        if (accent)
        {
            button.Background = new SolidColorBrush(Color.FromRgb(0, 120, 212));
            button.Foreground = Brushes.White;
        }
        return button;
    }

    internal static void OpenUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }

    private T OnUi<T>(Func<T> action)
    {
        if (_owner.Dispatcher.CheckAccess()) return action();
        return _owner.Dispatcher.Invoke(action);
    }

    private Task OnUi(Func<Task> action)
    {
        if (_owner.Dispatcher.CheckAccess()) return action();
        return _owner.Dispatcher.Invoke(action);
    }
}

internal sealed class WpfModalWindow : Window
{
    private readonly WpfUpdateUi _ui;
    private readonly ScrollViewer _scroll;
    private readonly Grid _root;

    public WpfModalWindow(WpfUpdateUi ui, string title, UIElement body, UIElement footer)
    {
        _ui = ui;
        Title = title;
        Owner = ui.OwnerWindow;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStyle = WindowStyle.SingleBorderWindow;

        _scroll = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var footerBorder = new Border
        {
            Child = footer,
            Padding = new Thickness(24, 12, 24, 16),
            BorderThickness = new Thickness(0, 1, 0, 0),
        };
        _root = new Grid();
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_scroll, 0);
        Grid.SetRow(footerBorder, 1);
        _root.Children.Add(_scroll);
        _root.Children.Add(footerBorder);
        Content = _root;
        footerBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(120, 120, 120));
        ApplyTheme(ui.IsDark());
        SourceInitialized += (_, _) => ApplyTitleBar(ui.IsDark());
        Loaded += (_, _) => Reflow();
        Closed += (_, _) => _ui.Untrack(this);
        _ui.Track(this);
    }

    public void ShowModal()
    {
        Reflow();
        ShowDialog();
    }

    public void ApplyTheme(bool dark)
    {
        Background = new SolidColorBrush(dark ? Color.FromRgb(32, 32, 32) : Color.FromRgb(249, 249, 249));
        Foreground = new SolidColorBrush(dark ? Color.FromRgb(255, 255, 255) : Color.FromRgb(28, 28, 28));
        _root.SetValue(TextElement.ForegroundProperty, Foreground);
        ApplyTitleBar(dark);
    }

    public void Reflow()
    {
        var work = WorkAreaDips();
        if (work.Width > 1) MaxWidth = work.Width * 0.9;
        if (work.Height > 1) MaxHeight = work.Height * 0.9;
        SizeToContent = SizeToContent.WidthAndHeight;
        CenterOnOwner();
    }

    private void ApplyTitleBar(bool dark)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0) return;
        var useDark = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, 20, ref useDark, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
    private void CenterOnOwner()
    {
        var owner = Owner;
        if (owner is null || double.IsNaN(Width) && ActualWidth <= 0) return;
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : Height;
        if (width <= 0 || height <= 0 || owner.ActualWidth <= 0) return;
        Left = owner.Left + (owner.ActualWidth - width) / 2;
        Top = owner.Top + (owner.ActualHeight - height) / 2;
    }

    private Size WorkAreaDips()
    {
        var hwnd = new WindowInteropHelper(Owner ?? this).Handle;
        var area = SystemParameters.WorkArea;
        if (hwnd != 0)
        {
            var monitor = MonitorFromWindow(hwnd, 2);
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (monitor != 0 && GetMonitorInfo(monitor, ref info))
            {
                var dpi = GetDpiForWindow(hwnd);
                var scale = dpi > 0 ? dpi / 96.0 : 1;
                return new Size((info.rcWork.Right - info.rcWork.Left) / scale, (info.rcWork.Bottom - info.rcWork.Top) / scale);
            }
        }
        return new Size(area.Width, area.Height);
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(nint monitor, ref MONITORINFO info);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }
}

internal sealed class WpfProgressView : IProgressView
{
    private readonly WpfUpdateUi _ui;
    private readonly CancellationTokenSource _cancel;
    private readonly ProgressBar _bar;
    private readonly TextBlock _status;
    private WpfModalWindow? _window;
    private bool _closed;

    public WpfProgressView(WpfUpdateUi ui, string title, CancellationTokenSource cancel)
    {
        _ui = ui;
        _cancel = cancel;
        _title = title;
        _bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = double.NaN, IsIndeterminate = true };
        _status = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    }

    private readonly string _title;

    public void Show()
    {
        if (_closed || _window is not null) return;
        var body = new StackPanel { Margin = new Thickness(24, 8, 24, 12) };
        body.Children.Add(_status);
        body.Children.Add(_bar);
        var cancel = WpfUpdateUi.MakeButton("Cancel");
        cancel.Click += (_, _) =>
        {
            try { _cancel.Cancel(); } catch (ObjectDisposedException) { }
            _window?.Close();
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        _window = new WpfModalWindow(_ui, _title, body, buttons);
        _window.Show();
    }

    public void Report(long bytesReceived, long? totalBytes = null)
    {
        void Apply()
        {
            if (_closed || _window is null) return;
            if (totalBytes is > 0)
            {
                _bar.IsIndeterminate = false;
                _bar.Value = Math.Clamp(bytesReceived * 100.0 / totalBytes.Value, 0, 100);
                _status.Text = ((int)Math.Round(_bar.Value)).ToString(CultureInfo.CurrentCulture) + "%";
            }
            else
            {
                _bar.IsIndeterminate = true;
            }
        }
        if (_ui.OwnerWindow.Dispatcher.CheckAccess()) Apply();
        else _ui.OwnerWindow.Dispatcher.BeginInvoke(Apply);
    }

    public void Dispose()
    {
        _closed = true;
        var window = _window;
        if (window is null) return;
        if (window.Dispatcher.CheckAccess()) window.Close();
        else window.Dispatcher.BeginInvoke(window.Close);
    }
}
