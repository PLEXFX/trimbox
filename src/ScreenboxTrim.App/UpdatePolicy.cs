using System.Net;
using System.Security.Cryptography;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace ScreenboxTrim;

internal static class UpdatePolicy
{
    internal const int Manual = 0, DownloadOnly = 1, Automatic = 2, Off = 3;
    internal static bool CanCheck(int mode, bool manual) => mode != Off && (manual || mode is DownloadOnly or Automatic);
    internal static bool CanApply(int mode, bool restart) => mode != Off && (restart || mode == Automatic);

    internal static string ReadyStatus(int mode, string version) => mode == Automatic
        ? $"Trimbox {version} is ready and will install when you quit."
        : $"Trimbox {version} is ready. Restart when you finish editing.";

    internal static readonly TimeSpan Normal = TimeSpan.FromHours(4);
    internal static readonly TimeSpan Failed = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan MaximumRetry = TimeSpan.FromHours(24);

    // Clamp persisted timestamps too: earlier builds accepted arbitrarily large retry headers.
    internal static DateTimeOffset CapRetry(DateTimeOffset until, DateTimeOffset now)
    {
        var maximum = now + MaximumRetry;
        return until > maximum ? maximum : until;
    }

    // Manual checks and the first automatic check at launch skip normal cadence, never server cooldown.
    internal static DateTimeOffset Next(bool manual, DateTimeOffset automatic, DateTimeOffset limited, bool startup = false) =>
        manual || startup || limited > automatic ? limited : automatic;

    internal static DateTimeOffset? RetryAt(HttpResponseMessage response, DateTimeOffset now)
    {
        if (response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)) return null;
        bool exhausted = response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0");
        var retry = response.Headers.RetryAfter;
        if (response.StatusCode == HttpStatusCode.Forbidden && !exhausted && retry == null) return null;

        var delta = retry?.Delta ?? TimeSpan.FromMinutes(1);
        var next = retry?.Date ?? now + (delta > MaximumRetry ? MaximumRetry : delta);
        if (exhausted && response.Headers.TryGetValues("X-RateLimit-Reset", out var values)
            && long.TryParse(values.FirstOrDefault(), out var epoch) && epoch is > 0 and <= 253402300799)
        {
            var reset = DateTimeOffset.FromUnixTimeSeconds(epoch);
            if (reset > next) next = reset;
        }
        return next > now ? CapRetry(next, now) : now.AddMinutes(1);
    }

    internal static string Paused(DateTimeOffset until) =>
        $"GitHub temporarily limited update checks. Try again after {until.LocalDateTime:g}.";

    internal static string FailureDetail(Exception error) =>
        error is HttpRequestException { StatusCode: { } status }
            ? $"{error.GetType().Name}; http_status={(int)status}"
            : error.GetType().Name;

    internal static string Explain(Exception error) => error switch
    {
        UpdateLimitException limit => Paused(limit.Until),
        MissingFeedException => "No complete update is listed on GitHub. Try again later.",
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden } => "GitHub denied access to the update. Try again later.",
        HttpRequestException { StatusCode: not null } => "GitHub couldn't serve the update. Try again later.",
        TimeoutException or TaskCanceledException => "The update check timed out. Try again later.",
        HttpRequestException or System.Net.Sockets.SocketException => "Couldn't connect to GitHub. Check your connection and try again.",
        InvalidDataException => "The update couldn't be verified. It won't be installed.",
        _ => "The update didn't finish. Try again in a few minutes.",
    };
}

internal sealed class UpdateLimitException(DateTimeOffset until, HttpStatusCode status)
    : HttpRequestException("GitHub update check throttled.", null, status)
{
    internal DateTimeOffset Until { get; } = until;
}

internal sealed class MissingFeedException() : IOException("No full update listed.");

// Capture the retry headers before HttpClient converts a non-2xx response into an exception.
// No automatic lowercase retry: our API and asset URLs are already case-correct.
internal sealed class UpdateDownloader : HttpClientFileDownloader
{
    private UpdateLimitException _limited;
    protected override Task<T> TryDownloadThenLowercase<T>(Func<string, Task<T>> download, string url) => download(url);

