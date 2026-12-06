using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.RegularExpressions;

namespace ScreenboxTrim;

/// <summary>
/// Opt-in crash reports (Sentry) and usage counts (Aptabase). Off until the person turns it on, on Home's one-time
/// notice or in Settings, and off in any build whose keys below are blank (source builds, tests).
///
/// What is sent: the app and Windows versions, a random id for this run, crash stack traces, and the names of a
/// few actions (app started, video opened, cut saved, ...) with plain options like "mp3". Never file names, folder
/// paths, video titles, links, the PC's name or the Windows user name: every text is scrubbed before it leaves.
/// </summary>
public static class Telemetry
{
    // Public by design: these keys only allow sending reports, not reading them. Blank = telemetry off.
    private const string SentryDsn = "";
    private const string AptabaseKey = "";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly string Session = Guid.NewGuid().ToString("N");
    private static string _version;
    private static bool _on, _sentryStarted;

    public static bool Available => SentryDsn.Length > 0 || AptabaseKey.Length > 0;
    public static bool IsOn => _on;

    /// <summary>Turns reporting on or off for this run. Called at startup from settings and when the switch changes.</summary>
    public static void Apply(bool enabled)
    {
        if (Environment.GetEnvironmentVariable("SCREENBOXTRIM_HOME") != null) enabled = false; // never from tests
        _on = enabled && Available;
        _version ??= typeof(Telemetry).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "unknown";
        if (_on && !_sentryStarted && SentryDsn.Length > 0)
        {
            _sentryStarted = true;
            SentrySdk.Init(o =>
            {
                o.Dsn = SentryDsn;
                o.Release = "trimbox@" + _version;
                o.SendDefaultPii = false;
                o.AutoSessionTracking = true; // crash-free rate per version
                o.IsGlobalModeEnabled = true;
                o.MaxBreadcrumbs = 0;
                o.SetBeforeSend((e, _) => _on ? Clean(e) : null);
            });
        }
        App.Event("telemetry.state", $"on={_on}; available={Available}");
    }

    /// <summary>Counts one action. Properties must be plain words or numbers, never anything from the person's files.</summary>
    public static void Track(string name, Dictionary<string, object> props = null)
    {
        if (!_on || AptabaseKey.Length == 0) return;
        string region = AptabaseKey.StartsWith("A-US-") ? "us" : "eu";
        var body = new[]
        {
            new
            {
                timestamp = DateTime.UtcNow.ToString("O"),
                sessionId = Session,
                eventName = name,
                systemProps = new
                {
                    isDebug = false,
                    locale = System.Globalization.CultureInfo.CurrentUICulture.Name,
                    osName = "Windows",
                    osVersion = Environment.OSVersion.Version.ToString(),
                    appVersion = _version,
                    sdkVersion = "trimbox-http@1",
                },
                props = props ?? new Dictionary<string, object>(),
            }
        };
        _ = Task.Run(async () =>
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{region}.aptabase.com/api/v0/events")
                { Content = JsonContent.Create(body) };
                request.Headers.Add("App-Key", AptabaseKey);
                using var _ = await Http.SendAsync(request);
            }
            catch { } // reporting never bothers the person
        });
    }

    /// <summary>A caught error worth knowing about (the app kept running).</summary>
    public static void Error(string where, Exception ex)
    {
        if (!_on || !_sentryStarted || ex == null) return;
        SentrySdk.CaptureException(ex, scope => scope.SetTag("where", Scrub(where)));
    }

    /// <summary>Before the app closes or dies: gives queued reports up to two seconds to leave.</summary>
    public static void Flush()
    {
        if (_sentryStarted) try { SentrySdk.Flush(TimeSpan.FromSeconds(2)); } catch { }
    }

    private static SentryEvent Clean(SentryEvent e)
    {
        e.ServerName = null;
        e.User = new SentryUser();
        if (e.Message != null) e.Message = new SentryMessage { Formatted = Scrub(e.Message.Formatted ?? e.Message.Message) };
        if (e.SentryExceptions != null)
            foreach (var x in e.SentryExceptions) x.Value = Scrub(x.Value);
        return e;
    }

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
}
