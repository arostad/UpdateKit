using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using WinRT.Interop;

namespace Sample.WinUI;

public sealed partial class AboutWindow : Window
{
    private readonly SampleSession _session;
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private nint _ownerHwnd;
    private bool _ownerDisabled;
    private bool _closedOnce;

    public AboutWindow(SampleSession session, FrameworkElement ownerRoot, Window owner)
    {
        InitializeComponent();
        _session = session;
        _ownerHwnd = WindowNative.GetWindowHandle(owner);
        Root.RequestedTheme = ownerRoot.RequestedTheme;
        VersionText.Text = "Version " + SampleHost.Version.ToString();
        PrivacyText.Text = SampleHost.PrivacyText;
        LaunchCheck.IsChecked = SampleSettings.LaunchChecksEnabled;
        LaunchCheck.Checked += OnLaunchChanged;
        LaunchCheck.Unchecked += OnLaunchChanged;
        _session.DialogHost = Root;

        UseDialogPresenter();
        Root.ActualThemeChanged += (_, _) => WindowChrome.ApplyTitleBar(this, Root);
        Root.KeyDown += OnKeyDown;
        Root.Loaded += (_, _) =>
        {
            WindowChrome.ApplyTitleBar(this, Root);
            SizeToContent();
            if (Root.XamlRoot is not null)
            {
                Root.XamlRoot.Changed += (_, _) => SizeToContent();
            }

            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                SizeToContent();
                CloseButton.Focus(FocusState.Programmatic);
            });
        };
        Closed += OnClosed;
    }

    public Task ShowModalAsync()
    {
        SizeToContent();
        WindowChrome.CenterOn(this, _ownerHwnd);
        var hwnd = WindowNative.GetWindowHandle(this);
        _ownerDisabled = WindowModality.MakeOwned(hwnd, _ownerHwnd);
        Activate();
        return _closed.Task;
    }

    private void UseDialogPresenter()
    {
        OverlappedPresenter presenter;
        try
        {
            presenter = OverlappedPresenter.CreateForDialog();
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or System.Runtime.InteropServices.COMException)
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
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
        }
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

        Footer.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = Math.Max(Footer.DesiredSize.Width, maxWidth * 0.36);
        width = Math.Min(width, maxWidth * 0.92);
        var available = new Windows.Foundation.Size(width, double.PositiveInfinity);
        Body.Measure(available);
        Footer.Measure(available);
        var height = Body.DesiredSize.Height + Footer.DesiredSize.Height;
        if (height < 1)
        {
            return;
        }

        height = Math.Min(height, maxHeight * 0.9);
        WindowChrome.ResizeClient(this, width, height, scale);
        WindowChrome.CenterOn(this, _ownerHwnd);
    }

    private void OnLaunchChanged(object sender, RoutedEventArgs args)
    {
        SampleSettings.LaunchChecksEnabled = LaunchCheck.IsChecked == true;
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

    private void OnCloseClick(object sender, RoutedEventArgs args) => Close();

    private void OnProjectClick(object sender, RoutedEventArgs args) => SampleHost.Open(SampleHost.ProjectUrl);

    private void OnAuthorClick(Hyperlink sender, HyperlinkClickEventArgs args) => SampleHost.Open(SampleHost.AuthorUrl);

    private void OnLicenseClick(Hyperlink sender, HyperlinkClickEventArgs args) => SampleHost.Open(SampleHost.LicenseUrl);

    private void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape)
        {
            args.Handled = true;
            Close();
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        if (_closedOnce)
        {
            return;
        }

        _closedOnce = true;
        if (ReferenceEquals(_session.DialogHost, Root))
        {
            _session.DialogHost = null;
        }

        if (_ownerDisabled)
        {
            _ownerDisabled = false;
            WindowModality.Release(_ownerHwnd);
        }

        _closed.TrySetResult();
    }
}
