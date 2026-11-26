using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ScreenboxTrim;

/// <summary>
/// The frames a video card flips through on hover: 12 small stills spread evenly over the video. One short ffmpeg
/// run makes all 12 by jumping to the nearest keyframe for each (no full decode), so even a large HEVC capture takes
/// about a second. Kept in a cache folder (the newest 300 videos), so the second hover is instant. One run at a time,
/// at low priority, so hovering across many cards never loads the PC.
/// </summary>
public static class CardPreview
{
    public const int Count = 12, FrameWidth = 224;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, Task<string[]>> Jobs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The 12 frame files, or null if they could not be made. Safe to call again while a run is going.</summary>
    public static Task<string[]> GetAsync(string ffmpeg, string path, double duration)
    {
        lock (Jobs)
        {
            if (Jobs.TryGetValue(path, out var job) && !job.IsFaulted && !(job.IsCompleted && job.Result == null)) return job;
            return Jobs[path] = Task.Run(() => MakeAsync(ffmpeg, path, duration));
        }
    }

    private static async Task<string[]> MakeAsync(string ffmpeg, string path, double duration)
    {
        try
        {
            string root = Path.Combine(App.DataDir, "CardPreviews");
            string folder = Path.Combine(root, Key(path));
            var files = Enumerable.Range(1, Count).Select(i => Path.Combine(folder, i.ToString("00") + ".jpg")).ToArray();
            string done = Path.Combine(folder, "done.txt");
            if (File.Exists(done) && files.All(File.Exists))
            {
                try { Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow); } catch { }
                return files;
            }
            await Gate.WaitAsync();
            try
            {
                Prune(root);
                Directory.CreateDirectory(folder);
                var watch = Stopwatch.StartNew();
                var psi = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                foreach (var a in new[] { "-hide_banner", "-nostdin", "-loglevel", "error", "-y" }) psi.ArgumentList.Add(a);
                for (int i = 0; i < Count; i++)
                {
                    double at = duration * (i + 0.5) / Count;
                    foreach (var a in new[] { "-skip_frame", "nokey", "-noaccurate_seek", "-ss", at.ToString("0.###", CultureInfo.InvariantCulture), "-i", path })
                        psi.ArgumentList.Add(a);
                }
                for (int i = 0; i < Count; i++)
                    foreach (var a in new[] { "-map", $"{i}:v:0", "-frames:v", "1", "-vf", $"scale={FrameWidth}:-2:flags=fast_bilinear:out_range=full,format=yuvj420p", "-q:v", "5", files[i] })
                        psi.ArgumentList.Add(a);
                using var proc = Process.Start(psi);
                if (proc == null) return null;
                try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                _ = proc.StandardOutput.ReadToEndAsync();
                var errors = proc.StandardError.ReadToEndAsync();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                try { await proc.WaitForExitAsync(timeout.Token); }
                catch (OperationCanceledException) { try { proc.Kill(true); } catch { } }
                // A spot past the last keyframe has nothing to jump to and makes no frame: it shows the nearest one made
                int made = files.Count(File.Exists);
                if (made > 0)
                    for (int i = 0; i < Count; i++)
                    {
                        if (File.Exists(files[i])) continue;
                        var near = Enumerable.Range(1, Count).SelectMany(d => new[] { i - d, i + d }).First(j => j >= 0 && j < Count && File.Exists(files[j]));
                        File.Copy(files[near], files[i], true);
                    }
                bool ok = proc.HasExited && made > 0;
                string why = ok ? "" : (await errors).Trim();
                App.Event("cardpreview." + (ok ? "made" : "failed"), $"elapsedMs={watch.ElapsedMilliseconds}; frames={made}; exit={(proc.HasExited ? proc.ExitCode.ToString() : "killed")} {why}");
                if (!ok) return null;
                File.WriteAllText(done, "");
                return files;
            }
            finally { Gate.Release(); }
        }
        catch (Exception ex) { App.Log("card preview", ex); return null; }
    }

    private static string Key(string path)
    {
        var fi = new FileInfo(path);
        var raw = $"{path.ToLowerInvariant()}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}|{FrameWidth}|{Count}";
        return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(raw)))[..16];
    }

    private static void Prune(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            foreach (var old in new DirectoryInfo(root).GetDirectories().OrderByDescending(d => d.LastWriteTimeUtc).Skip(300))
                try { old.Delete(true); } catch { }
        }
        catch { }
    }
}