    protected override HttpClientHandler CreateHttpClientHandler() => new LimitedHandler(this)
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        MaxAutomaticRedirections = 10,
    };

    private sealed class LimitedHandler(UpdateDownloader owner) : HttpClientHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            // Velopack can request a full package immediately after a delta fetch fails.
            var pause = Volatile.Read(ref owner._limited);
            if (pause != null && pause.Until > DateTimeOffset.UtcNow)
                throw new UpdateLimitException(pause.Until, pause.StatusCode.Value);
            var response = await base.SendAsync(request, token).ConfigureAwait(false);
            if (UpdatePolicy.RetryAt(response, DateTimeOffset.UtcNow) is not { } retry) return response;
            var limited = new UpdateLimitException(retry, response.StatusCode);
            response.Dispose();
            Volatile.Write(ref owner._limited, limited);
            throw limited;
        }
    }
}

// Velopack 1.2.161 handles fallback itself. A delta offered is not necessarily a delta used:
// it may fetch the full package, or skip the download if the file exists already.
internal sealed class CheckedFeed(IUpdateSource source) : IUpdateSource
{
    private volatile bool _delta, _full;
    internal bool Rebuilt => _delta && !_full;

    public async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string appId, string channel,
        Guid? stagingId = null, VelopackAsset latestLocalRelease = null)
    {
        _delta = _full = false;
        var feed = await source.GetReleaseFeed(logger, appId, channel, stagingId, latestLocalRelease).ConfigureAwait(false);
        if (feed?.Assets?.Any(x => x.Type == VelopackAssetType.Full && x.PackageId == appId) != true)
            throw new MissingFeedException();
        return new VelopackAssetFeed { Assets = feed.Assets.Where(x => x.PackageId == appId).ToArray() };
    }

    public async Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset entry, string file,
        Action<int> progress, CancellationToken token)
    {
        await source.DownloadReleaseEntry(logger, entry, file, progress, token).ConfigureAwait(false);
        if (entry.Type == VelopackAssetType.Full) _full = true;
        if (entry.Type == VelopackAssetType.Delta) _delta = true;
    }
}

// On Windows hold the verified bytes against writes until Trimbox asks Velopack to apply the update.
// The handle is released as Trimbox closes; Update.exe reads the package after the process exits.
internal sealed class VerifiedPackage : IDisposable
{
    private readonly FileStream _stream;
    internal string Hash { get; }
    internal bool Matches(string name, string hash) => !_stream.SafeFileHandle.IsClosed &&
        string.Equals(Path.GetFileName(_stream.Name), name, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(hash, Hash, StringComparison.OrdinalIgnoreCase);

    private VerifiedPackage(FileStream stream, string hash) => (_stream, Hash) = (stream, hash);
    internal static async Task<VerifiedPackage> OpenAsync(string directory, string name, string expected,
        bool rebuilt, CancellationToken token, Action<Exception> reportEvictionFailure = null)
    {
        if (string.IsNullOrWhiteSpace(name) || Path.GetFileName(name) != name
            || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("Invalid update filename.");
        if (!rebuilt && (expected?.Length != 64 || !expected.All(Uri.IsHexDigit)))
            throw new InvalidDataException("Invalid expected update SHA-256.");

        string path = Path.Combine(directory, name);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            string hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
            token.ThrowIfCancellationRequested();
            if (rebuilt || string.Equals(expected, hash, StringComparison.OrdinalIgnoreCase))
                return new VerifiedPackage(stream, hash);
        }
        catch { stream.Dispose(); throw; }

        // Only discard this app's full cached package on a confirmed checksum mismatch.
        // A file that another app instance has pinned, or a link, is left alone.
        stream.Dispose();
        if (System.Text.RegularExpressions.Regex.IsMatch(name,
            @"\APLEXFX\.Trimbox-[0-9a-zA-Z.+-]+-full\.nupkg\z", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0) File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                reportEvictionFailure?.Invoke(ex);
            }
        }
        throw new InvalidDataException("The update did not match the expected SHA-256.");
    }

    public void Dispose() => _stream.Dispose();
}
