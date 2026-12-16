using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using ScreenboxTrim;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;

int passed = 0;
void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label);
    Console.WriteLine($"PASS {++passed}: {label}");
}
async Task Reject<T>(Func<Task> action, string label) where T : Exception
{
    try { await action(); } catch (T) { Check(true, label); return; }
    throw new Exception(label);
}

foreach (var mode in new[] { UpdatePolicy.Automatic, UpdatePolicy.DownloadOnly, UpdatePolicy.Manual, UpdatePolicy.Off })
{
    Check(UpdatePolicy.CanCheck(mode, false) == (mode is 1 or 2), "background checks for mode " + mode);
    Check(UpdatePolicy.CanCheck(mode, true) == (mode != 3), "manual checks for mode " + mode);
    Check(UpdatePolicy.CanApply(mode, false) == (mode == 2), "silent install for mode " + mode);
    Check(UpdatePolicy.CanApply(mode, true) == (mode != 3), "manual install for mode " + mode);
}

Check(UpdatePolicy.ReadyStatus(UpdatePolicy.Automatic, "0.5.0-beta1").Contains("will install when you quit"),
    "automatic ready card explains installation on quit");
Check(UpdatePolicy.ReadyStatus(UpdatePolicy.DownloadOnly, "0.5.0-beta1").Contains("Restart"),
    "download-only ready card still explains manual restart");

var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
var due = now.AddHours(4);
Check(UpdatePolicy.Next(false, due, default) == due, "recurring automatic check respects saved cadence");
Check(UpdatePolicy.Next(false, due, default, startup: true) <= now, "launch check skips normal automatic cadence");
Check(UpdatePolicy.Next(false, due, now.AddMinutes(9), startup: true) == now.AddMinutes(9),
    "launch check cannot skip saved server pause");
Check(UpdatePolicy.Next(false, due, now.AddMinutes(-9), startup: true) <= now, "launch check may run after cooldown expires");
Check(UpdatePolicy.Next(true, due, default) <= now, "manual check can skip normal schedule");
Check(UpdatePolicy.Next(true, due, now.AddMinutes(9)) == now.AddMinutes(9), "manual check cannot skip server pause");
Check(UpdatePolicy.Next(false, due, due.AddHours(1)) == due.AddHours(1), "longer GitHub pause wins");
using var response = new HttpResponseMessage(HttpStatusCode.Forbidden);
Check(UpdatePolicy.RetryAt(response, now) == null, "ordinary 403 is not throttling");
response.Headers.Add("X-RateLimit-Remaining", "0");
response.Headers.Add("X-RateLimit-Reset", now.AddMinutes(7).ToUnixTimeSeconds().ToString());
Check(UpdatePolicy.RetryAt(response, now) == now.AddMinutes(7), "primary limit respects reset epoch");
response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(9));
Check(UpdatePolicy.RetryAt(response, now) == now.AddMinutes(9), "longer Retry-After wins");
using var secondary = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
Check(UpdatePolicy.RetryAt(secondary, now) == now.AddMinutes(1), "unqualified 429 has cooldown");
secondary.Headers.RetryAfter = new RetryConditionHeaderValue(now.AddMinutes(6));
Check(UpdatePolicy.RetryAt(secondary, now) == now.AddMinutes(6), "HTTP-date Retry-After");
secondary.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromDays(3));
Check(UpdatePolicy.RetryAt(secondary, now) == now.AddHours(24), "far-future Retry-After seconds is capped at 24 hours");
secondary.Headers.RetryAfter = new RetryConditionHeaderValue(now.AddDays(5));
Check(UpdatePolicy.RetryAt(secondary, now) == now.AddHours(24), "far-future Retry-After date is capped at 24 hours");
secondary.Headers.RetryAfter = new RetryConditionHeaderValue(now.AddMinutes(-5));
Check(UpdatePolicy.RetryAt(secondary, now) == now.AddMinutes(1), "expired retry date keeps the minimum pause");
response.Headers.Remove("X-RateLimit-Reset");
response.Headers.Add("X-RateLimit-Reset", "253402300799");
Check(UpdatePolicy.RetryAt(response, now) == now.AddHours(24), "far-future reset epoch is capped at 24 hours");
var normalized = UpdatePolicy.CapRetry(now.AddDays(20), now);
Check(normalized == now.AddHours(24) && UpdatePolicy.Next(true, due, normalized) == normalized,
    "saved oversized cooldown is bounded without letting manual checks bypass it");
