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
        bool logToDisk = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SCREENBOXTRIM_HOME"));
        if (!logToDisk) RemoveOldLogs();
        _diagnostics = new DiagnosticLog(DataDir, $"Trimbox {build}; built={File.GetLastWriteTimeUtc(assembly.Location):O}; {RuntimeInformation.FrameworkDescription}; {RuntimeInformation.OSDescription}; {RuntimeInformation.ProcessArchitecture}", logToDisk);
        // Register before XAML initialization, so early failures are captured too. Fatal exceptions remain fatal.
        UnhandledException += (_, e) => Crash("UI thread", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.IsTerminating) Crash("Background", e.ExceptionObject as Exception);
            else Log("Background", e.ExceptionObject as Exception);
        };
        TaskScheduler.UnobservedTaskException += (_, e) => Log("Unobserved task", e.Exception);
        // Before any window or media controls, so Windows shows the app's name instead of "Unknown app"
        AppIdentity.Apply();
        Trace("Application InitializeComponent begin");
        InitializeComponent();
        Trace("Application InitializeComponent complete");
    }

    public static string DataDir => Environment.GetEnvironmentVariable("SCREENBOXTRIM_HOME") ?? _dataDir.Value;

    /// <summary>
    /// %LOCALAPPDATA%\Trimbox. The app was called Screenbox Trim before 0.1.0-beta.5: on first start its old folder
    /// (settings, logs, previews) is moved here once, so nothing is lost. If the move fails the old folder is used.
    /// </summary>
    private static readonly Lazy<string> _dataDir = new(() =>
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string dir = Path.Combine(local, "Trimbox"), old = Path.Combine(local, "Screenbox Trim");
        try
        {
            if (!Directory.Exists(dir) && Directory.Exists(old)) Directory.Move(old, dir);
        }
        catch { return old; }
        return dir;
    });
    /// <summary>The installed app keeps no log files (Thomas, 2026-12-06). Earlier versions left a Logs folder and crash.log; they are deleted at start.</summary>
    private static void RemoveOldLogs()
    {
        try
        {
            string dir = DataDir;
            Task.Run(() =>
            {
                try { Directory.Delete(Path.Combine(dir, "Logs"), true); } catch { }
                try { File.Delete(Path.Combine(dir, "crash.log")); } catch { }
            });
        }
        catch { }
    }
    public static void Trace(string message) => _diagnostics?.Write("trace", message);
    public static void Event(string name, string message) => _diagnostics?.Write(name, message);
    public static void Context(string context) => _diagnostics?.SetContext(context);
    public static void MediaContext(string path) => _diagnostics?.SetMedia(path);
    public static void Log(string where, Exception ex)
    {
        _diagnostics?.Exception(where, ex);
        Telemetry.Error(where, ex); // only when the person turned crash reports on
    }

    /// <summary>The app is going down: logged locally and, if reports are on, sent as a crash before it closes.</summary>
    private static void Crash(string where, Exception ex)
    {
        _diagnostics?.Exception(where + "; terminating", ex);
        Telemetry.Error(where, ex, fatal: true);
    }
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
