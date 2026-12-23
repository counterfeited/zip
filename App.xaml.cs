using zip.Services;
using Microsoft.UI.Xaml;

namespace zip;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => Log(e.Exception);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var files = Environment.GetCommandLineArgs().Skip(1).Where(File.Exists).Select(Path.GetFullPath).ToArray();
        if (!SingleInstance.TryBecomePrimary())
        {
            SingleInstance.Send(files);
            Environment.Exit(0);
        }
        try
        {
            var window = new MainWindow(files);
            _window = window;
            window.Activate();
            SingleInstance.Listen(paths => window.DispatcherQueue.TryEnqueue(() => window.Receive(paths)));
        }
        catch (Exception ex) { Log(ex); throw; }
    }

    private static void Log(Exception ex)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "zip");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "crash.log"), ex.ToString());
        }
        catch { }
    }
}