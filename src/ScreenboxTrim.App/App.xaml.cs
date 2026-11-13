using Microsoft.UI.Xaml;

namespace ScreenboxTrim;

public partial class App : Application
{
    private Window _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (s, e) => Log("UI thread", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (s, e) => Log("Background", e.ExceptionObject as Exception);
    }

    // A crash leaves one readable file instead of vanishing: %LOCALAPPDATA%\Screenbox Trim\crash.log
    public static string DataDir => Environment.GetEnvironmentVariable("SCREENBOXTRIM_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Screenbox Trim");

    // Step log for tests: only written when SCREENBOXTRIM_LOG=1
    public static void Trace(string message)
    {
        if (Environment.GetEnvironmentVariable("SCREENBOXTRIM_LOG") != "1") return;
        try
        {
            Directory.CreateDirectory(DataDir);
            File.AppendAllText(Path.Combine(DataDir, "trace.log"), $"{DateTime.Now:HH:mm:ss.fff} {message}\r\n");
        }
        catch { }
    }

    public static void Log(string where, Exception ex)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.AppendAllText(Path.Combine(DataDir, "crash.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{where}] {ex}\r\n\r\n");
        }
        catch { }
    }

    /// <summary>A video passed on the command line (Open with, or dragging a file onto the exe).</summary>
    public static string StartupFile { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            var argv = Environment.GetCommandLineArgs();
            if (argv.Length > 1 && File.Exists(argv[1])) StartupFile = argv[1];
            _window = new MainWindow();
            _window.Activate();
        }
        catch (Exception ex)
        {
            Log("Startup", ex);
            throw;
        }
    }
}
