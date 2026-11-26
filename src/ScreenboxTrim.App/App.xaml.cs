using Microsoft.UI.Xaml;
using System.Reflection;
using System.Runtime.InteropServices;

namespace ScreenboxTrim;

public partial class App : Application
{
    private Window _window;
    private static DiagnosticLog _diagnostics;

    public App()
    {
        var assembly = typeof(App).Assembly;
        string build = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? assembly.GetName().Version?.ToString();
        _diagnostics = new DiagnosticLog(DataDir, $"Screenbox Trim {build}; built={File.GetLastWriteTimeUtc(assembly.Location):O}; {RuntimeInformation.FrameworkDescription}; {RuntimeInformation.OSDescription}; {RuntimeInformation.ProcessArchitecture}");
        // Register before XAML initialization, so early failures are captured too. Fatal exceptions remain fatal.
        UnhandledException += (_, e) => Log("UI thread", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("Background; terminating=" + e.IsTerminating, e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => Log("Unobserved task", e.Exception);
        // Before any window or media controls, so Windows shows the app's name instead of "Unknown app"
        AppIdentity.Apply();
        Trace("Application InitializeComponent begin");
        InitializeComponent();
        Trace("Application InitializeComponent complete");
    }

    public static string DataDir => Environment.GetEnvironmentVariable("SCREENBOXTRIM_HOME")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Screenbox Trim");
    public static string LogsDir => _diagnostics?.Folder ?? Path.Combine(DataDir, "Logs");
    public static void Trace(string message) => _diagnostics?.Write("trace", message);
    public static void Event(string name, string message) => _diagnostics?.Write(name, message);
    public static void Context(string context) => _diagnostics?.SetContext(context);
    public static void MediaContext(string path) => _diagnostics?.SetMedia(path);
    public static void Log(string where, Exception ex) => _diagnostics?.Exception(where, ex);
    public static void FinishDiagnostics() => _diagnostics?.Dispose();

    public static string StartupFile { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            var argv = Environment.GetCommandLineArgs();
            if (argv.Length > 1 && File.Exists(argv[1])) StartupFile = argv[1];
            Trace("MainWindow construction begin");
            _window = new MainWindow();
            Trace("MainWindow construction complete; activating");
            _window.Activate();
        }
        catch (Exception ex) { Log("Startup", ex); throw; }
    }
}
