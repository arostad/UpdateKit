using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace UpdateKit.WinUI;

/// <summary>
/// WinUI 3 <see cref="IUpdateUi"/>. Every method runs on <see cref="DispatcherQueue"/>.
/// Prompts, progress, notes, and messages are owned modal windows sized to their content.
/// The banner is an <see cref="InfoBar"/>. Nothing here chooses an update.
/// </summary>
public sealed class WinUiUpdateUi : IUpdateUi
{
    private static readonly TimeSpan FadeDuration = TimeSpan.FromMilliseconds(400);

    private static readonly TimeSpan MaxDelaySlice = TimeSpan.FromMilliseconds(int.MaxValue);

    private readonly DispatcherQueue _dispatcher;
    private readonly Func<XamlRoot?> _xamlRoot;
    private readonly Func<Panel?>? _bannerHost;
    private readonly Func<ElementTheme>? _theme;
    private readonly UpdateStrings _strings;
    private readonly string _displayName;
    private readonly AppVersion _runningVersion;
    private readonly Window? _window;
    private Panel? _overlayHost;
    private ModalContentWindow? _current;
    private readonly HashSet<FrameworkElement> _themeWatched = new();

    public WinUiUpdateUi(
        Window window,
        string displayName,
        AppVersion runningVersion,
        UpdateStrings? strings = null,
        Func<Panel?>? bannerHost = null,
        Func<ElementTheme>? themeProvider = null)
        : this(
            XamlRootOf(window),
            window.DispatcherQueue,
            bannerHost,
            strings ?? UpdateStrings.English,
            displayName,
            runningVersion,
            themeProvider ?? (() => ThemeOf(window.Content as FrameworkElement)),
            window)
    {
    }

    public WinUiUpdateUi(
        Func<XamlRoot?> xamlRoot,
        DispatcherQueue dispatcher,
        Func<Panel?>? bannerHost,
        UpdateStrings strings,
        string displayName,
        AppVersion runningVersion,
        Func<ElementTheme>? themeProvider = null)
        : this(xamlRoot, dispatcher, bannerHost, strings, displayName, runningVersion, themeProvider, null)
    {
    }