var throttled = new UpdateLimitException(due, HttpStatusCode.TooManyRequests);
Check(UpdatePolicy.Explain(throttled).Contains("limited"), "throttle distinguished from network failure");
Check(UpdatePolicy.FailureDetail(throttled) == "UpdateLimitException; http_status=429", "throttle log preserves status code");
Check(UpdatePolicy.FailureDetail(new HttpRequestException("not for logs", null, HttpStatusCode.Forbidden))
    == "HttpRequestException; http_status=403", "HTTP status is logged without exception details");
Check(UpdatePolicy.FailureDetail(new TimeoutException("not for logs")) == "TimeoutException", "offline log contains no URL or request details");
Check(UpdatePolicy.Explain(new HttpRequestException()).Contains("connection"), "offline");
Check(UpdatePolicy.Explain(new TimeoutException()).Contains("timed out"), "timeout");
Check(UpdatePolicy.Explain(new MissingFeedException()).Contains("No complete"), "missing manifest isn't current");

const string id = "PLEXFX.Trimbox";
var full = new VelopackAsset { PackageId = id, Type = VelopackAssetType.Full };
var delta = new VelopackAsset { PackageId = id, Type = VelopackAssetType.Delta };
var other = new VelopackAsset { PackageId = "Other", Type = VelopackAssetType.Full };
var source = new FixtureSource();
var feed = new CheckedFeed(source);
await Reject<MissingFeedException>(() => feed.GetReleaseFeed(null, id, "win"), "empty feed refused");
source.Assets = [other, delta];
await Reject<MissingFeedException>(() => feed.GetReleaseFeed(null, id, "win"), "no matching full package refused");
source.Assets = [other, delta, full];
var result = await feed.GetReleaseFeed(null, id, "win");
Check(result.Assets.Length == 2 && result.Assets.Contains(full), "only Trimbox entries retained");
Check(!feed.Rebuilt, "mere availability of delta does not confer trust");
await feed.DownloadReleaseEntry(null, delta, "", null, default);
Check(feed.Rebuilt, "delta actually fetched");
await feed.DownloadReleaseEntry(null, full, "", null, default);
Check(!feed.Rebuilt, "full fallback requires full hash");
await feed.GetReleaseFeed(null, id, "win");
Check(!feed.Rebuilt, "new check resets transfer state");

// Use the real Velopack manager and an isolated test locator; no installed app or network involved.
var packages = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "test-packages")).FullName;
var candidate = new VelopackAsset
{
    Version = SemanticVersion.Parse("0.4.4-beta1"), PackageId = id, Type = VelopackAssetType.Full,
    FileName = "PLEXFX.Trimbox-0.4.4-beta1-full.nupkg", SHA256 = new string('A', 64),
};
source.Assets = [candidate];
UpdateManager Manager(string current) => new UpdateManager(feed, new UpdateOptions { ExplicitChannel = "win" },
    new Velopack.Locators.TestVelopackLocator(id, current, packages));
var previous = Manager("0.4.3-beta1");
var plan = await previous.CheckForUpdatesAsync();
Check(plan?.TargetFullRelease == candidate, "Velopack previous beta discovers 0.4.4 candidate");
Check(await Manager("0.4.4-beta1").CheckForUpdatesAsync() == null, "Velopack current version does not prompt");
source.Assets = [];
await Reject<MissingFeedException>(() => previous.CheckForUpdatesAsync(), "Velopack missing release cannot claim up-to-date");

