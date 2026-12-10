using System.Reflection;
using System.Text.RegularExpressions;
using Sentry.Extensibility;

namespace ScreenboxTrim;

/// <summary>
/// Opt-in crash reports through Sentry. Off until the person turns them on (Home's one-time notice or Settings >
/// Privacy), and off whenever SentryDsn is blank.
///
/// What is sent: what went wrong and where in Trimbox's code, the Trimbox and Windows versions, and one session per run
/// (start, end, crashed or not), which gives the crash-free rate and how many people use each version. Never file
/// names, folder paths, video titles, links, the PC's name or the Windows user name: every text is scrubbed first.
/// </summary>
public static class Telemetry
{
    // Built into official releases only (the csproj's TrimboxSentryDsn, from the git-ignored sentry.dsn file).
    // A DSN only allows sending reports, not reading them. Source builds have none, so reports stay off.
    private static readonly string SentryDsn = typeof(Telemetry).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "SentryDsn")?.Value ?? "";

    private static string _version;
    private static bool _on, _started;

    public static bool Available => SentryDsn.Length > 0;
    public static bool IsOn => _on;

    /// <summary>
    /// Test only (SCREENBOXTRIM_TEST_SENTRY=1): reports work even with SCREENBOXTRIM_HOME set, are marked
    /// environment "test", and Sentry's own messages go to the session log so a test can see the server accept them.
    /// </summary>
    private static bool SentryTest => Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_SENTRY") == "1";

    /// <summary>Turns reporting on or off for this run. Called at startup from settings and when the switch changes.</summary>
    public static void Apply(bool enabled)
    {
        lock (Gate)
        {
            _request++;
            ApplyLocked(enabled);
        }
    }

    // Older startup work must not override a newer privacy choice.
    public static void ApplyInBackground(bool enabled)
    {
        if (!enabled) { Apply(false); return; }
        int request;
        lock (Gate) request = ++_request;
        Task.Run(() =>
        {
            try
            {
                lock (Gate)
                {
                    if (request == _request) ApplyLocked(true);
                }
            }
            catch (Exception ex) { App.Event("telemetry.failed", ex.GetType().Name); }
        });
    }

    private static readonly object Gate = new();
    private static int _request;

    private static void ApplyLocked(bool enabled)
    {
        if (Environment.GetEnvironmentVariable("SCREENBOXTRIM_HOME") != null && !SentryTest) enabled = false; // never from tests
        _on = enabled && Available;
        _version ??= typeof(Telemetry).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "unknown";
        if (_on && !_started)
        {
            _started = true;
            SentrySdk.Init(o =>
            {
                o.Dsn = SentryDsn;
                o.Release = "trimbox@" + _version;
                o.Environment = SentryTest ? "test" : "production";
                o.SendDefaultPii = false;
                o.AutoSessionTracking = true; // crash-free rate and people per version
                o.IsGlobalModeEnabled = true;
                o.MaxBreadcrumbs = 0;
                // App.xaml.cs reports these itself, marked as crashes, so Sentry must not send them a second time
                o.DisableAppDomainUnhandledExceptionCapture();
                o.DisableUnobservedTaskExceptionCapture();
                o.SetBeforeSend((e, _) => _on ? Clean(e) : null);
                if (SentryTest) { o.Debug = true; o.DiagnosticLogger = new LogToSession(); }
            });
        }
        else if (!_on && _started) SentrySdk.EndSession();
        App.Event("telemetry.state", $"on={_on}; available={Available}");
    }

    /// <summary>An error worth knowing about. fatal = the app is going down (counted as a crash, not a handled error).</summary>
    public static void Error(string where, Exception ex, bool fatal = false)
    {
        if (!_on || !_started || ex == null) return;
        if (fatal) ex.SetSentryMechanism("UnhandledException", handled: false);
        SentrySdk.CaptureException(ex); // Stack and type are useful; free-form error context may contain local names.
        if (fatal) Flush();
    }

    /// <summary>Test only: sends one clearly labelled report and waits for it to leave. Returns its event id.</summary>
    public static string SendTestReport()
    {
        if (!_on || !_started) return "off";
        var id = SentrySdk.CaptureMessage("Trimbox test report (safe to ignore). Path check: " + Scrub($@"C:\Users\{Environment.UserName}\Videos\clip.mp4"));
        Flush();
        return id.ToString();
    }

    /// <summary>Before the app closes or dies: gives queued reports up to two seconds to leave.</summary>
    public static void Flush()
    {
        if (_started) try { SentrySdk.Flush(TimeSpan.FromSeconds(2)); } catch { }
    }

    private static SentryEvent Clean(SentryEvent e)
    {
        e.ServerName = null;
        e.User = new SentryUser();
        if (e.Message != null) e.Message = new SentryMessage { Formatted = SentryTest ? "Trimbox test report" : "Trimbox error" };
        if (e.SentryExceptions != null)
            foreach (var x in e.SentryExceptions) { x.Value = null; CleanFrames(x.Stacktrace); }
        if (e.SentryThreads != null)
            foreach (var t in e.SentryThreads) CleanFrames(t.Stacktrace);
        // The loaded files' full paths would show where Trimbox is installed, which includes the Windows user name
        if (e.DebugImages != null)
            foreach (var image in e.DebugImages)
            {
                image.CodeFile = JustName(image.CodeFile);
                image.DebugFile = JustName(image.DebugFile);
            }
        return e;
    }

    /// <summary>Code locations keep only the file name (Telemetry.cs), never the folder it was built or installed in.</summary>
    private static void CleanFrames(SentryStackTrace trace)
    {
        if (trace?.Frames == null) return;
        foreach (var f in trace.Frames)
        {
            f.AbsolutePath = JustName(f.AbsolutePath);
            f.FileName = JustName(f.FileName);
            f.Package = JustName(f.Package);
        }
    }

    private static string JustName(string path) =>
        string.IsNullOrEmpty(path) || (path.IndexOf('\\') < 0 && path.IndexOf('/') < 0) ? path : Path.GetFileName(path.Replace('/', '\\'));

    // Drive paths (C:\...), UNC paths (\\server\...), links and the Windows user name all become placeholders
    private static readonly Regex Paths = new(@"(?:[A-Za-z]:\\|\\\\)[^""'<>|\r\n]*|https?://\S+", RegexOptions.Compiled);

    internal static string Scrub(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        text = Paths.Replace(text, m => m.Value.StartsWith("http") ? "<link>" : "<path>");
        string user = Environment.UserName;
        if (user.Length > 2) text = text.Replace(user, "<user>", StringComparison.OrdinalIgnoreCase);
        return text;
    }

    private sealed class LogToSession : IDiagnosticLogger
    {
        public bool IsEnabled(SentryLevel level) => level >= SentryLevel.Debug;
        public void Log(SentryLevel level, string message, Exception exception = null, params object[] args)
        {
            string text;
            try { text = args is { Length: > 0 } ? string.Format(message, args) : message; } catch { text = message; }
            App.Event("test.sentry_log", $"{level}: {text}{(exception == null ? "" : " | " + exception.GetType().Name + ": " + exception.Message)}");
        }
    }
}
