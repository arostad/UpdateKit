using Microsoft.UI.Xaml;

namespace Sample.WinUI;

public partial class App : Application
{
    private readonly LaunchOptions _options;
    private readonly Mutex _runningMutex;
    private Window? _window;

    public App(LaunchOptions options)
    {
        _options = options;
        _runningMutex = new Mutex(false, SampleHost.MutexName);
        InitializeComponent();
        UnhandledException += (_, eventArgs) =>
        {
            try
            {
                Directory.CreateDirectory(SampleHost.SettingsDirectory);
                File.AppendAllText(
                    Path.Combine(SampleHost.SettingsDirectory, "crash.log"),
                    DateTimeOffset.Now.ToString("O") + " " + eventArgs.Exception + Environment.NewLine);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        GC.KeepAlive(_runningMutex);
        _window = new MainWindow(_options);
        _window.Activate();
    }
}