var dir = AppContext.BaseDirectory;
const string name = "fixture.bin";
var file = Path.Combine(dir, name);
await File.WriteAllTextAsync(file, "test fixture");
var hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(file)));
await Reject<InvalidDataException>(() => VerifiedPackage.OpenAsync(dir, name, new string('0', 64), false, default), "hash mismatch refused");
await Reject<OperationCanceledException>(() => VerifiedPackage.OpenAsync(dir, name, hash, false, new CancellationToken(true)), "shutdown cancels verification");
using (var verified = await VerifiedPackage.OpenAsync(dir, name, hash, false, default))
{
    Check(verified.Matches(name, hash), "verified package eligible for handoff");
    Check(!verified.Matches(name, "different") && !verified.Matches("different", hash), "wrong metadata prevents handoff");
    if (OperatingSystem.IsWindows())
        await Reject<IOException>(() => { using var writer = File.Open(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite); return Task.CompletedTask; },
            "Windows keeps package read-only through handoff");
}
using (var writer = File.Open(file, FileMode.Open, FileAccess.Write, FileShare.None))
    Check(writer.CanWrite, "verification handle released on close");
using (var rebuilt = await VerifiedPackage.OpenAsync(dir, name, "published-full-hash", true, default))
    Check(rebuilt.Matches(name, hash), "verified delta retains its own reconstructed hash");
Check(File.Exists(file), "verification cannot evict a non-update file");
string cachedName = candidate.FileName;
string cachedFile = Path.Combine(packages, cachedName);
await File.WriteAllTextAsync(cachedFile, "damaged update fixture");
await Reject<InvalidDataException>(() => VerifiedPackage.OpenAsync(packages, cachedName, "bad manifest", false, default),
    "invalid expected hash is rejected");
Check(File.Exists(cachedFile), "invalid manifest cannot evict cache");
await Reject<OperationCanceledException>(() => VerifiedPackage.OpenAsync(packages, cachedName, hash, false, new CancellationToken(true)),
    "canceled checksum does not evict cache");
Check(File.Exists(cachedFile), "canceled verification preserves cache");
if (OperatingSystem.IsWindows())
{
    Exception evictionFailure = null;
    using (var otherReader = File.Open(cachedFile, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        await Reject<InvalidDataException>(() => VerifiedPackage.OpenAsync(packages, cachedName, hash, false, default, ex => evictionFailure = ex),
            "another verifier's read pin still prevents eviction");
        Check(evictionFailure is IOException && File.Exists(cachedFile), "in-use package is preserved and failure reported");
    }
}
await Reject<InvalidDataException>(() => VerifiedPackage.OpenAsync(packages, cachedName, hash, false, default), "damaged cache is rejected");
Check(!File.Exists(cachedFile), "damaged cached package is removed for a fresh download");
File.Copy(file, cachedFile);
using (var fresh = await VerifiedPackage.OpenAsync(packages, cachedName, hash, false, default))
    Check(fresh.Matches(cachedName, hash), "fresh replacement verifies on retry");
await Reject<InvalidDataException>(() => VerifiedPackage.OpenAsync(packages, "../fixture.bin", hash, false, default),
    "path traversal is refused");
Check(File.Exists(file), "cache eviction stays inside the package directory");
Console.WriteLine($"Passed {passed} updater checks; no live requests, installs, or settings writes.");

sealed class FixtureSource : IUpdateSource
{
    public VelopackAsset[] Assets = [];
    public Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string appId, string channel,
        Guid? stagingId = null, VelopackAsset latestLocalRelease = null) =>
        Task.FromResult(new VelopackAssetFeed { Assets = Assets });
    public Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile,
        Action<int> progress, CancellationToken cancelToken) => Task.CompletedTask;
}