    private WinUiUpdateUi(
        Func<XamlRoot?> xamlRoot,
        DispatcherQueue dispatcher,
        Func<Panel?>? bannerHost,
        UpdateStrings strings,
        string displayName,
        AppVersion runningVersion,
        Func<ElementTheme>? themeProvider,
        Window? window)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        _xamlRoot = xamlRoot;
        _dispatcher = dispatcher;
        _bannerHost = bannerHost;
        _strings = strings;
        _displayName = displayName;
        _runningVersion = runningVersion;
        _theme = themeProvider;
        _window = window;
    }

    public object? DispatcherTarget => _dispatcher;

    public Task<PromptChoice> ShowPromptAsync(
        UpdateOffer offer,
        Func<CancellationToken, Task<WhatsNewFetchResult>>? fetchWhatsNew,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(offer);
        return InvokeAsync(() => ShowPromptCoreAsync(offer, fetchWhatsNew, cancellationToken));
    }

    public IProgressView ShowProgress(string title, CancellationTokenSource cancelSource)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(cancelSource);
        return Invoke(() => ShowProgressCore(title, cancelSource));
    }

    public Task ShowWhatsNewAsync(WhatsNewContent content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        return InvokeAsync(async () =>
        {
            await ShowNotesWindowAsync(_strings.WhatsNew, content, cancellationToken).ConfigureAwait(true);
        });
    }

    public void ShowBanner(string text, TimeSpan visibleFor)
    {
        ArgumentNullException.ThrowIfNull(text);
        Invoke(() =>
        {
            ShowBannerCore(text, visibleFor);
            return true;
        });
    }

    public Task ShowMessageAsync(string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        return InvokeAsync(() => ShowMessageCoreAsync(text, cancellationToken));
    }

    private async Task<PromptChoice> ShowPromptCoreAsync(
        UpdateOffer offer,
        Func<CancellationToken, Task<WhatsNewFetchResult>>? fetchWhatsNew,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return PromptChoice.Dismissed;
        }

        var root = await WaitForRootAsync(cancellationToken).ConfigureAwait(true);
        if (root is null || cancellationToken.IsCancellationRequested)
        {
            return PromptChoice.Dismissed;
        }

        var body = string.Format(
            CultureInfo.InvariantCulture,
            _strings.PromptBody,
            _displayName,
            "v" + offer.Version.ToString(),
            "v" + _runningVersion.ToString());

        var stack = new StackPanel
        {
            Spacing = 12,
            Margin = new Thickness(24, 0, 24, 12),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        stack.Children.Add(new TextBlock
        {
            Text = body,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.None,
        });

        ModalContentWindow? dialog = null;
        if (offer.HasWhatsNew && fetchWhatsNew is not null)
        {
            var link = new HyperlinkButton
            {
                Content = _strings.WhatsNew,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            var error = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.None,
                Visibility = Visibility.Collapsed,
            };
            var notes = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
            var busy = 0;
            link.Click += (_, _) =>
            {
                if (Interlocked.Exchange(ref busy, 1) == 1)
                {
                    return;
                }

                _ = LoadNotesAsync(link, error, notes, fetchWhatsNew, cancellationToken, () => dialog?.Reflow(), () => Interlocked.Exchange(ref busy, 0));
            };
            stack.Children.Add(link);
            stack.Children.Add(error);
            stack.Children.Add(notes);
        }

        Button? later = null;
        if (!offer.Mandatory)
        {
            later = MakeButton(_strings.Later, accent: false);
            later.Click += (_, _) => dialog?.CloseAs(ModalCloseReason.Later);
        }

        var update = MakeButton(_strings.Update, accent: true);
        update.Click += (_, _) => dialog?.CloseAs(ModalCloseReason.Update);
        var footer = later is null ? ButtonBar(update) : ButtonBar(later, update);
        dialog = CreateWindow(_strings.PromptTitle, stack, footer, update);

        var reason = await ShowModalAsync(dialog, cancellationToken).ConfigureAwait(true);
        return MapPrompt(reason, offer.Mandatory, cancellationToken.IsCancellationRequested);
    }

    private static PromptChoice MapPrompt(ModalCloseReason reason, bool mandatory, bool cancelled)
    {
        if (reason == ModalCloseReason.Update)
        {
            return PromptChoice.Update;
        }

        // ContentDialogResult.None was Later, Escape, and programmatic Hide.
        // None snoozes unless the offer is mandatory or the prompt was cancelled.
        if (cancelled || mandatory)
        {
            return PromptChoice.Dismissed;
        }

        return reason is ModalCloseReason.None or ModalCloseReason.Later
            ? PromptChoice.Later
            : PromptChoice.Dismissed;
    }

    private async Task LoadNotesAsync(
        HyperlinkButton link,
        TextBlock error,
        StackPanel notes,
        Func<CancellationToken, Task<WhatsNewFetchResult>> fetchWhatsNew,
        CancellationToken cancellationToken,
        Action relayout,
        Action finished)
    {
        try
        {
            link.IsEnabled = false;
            error.Visibility = Visibility.Collapsed;
            WhatsNewFetchResult result;
            try
            {
                result = await fetchWhatsNew(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                result = WhatsNewFetchResult.InlineError(_strings.WhatsNewUnavailable);
            }

            await SwitchToUiAsync().ConfigureAwait(false);
            if (link.XamlRoot is null)
            {
                return;
            }

            if (result.Status == WhatsNewFetchStatus.HideLink)
            {
                link.Visibility = Visibility.Collapsed;
                relayout();
                return;
            }

            if (result.Status == WhatsNewFetchStatus.InlineError)
            {
                error.Text = string.IsNullOrWhiteSpace(result.Message) ? _strings.WhatsNewUnavailable : result.Message;
                error.Visibility = Visibility.Visible;
                link.IsEnabled = true;
                relayout();
                return;
            }

            if (result.Content is null)
            {
                link.Visibility = Visibility.Collapsed;
                relayout();
                return;
            }

            notes.Children.Clear();
            notes.Children.Add(PlainNotes(result.Content.Text));
            notes.Children.Add(ReleaseNotesLink(result.Content.FullReleaseNotesUrl));
            notes.Visibility = Visibility.Visible;
            link.Visibility = Visibility.Collapsed;
            relayout();
        }
        catch (Exception)
        {
            try
            {
                await SwitchToUiAsync().ConfigureAwait(false);
                if (link.Visibility == Visibility.Visible && link.XamlRoot is not null)
                {
                    link.IsEnabled = true;
                    error.Text = _strings.WhatsNewUnavailable;
                    error.Visibility = Visibility.Visible;
                    relayout();
                }
            }
            catch (Exception)
            {
            }
        }
        finally
        {
            finished();
        }
    }

    private IProgressView ShowProgressCore(string title, CancellationTokenSource cancelSource)
    {
        var status = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.None,
        };
        var bar = new ProgressBar { IsIndeterminate = true, Minimum = 0, Maximum = 100 };
        var view = new ProgressView(this, title, bar, status, cancelSource);
        if (_xamlRoot() is not null)
        {
            view.Show();
        }
        else
        {
            _ = ShowProgressWhenReadyAsync(view);
        }

        return view;
    }

    private async Task ShowProgressWhenReadyAsync(ProgressView view)
    {
        try
        {
            var root = await WaitForRootAsync(CancellationToken.None).ConfigureAwait(true);
            await SwitchToUiAsync().ConfigureAwait(true);
            if (root is null || view.IsClosed)
            {
                return;
            }

            view.Show();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ShowNotesWindowAsync(string title, WhatsNewContent content, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        var root = await WaitForRootAsync(cancellationToken).ConfigureAwait(true);
        if (root is null || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        var stack = new StackPanel
        {
            Spacing = 12,
            Margin = new Thickness(24, 0, 24, 12),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        stack.Children.Add(PlainNotes(content.Text));
        stack.Children.Add(ReleaseNotesLink(content.FullReleaseNotesUrl));

        ModalContentWindow? dialog = null;
        var close = MakeButton("Close", accent: false);
        close.Click += (_, _) => dialog?.CloseAs(ModalCloseReason.None);
        dialog = CreateWindow(title, stack, ButtonBar(close), close);
        await ShowModalAsync(dialog, cancellationToken).ConfigureAwait(true);
    }

    private async Task ShowMessageCoreAsync(string text, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        var root = await WaitForRootAsync(cancellationToken).ConfigureAwait(true);
        if (root is null || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        var body = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.None,
            Margin = new Thickness(24, 4, 24, 12),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        ModalContentWindow? dialog = null;
        var ok = MakeButton("OK", accent: false);
        ok.Click += (_, _) => dialog?.CloseAs(ModalCloseReason.None);
        dialog = CreateWindow(null, body, ButtonBar(ok), ok);
        await ShowModalAsync(dialog, cancellationToken).ConfigureAwait(true);
    }

    private ModalContentWindow CreateWindow(string? title, FrameworkElement body, UIElement footer, Button? defaultButton)
    {
        return new ModalContentWindow(title, body, footer, CurrentTheme(), CurrentOwnerHwnd(), CurrentScale(), defaultButton);
    }

    private async Task<ModalCloseReason> ShowModalAsync(ModalContentWindow window, CancellationToken cancellationToken)
    {
        await HideCurrentAsync().ConfigureAwait(true);
        await SwitchToUiAsync().ConfigureAwait(true);
        if (cancellationToken.IsCancellationRequested)
        {
            return ModalCloseReason.None;
        }

        WatchHostTheme();
        _current = window;
        using var registration = cancellationToken.Register(() =>
        {
            _dispatcher.TryEnqueue(() =>
            {
                if (ReferenceEquals(_current, window))
                {
                    window.CloseAs(ModalCloseReason.None);
                }
            });
        });

        try
        {
            return await window.ShowAsync().ConfigureAwait(true);
        }
        finally
        {
            if (ReferenceEquals(_current, window))
            {
                _current = null;
            }
        }
    }

    private async Task HideCurrentAsync()
    {
        var window = _current;
        if (window is null)
        {
            return;
        }

        var closed = window.WhenClosed;
        window.CloseAs(ModalCloseReason.None);
        await Task.WhenAny(closed, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(true);
        await SwitchToUiAsync().ConfigureAwait(true);
        if (ReferenceEquals(_current, window))
        {
            _current = null;
        }
    }

    private void ShowBannerCore(string text, TimeSpan visibleFor)
    {
        var host = ResolveBannerHost();
        if (host is null)
        {
            return;
        }

        var previouslyFocused = host.XamlRoot is null ? null : FocusManager.GetFocusedElement(host.XamlRoot);
        var bar = new InfoBar
        {
            Message = text,
            Severity = InfoBarSeverity.Success,
            IsClosable = false,
            IsTabStop = false,
            AllowFocusOnInteraction = false,
            IsOpen = true,
            RequestedTheme = CurrentTheme(),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top,
        };
        host.Children.Insert(0, bar);
        RestoreFocus(host.XamlRoot, previouslyFocused, bar);
        _ = DismissBannerAsync(bar, host, visibleFor);
    }

    private async Task DismissBannerAsync(InfoBar bar, Panel host, TimeSpan visibleFor)
    {
        try
        {
            var remaining = visibleFor < TimeSpan.Zero ? TimeSpan.Zero : visibleFor;
            while (remaining > TimeSpan.Zero)
            {
                var slice = remaining > MaxDelaySlice ? MaxDelaySlice : remaining;
                await Task.Delay(slice).ConfigureAwait(false);
                remaining -= slice;
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
        {
            return;
        }

        _dispatcher.TryEnqueue(() => FadeAndRemove(bar, host));
    }

    private void FadeAndRemove(InfoBar bar, Panel host)
    {
        if (bar.Parent is null)
        {
            return;
        }

        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(bar);
            var compositor = visual.Compositor;
            var animation = compositor.CreateScalarKeyFrameAnimation();
            animation.InsertKeyFrame(0f, 1f);
            animation.InsertKeyFrame(1f, 0f);
            animation.Duration = FadeDuration;
            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            visual.StartAnimation("Opacity", animation);
            batch.End();
            batch.Completed += (_, _) => _dispatcher.TryEnqueue(() => RemoveBanner(bar, host));
        }
        catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException)
        {
            RemoveBanner(bar, host);
        }
    }

    private static void RemoveBanner(InfoBar bar, Panel host)
    {
        bar.Opacity = 0;
        bar.IsOpen = false;
        bar.Visibility = Visibility.Collapsed;
        if (host.Children.Contains(bar))
        {
            host.Children.Remove(bar);
        }
    }

    private Panel? ResolveBannerHost()
    {
        var provided = _bannerHost?.Invoke();
        if (provided is not null)
        {
            return provided;
        }

        if (_overlayHost is not null)
        {
            return _overlayHost;
        }

        if (_window is null)
        {
            return null;
        }

        var existing = _window.Content as UIElement;
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var host = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        grid.Children.Add(host);
        if (existing is FrameworkElement element)
        {
            grid.RequestedTheme = element.RequestedTheme;
            _window.Content = null;
            Grid.SetRow(element, 1);
            grid.Children.Add(element);
        }

        _window.Content = grid;
        _overlayHost = host;
        return host;
    }

    private static UIElement PlainNotes(string text)
    {
        return new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.None,
            IsTextSelectionEnabled = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
    }

    private HyperlinkButton ReleaseNotesLink(string url)
    {
        var link = new HyperlinkButton
        {
            Content = _strings.FullReleaseNotes,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        link.Click += (_, _) => OpenUrl(url);
        return link;
    }

    private static Button MakeButton(string text, bool accent)
    {
        var button = new Button
        {
            Content = text,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        if (accent)
        {
            ModalContentWindow.TryApplyStyle(button, "AccentButtonStyle");
        }

        return button;
    }

    private static StackPanel ButtonBar(params Button[] buttons)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        foreach (var button in buttons)
        {
            panel.Children.Add(button);
        }

        return panel;
    }

    private async Task<XamlRoot?> WaitForRootAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 40; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = _xamlRoot();
            if (root is not null)
            {
                return root;
            }

            await Task.Delay(50, cancellationToken).ConfigureAwait(true);
            await SwitchToUiAsync().ConfigureAwait(true);
        }

        return _xamlRoot();
    }

    private nint CurrentOwnerHwnd()
    {
        var fromRoot = WindowChrome.HwndFromRoot(_xamlRoot());
        return fromRoot != 0 ? fromRoot : WindowChrome.HwndFromWindow(_window);
    }

    private double CurrentScale()
    {
        var root = _xamlRoot();
        if (root?.RasterizationScale is > 0 and var scale)
        {
            return scale;
        }

        return 1;
    }

    private void WatchHostTheme()
    {
        WatchThemeElement(_window?.Content as FrameworkElement);
        WatchThemeElement(_xamlRoot()?.Content as FrameworkElement);
    }

    private void WatchThemeElement(FrameworkElement? element)
    {
        if (element is null || !_themeWatched.Add(element))
        {
            return;
        }

        element.ActualThemeChanged += (_, _) =>
        {
            var open = _current;
            if (open is null || open.HasClosed)
            {
                return;
            }

            open.ApplyTheme(CurrentTheme());
        };
    }
    private ElementTheme CurrentTheme()
    {
        if (_theme is not null)
        {
            var provided = _theme();
            if (provided is ElementTheme.Light or ElementTheme.Dark)
            {
                return provided;
            }
        }

        if (_xamlRoot() is { Content: FrameworkElement element })
        {
            return ThemeOf(element);
        }

        if (_window?.Content is FrameworkElement content)
        {
            return ThemeOf(content);
        }

        return ElementTheme.Default;
    }

    private static ElementTheme ThemeOf(FrameworkElement? element)
    {
        if (element is null)
        {
            return ElementTheme.Default;
        }

        return element.RequestedTheme switch
        {
            ElementTheme.Light => ElementTheme.Light,
            ElementTheme.Dark => ElementTheme.Dark,
            _ => element.ActualTheme,
        };
    }

    private static void RestoreFocus(XamlRoot? root, object? previouslyFocused, InfoBar bar)
    {
        if (root is null || previouslyFocused is not UIElement element)
        {
            return;
        }

        if (FocusManager.GetFocusedElement(root) is not DependencyObject current
            || ReferenceEquals(current, previouslyFocused)
            || !IsInside(current, bar))
        {
            return;
        }

        element.Focus(FocusState.Programmatic);
    }

    private static bool IsInside(DependencyObject child, DependencyObject parent)
    {
        var current = child;
        while (current is not null)
        {
            if (ReferenceEquals(current, parent))
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private static void OpenUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        {
        }
    }

    private Task InvokeAsync(Func<Task> action)
    {
        return InvokeAsync(async () =>
        {
            await action().ConfigureAwait(true);
            return true;
        });
    }

    private Task<T> InvokeAsync<T>(Func<Task<T>> action)
    {
        if (_dispatcher.HasThreadAccess)
        {
            return action();
        }

        var source = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcher.TryEnqueue(async () =>
            {
                try
                {
                    source.TrySetResult(await action().ConfigureAwait(true));
                }
                catch (Exception exception)
                {
                    source.TrySetException(exception);
                }
            }))
        {
            source.TrySetException(new InvalidOperationException("The window is closed."));
        }

        return source.Task;
    }

    private T Invoke<T>(Func<T> action)
    {
        if (_dispatcher.HasThreadAccess)
        {
            return action();
        }

        T? value = default;
        Exception? error = null;
        using var done = new ManualResetEventSlim(false);
        if (!_dispatcher.TryEnqueue(() =>
            {
                try
                {
                    value = action();
                }
                catch (Exception exception)
                {
                    error = exception;
                }
                finally
                {
                    done.Set();
                }
            }))
        {
            throw new InvalidOperationException("The window is closed.");
        }

        done.Wait();
        if (error is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }

        return value!;
    }

    private Task SwitchToUiAsync()
    {
        if (_dispatcher.HasThreadAccess)
        {
            return Task.CompletedTask;
        }

        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcher.TryEnqueue(() => source.TrySetResult()))
        {
            source.TrySetException(new InvalidOperationException("The window is closed."));
        }

        return source.Task;
    }

    private static Func<XamlRoot?> XamlRootOf(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        return () => (window.Content as FrameworkElement)?.XamlRoot;
    }

    private sealed class ProgressView : IProgressView
    {
        private readonly WinUiUpdateUi _owner;
        private readonly string _title;
        private readonly ProgressBar _bar;
        private readonly TextBlock _status;
        private readonly CancellationTokenSource _cancel;
        private ModalContentWindow? _window;
        private int _closed;
        private int _shown;

        public ProgressView(
            WinUiUpdateUi owner,
            string title,
            ProgressBar bar,
            TextBlock status,
            CancellationTokenSource cancel)
        {
            _owner = owner;
            _title = title;
            _bar = bar;
            _status = status;
            _cancel = cancel;
        }

        public bool IsClosed => Volatile.Read(ref _closed) != 0;

        public void Show()
        {
            if (IsClosed || Interlocked.Exchange(ref _shown, 1) != 0)
            {
                return;
            }

            var cancel = MakeButton(_owner._strings.Cancel, accent: false);
            ModalContentWindow? window = null;
            cancel.Click += (_, _) =>
            {
                CancelFromButton();
                window?.CloseAs(ModalCloseReason.None);
            };

            var stack = new StackPanel
            {
                Spacing = 12,
                Margin = new Thickness(24, 4, 24, 12),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            stack.Children.Add(_status);
            stack.Children.Add(_bar);
            window = _owner.CreateWindow(_title, stack, ButtonBar(cancel), defaultButton: null);
            _window = window;
            _ = _owner.ShowModalAsync(window, CancellationToken.None);
        }

        public void Report(long bytesReceived, long? totalBytes = null)
        {
            void Apply()
            {
                if (IsClosed || _window is null || _window.HasClosed)
                {
                    return;
                }

                var previous = _status.Text ?? string.Empty;
                if (totalBytes is > 0)
                {
                    var percent = Math.Clamp(bytesReceived * 100d / totalBytes.Value, 0d, 100d);
                    _bar.IsIndeterminate = false;
                    _bar.Value = percent;
                    _status.Text = percent.ToString("0", CultureInfo.InvariantCulture) + "%";
                }
                else
                {
                    _bar.IsIndeterminate = true;
                    _status.Text = bytesReceived > 0
                        ? bytesReceived.ToString("N0", CultureInfo.InvariantCulture) + " bytes"
                        : string.Empty;
                }

                if ((_status.Text ?? string.Empty).Length > previous.Length)
                {
                    _window.Reflow();
                }
            }

            if (_owner._dispatcher.HasThreadAccess)
            {
                Apply();
            }
            else
            {
                _owner._dispatcher.TryEnqueue(Apply);
            }
        }

        public void CancelFromButton()
        {
            if (IsClosed)
            {
                return;
            }

            try
            {
                _cancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0)
            {
                return;
            }

            void Close()
            {
                if (_window is not null && ReferenceEquals(_owner._current, _window))
                {
                    _owner._current = null;
                }

                try
                {
                    _window?.AppWindow.Hide();
                }
                catch (Exception)
                {
                }
            }

            if (_owner._dispatcher.HasThreadAccess)
            {
                Close();
            }
            else
            {
                _owner._dispatcher.TryEnqueue(Close);
            }
        }
    }
}
