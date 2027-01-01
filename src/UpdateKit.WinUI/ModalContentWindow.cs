using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using WinRT.Interop;

namespace UpdateKit.WinUI;

internal enum ModalCloseReason
{
    None,
    Update,
    Later,
}

/// <summary>
/// Owned modal window sized to its content and capped to the monitor work area.
/// </summary>
internal sealed class ModalContentWindow : Window
{
    private readonly TaskCompletionSource<ModalCloseReason> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly nint _ownerHwnd;
    private readonly double _initialScale;
    private readonly Grid _root;
    private readonly TextBlock _title;
    private readonly ScrollViewer _scroll;
    private readonly FrameworkElement _body;
    private readonly Border _footer;
    private readonly Button? _defaultButton;
    private XamlRoot? _watchedRoot;
    private ModalCloseReason _reason = ModalCloseReason.None;
    private bool _ownerDisabled;
    private bool _completed;
    private bool _sizing;

    public ModalContentWindow(
        string? title,
        FrameworkElement body,
        UIElement footerContent,
        ElementTheme theme,
        nint ownerHwnd,
        double initialScale,
        Button? defaultButton)
    {
        _ownerHwnd = ownerHwnd;
        _initialScale = initialScale > 0 ? initialScale : 1;
        _defaultButton = defaultButton;
        _body = body;
        Title = string.IsNullOrEmpty(title) ? " " : title;

        _title = new TextBlock
        {
            Text = title ?? string.Empty,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.None,
            Margin = new Thickness(24, 18, 24, 8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        if (string.IsNullOrEmpty(title))
        {
            _title.Visibility = Visibility.Collapsed;
        }
        else
        {
            TryApplyStyle(_title, "TitleTextBlockStyle");
            _title.TextWrapping = TextWrapping.Wrap;
            _title.TextTrimming = TextTrimming.None;
        }

        _scroll = new ScrollViewer
        {
            Content = body,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollMode = ScrollMode.Enabled,
        };

        _footer = new Border
        {
            Child = footerContent,
            Padding = new Thickness(24, 12, 24, 16),
            BorderThickness = new Thickness(0, 1, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        _root = new Grid();
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_title, 0);
        Grid.SetRow(_scroll, 1);
        Grid.SetRow(_footer, 2);
        _root.Children.Add(_title);
        _root.Children.Add(_scroll);
        _root.Children.Add(_footer);
        _root.RequestedTheme = theme;
        _root.IsTabStop = true;

        UseDialogPresenter();
        Content = _root;
        ApplyChrome();
        _root.PreviewKeyDown += OnPreviewKeyDown;
        _root.ActualThemeChanged += (_, _) => ApplyChrome();
        _root.Loaded += (_, _) =>
        {
            ApplyChrome();
            WatchRoot();
            SizeToContent();
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                WatchRoot();
                SizeToContent();
                FocusDefault();
            });
        };
        Closed += (_, _) => Complete();
    }

    public Task<ModalCloseReason> WhenClosed => _closed.Task;

    public bool HasClosed => _completed;

    public Task<ModalCloseReason> ShowAsync()
    {
        try
        {
            if (!SizeToContent())
            {
                WindowChrome.MoveTo(this, -32000, -32000);
            }

            var hwnd = WindowNative.GetWindowHandle(this);
            _ownerDisabled = WindowModality.MakeOwned(hwnd, _ownerHwnd);
            Activate();
        }
        catch
        {
            ReleaseOwner();
            try
            {
                Close();
            }
            catch (Exception exception) when (exception is InvalidOperationException or COMException)
            {
                Complete();
            }

            throw;
        }

        return _closed.Task;
    }

    public void CloseAs(ModalCloseReason reason)
    {
        if (_completed)
        {
            return;
        }

        _reason = reason;
        try
        {
            Close();
        }
        catch (Exception exception) when (exception is InvalidOperationException or COMException)
        {
            Complete();
        }
    }

    internal void ApplyTheme(ElementTheme theme)
    {
        if (_completed)
        {
            return;
        }

        _root.RequestedTheme = theme;
        ApplyChrome();
    }

    public void Reflow()
    {
        if (_completed)
        {
            return;
        }

        if (!SizeToContent())
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!_completed)
                {
                    SizeToContent();
                }
            });
        }
    }

    internal static bool TryApplyStyle(FrameworkElement element, string key)
    {
        if (FindResource(key) is not Style style || !style.TargetType.IsAssignableFrom(element.GetType()))
        {
            return false;
        }

        element.Style = style;
        return true;
    }

    private void UseDialogPresenter()
    {
        OverlappedPresenter presenter;
        try
        {
            presenter = OverlappedPresenter.CreateForDialog();
        }
        catch (Exception exception) when (exception is NotSupportedException or InvalidOperationException or COMException)
        {
            presenter = OverlappedPresenter.Create();
        }

        presenter.IsMinimizable = false;
        presenter.IsMaximizable = false;
        presenter.IsResizable = false;
        presenter.SetBorderAndTitleBar(true, true);
        AppWindow.SetPresenter(presenter);
        try
        {
            AppWindow.IsShownInSwitchers = false;
        }
        catch (Exception exception) when (exception is InvalidOperationException or COMException)
        {
        }
    }

    private void ApplyChrome()
    {
        WindowChrome.ApplyTitleBar(this, _root);
        // Application.Current.Resources resolves theme brushes for the app theme,
        // not this element's RequestedTheme. Use the element's ActualTheme.
        _root.Background = PageBrush(_root.ActualTheme);
        _footer.BorderBrush = FindBrush("DividerStrokeColorDefaultBrush") ?? DividerBrush(_root.ActualTheme);
    }

    private void WatchRoot()
    {
        var root = _root.XamlRoot;
        if (root is null || ReferenceEquals(_watchedRoot, root))
        {
            return;
        }

        if (_watchedRoot is not null)
        {
            _watchedRoot.Changed -= OnRootChanged;
        }

        _watchedRoot = root;
        _watchedRoot.Changed += OnRootChanged;
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => SizeToContent();

    private bool SizeToContent()
    {
        if (_completed || _sizing)
        {
            return false;
        }

        _sizing = true;
        try
        {
            var scale = CurrentScale();
            var work = _ownerHwnd != 0 ? WindowChrome.WorkAreaFromHwnd(_ownerHwnd) : WindowChrome.WorkArea(this);
            var maxWidth = work.Width / scale * 0.9;
            var maxHeight = work.Height / scale * 0.9;
            if (maxWidth <= 1 || maxHeight <= 1 || scale <= 0)
            {
                return false;
            }

            // Measure the whole three-row root (header Auto, body Star, footer Auto)
            // with infinite height so the footer is included in the desired size.
            _root.Height = double.NaN;
            var infinite = new Size(double.PositiveInfinity, double.PositiveInfinity);
            _root.Measure(infinite);
            var naturalWidth = _root.DesiredSize.Width;
            var width = Math.Min(naturalWidth, maxWidth);
            _root.Measure(new Size(width, double.PositiveInfinity));
            var height = _root.DesiredSize.Height;
            if (!double.IsFinite(width) || !double.IsFinite(height) || width < 1 || height < 1)
            {
                return false;
            }

            height = Math.Min(height, maxHeight);
            ApplyClientSize(width, height, scale);
            FitRootToClient(scale);

            // Control templates expand after the first measure. Grow until the
            // scroll viewer can show the body, or until the work-area cap.
            for (var pass = 0; pass < 4; pass++)
            {
                try
                {
                    _root.UpdateLayout();
                }
                catch (Exception exception) when (exception is InvalidOperationException or COMException)
                {
                    break;
                }

                var overflow = _scroll.ScrollableHeight;
                if (!double.IsFinite(overflow) || overflow < 1 || height >= maxHeight - 0.5)
                {
                    break;
                }

                height = Math.Min(maxHeight, height + overflow);
                ApplyClientSize(width, height, scale);
                FitRootToClient(scale);
            }

            WindowChrome.CenterOn(this, _ownerHwnd);
            return true;
        }
        finally
        {
            _sizing = false;
        }
    }

    private Size MeasureElement(FrameworkElement element, Size available)
    {
        if (!ReferenceEquals(element, _body))
        {
            element.Measure(available);
            return element.DesiredSize;
        }

        _scroll.Content = null;
        try
        {
            element.Measure(available);
            return element.DesiredSize;
        }
        finally
        {
            _scroll.Content = element;
        }
    }

    private void FitRootToClient(double scale)
    {
        // The window's ClientAreaPresenter stays at the height it had before
        // ResizeClient, so the root is arranged to that old height. The Star
        // body then takes the extra space and the Auto footer lands below the
        // visible client. Pin the root to the client height that is actually
        // on screen so the footer stays inside it.
        if (scale <= 0)
        {
            return;
        }

        var clientHeight = AppWindow.ClientSize.Height / scale;
        var clientWidth = AppWindow.ClientSize.Width / scale;
        if (clientHeight < 1 || clientWidth < 1)
        {
            return;
        }

        _root.VerticalAlignment = VerticalAlignment.Top;
        _root.HorizontalAlignment = HorizontalAlignment.Stretch;
        _root.Width = clientWidth;
        _root.Height = clientHeight;
        try
        {
            _root.UpdateLayout();
        }
        catch (Exception exception) when (exception is InvalidOperationException or COMException)
        {
        }
    }
    private void ApplyClientSize(double widthDip, double heightDip, double scale)
    {
        var pixelsWide = Math.Max(1, (int)Math.Ceiling(widthDip * scale));
        var pixelsHigh = Math.Max(1, (int)Math.Ceiling(heightDip * scale));
        var current = AppWindow.ClientSize;
        if (current.Width != pixelsWide || current.Height != pixelsHigh)
        {
            WindowChrome.ResizeClient(this, widthDip, heightDip, scale);
        }
    }

    private double CurrentScale()
    {
        if (_root.XamlRoot?.RasterizationScale is > 0 and var raster)
        {
            return raster;
        }

        return _initialScale;
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape)
        {
            args.Handled = true;
            CloseAs(ModalCloseReason.None);
            return;
        }

        if (args.Key != VirtualKey.Enter || _defaultButton is null || !_defaultButton.IsEnabled || _defaultButton.Visibility != Visibility.Visible)
        {
            return;
        }

        var focused = _root.XamlRoot is null ? null : FocusManager.GetFocusedElement(_root.XamlRoot);
        if (focused is Button or HyperlinkButton && !ReferenceEquals(focused, _defaultButton))
        {
            return;
        }

        args.Handled = true;
        try
        {
            var peer = new ButtonAutomationPeer(_defaultButton);
            peer.Invoke();
        }
        catch (Exception exception) when (exception is InvalidOperationException or COMException)
        {
        }
    }

    private void FocusDefault()
    {
        if (_completed)
        {
            return;
        }

        if (_defaultButton is not null && _defaultButton.IsEnabled && _defaultButton.Visibility == Visibility.Visible)
        {
            _defaultButton.Focus(FocusState.Programmatic);
            return;
        }

        _root.Focus(FocusState.Programmatic);
    }

    private void ReleaseOwner()
    {
        if (!_ownerDisabled)
        {
            return;
        }

        _ownerDisabled = false;
        WindowModality.Release(_ownerHwnd);
    }

    private void Complete()
    {
        if (_completed)
        {
            return;
        }

        _completed = true;
        if (_watchedRoot is not null)
        {
            _watchedRoot.Changed -= OnRootChanged;
            _watchedRoot = null;
        }

        ReleaseOwner();
        _closed.TrySetResult(_reason);
    }

    private static Brush? FindBrush(string key) => FindResource(key) as Brush;

    private static object? FindResource(string key)
    {
        var resources = Application.Current?.Resources;
        if (resources is null)
        {
            return null;
        }

        return TryFind(resources, key, out var value) ? value : null;
    }

    private static bool TryFind(ResourceDictionary dictionary, string key, out object? value)
    {
        if (dictionary.TryGetValue(key, out var found))
        {
            value = found;
            return true;
        }

        foreach (var merged in dictionary.MergedDictionaries)
        {
            if (TryFind(merged, key, out value))
            {
                return true;
            }
        }

        value = null;
        return false;
    }

    private static Brush PageBrush(ElementTheme theme)
    {
        var dark = theme == ElementTheme.Dark;
        return new SolidColorBrush(dark ? Color(32, 32, 32) : Color(249, 249, 249));
    }

    private static Brush DividerBrush(ElementTheme theme)
    {
        var dark = theme == ElementTheme.Dark;
        return new SolidColorBrush(dark ? Color(80, 80, 80) : Color(220, 220, 220));
    }

    private static Windows.UI.Color Color(byte red, byte green, byte blue) =>
        Windows.UI.Color.FromArgb(255, red, green, blue);
}
