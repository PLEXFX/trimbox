using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace ScreenboxTrim;

/// <summary>
/// Small still frames for the seek bar preview. One background ffmpeg pass decodes only keyframes
/// (fast, even on large HEVC captures), at most one frame per step, and writes them to a cache folder.
/// Frames appear as they are written, so the preview works before the pass finishes.
/// </summary>
public sealed partial class PreviewFrames : IDisposable
{
    public const int FrameWidth = 240;
    private readonly List<double> _times = new();
    private readonly Dictionary<int, BitmapImage> _images = new();
    private readonly Queue<int> _imageOrder = new();
    private readonly object _lock = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly string _folder;

    public double Aspect { get; }

    private PreviewFrames(string folder, double aspect) { _folder = folder; Aspect = aspect; }

    // Both the hover preview and the Trim filmstrip request frames on the UI thread.
    // Watching a video alone should never launch an extra decoder.
    private Action _start;

    public static PreviewFrames Create(string ffmpeg, string path, double duration, int width, int height)
    {
        double aspect = width > 0 && height > 0 ? width / (double)height : 16.0 / 9;
        var root = Path.Combine(App.DataDir, "Previews");
        var folder = Path.Combine(root, Key(path));
        var frames = new PreviewFrames(folder, aspect);
        frames._start = () => _ = Task.Run(() => frames.RunAsync(ffmpeg, path, duration, root), frames._cts.Token);
        return frames;
    }

    private static string Key(string path)
    {
        var fi = new FileInfo(path);
        var raw = $"{path.ToLowerInvariant()}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}|{FrameWidth}";
        return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(raw)))[..16];
    }

    [GeneratedRegex(@"pts_time:\s*(-?[0-9.]+)")]
    private static partial Regex PtsTime();

    private async Task RunAsync(string ffmpeg, string path, double duration, string root)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            var index = Path.Combine(_folder, "index.txt");
            if (File.Exists(index))
            {
                lock (_lock)
                    foreach (var line in File.ReadAllLines(index))
                        if (double.TryParse(line, NumberStyles.Float, CultureInfo.InvariantCulture, out var t)) _times.Add(t);
                try { Directory.SetLastWriteTimeUtc(_folder, DateTime.UtcNow); } catch { }
                App.Event("preview.cached", $"frames={_times.Count}");
                return;
            }
            Prune(root);
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
            Directory.CreateDirectory(_folder);

            // At most ~600 frames however long the video is, and at most one a second.
            double step = Math.Max(1, duration / 600);
            string select = $"select='isnan(prev_selected_t)+gte(t-prev_selected_t\\,{step.ToString("0.###", CultureInfo.InvariantCulture)})'";
            var psi = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };
            foreach (var a in new[]
            {
                "-hide_banner", "-nostdin", "-skip_frame", "nokey", "-i", path, "-an", "-sn", "-dn",
                "-vf", $"{select},scale={FrameWidth}:-2:flags=fast_bilinear,showinfo",
                "-fps_mode", "passthrough", "-q:v", "5", Path.Combine(_folder, "%05d.jpg"),
            }) psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc == null) return;
            try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            using var reg = _cts.Token.Register(() => { try { proc.Kill(true); } catch { } });
            _ = proc.StandardOutput.ReadToEndAsync();
            string l;
            while ((l = await proc.StandardError.ReadLineAsync()) != null)
            {
                if (!l.Contains("Parsed_showinfo")) continue;
                var m = PtsTime().Match(l);
                if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var t))
                    lock (_lock) _times.Add(Math.Max(0, t));
            }
            await proc.WaitForExitAsync();
            if (_cts.IsCancellationRequested || proc.ExitCode != 0)
            {
                App.Event("preview.stopped", $"exit={(_cts.IsCancellationRequested ? "cancelled" : proc.ExitCode.ToString())}; frames={_times.Count}");
                try { Directory.Delete(_folder, true); } catch { }
                return;
            }
            lock (_lock) File.WriteAllLines(index, _times.Select(t => t.ToString("0.###", CultureInfo.InvariantCulture)));
            App.Event("preview.complete", $"elapsedMs={watch.ElapsedMilliseconds}; frames={_times.Count}");
        }
        catch (Exception ex) { App.Log("preview", ex); }
    }

    /// <summary>Keeps the 20 newest preview folders.</summary>
    private static void Prune(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            foreach (var old in new DirectoryInfo(root).GetDirectories().OrderByDescending(d => d.LastWriteTimeUtc).Skip(20))
                try { old.Delete(true); } catch { }
        }
        catch { }
    }

    /// <summary>The frame nearest to (at or before) a time, or null if none is ready yet. UI thread only.</summary>
    public ImageSource FrameAt(double seconds)
    {
        var start = _start;
        _start = null;
        start?.Invoke();
        int i;
        lock (_lock)
        {
            if (_times.Count == 0) return null;
            i = _times.BinarySearch(seconds);
            if (i < 0) i = Math.Max(0, ~i - 1);
            // The newest frame may still be being written
            if (i >= _times.Count - 1 && i > 0 && !File.Exists(Path.Combine(_folder, "index.txt"))) i--;
        }
        if (_images.TryGetValue(i, out var cached)) return cached;
        var file = Path.Combine(_folder, (i + 1).ToString("00000") + ".jpg");
        if (!File.Exists(file)) return null;
        var image = new BitmapImage { DecodePixelWidth = FrameWidth, UriSource = new Uri(file) };
        _images[i] = image;
        _imageOrder.Enqueue(i);
        while (_imageOrder.Count > 96) _images.Remove(_imageOrder.Dequeue());
        return image;
    }

    public void Dispose() => _ = _cts.CancelAsync();
}
