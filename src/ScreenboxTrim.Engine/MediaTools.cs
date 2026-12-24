using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace ScreenboxTrim.Engine;

/// <summary>A span of the source to keep, in seconds.</summary>
public readonly record struct Piece(double Start, double End)
{
    public double Length => End - Start;
}

public readonly record struct MediaChapter(double Start, string Title);

public sealed record MediaInfo(double Duration, int Width, int Height, string VideoCodec, long SizeBytes,
    double VideoBitrate = 0, double AudioBitrate = 0, bool HasAudio = false, double FrameRate = 0)
{
    public IReadOnlyList<MediaChapter> Chapters { get; init; } = Array.Empty<MediaChapter>();
    /// <summary>ffprobe codec names of every audio stream ("aac", "wmav2", "pcm_s16le" ...).</summary>
    public IReadOnlyList<string> AudioCodecs { get; init; } = Array.Empty<string>();
    /// <summary>ffprobe codec names of every subtitle stream ("subrip", "hdmv_pgs_subtitle" ...).</summary>
    public IReadOnlyList<string> SubtitleCodecs { get; init; } = Array.Empty<string>();
}

/// <summary>Runs ffmpeg and ffprobe: lossless multi-cut, HEVC compression, probing and checking.</summary>
public sealed class MediaTools
{
    public string Ffmpeg { get; }
    public string Ffprobe { get; }

    public MediaTools(string ffmpeg, string ffprobe)
    {
        Ffmpeg = ffmpeg;
        Ffprobe = ffprobe;
    }

    /// <summary>Finds ffmpeg next to the app, in a tools folder beside it, or in the project's tools folder.</summary>
    public static MediaTools Locate(string? extraFolder = null)
    {
        var candidates = new List<string>();
        if (extraFolder != null) candidates.Add(extraFolder);
        candidates.Add(AppContext.BaseDirectory);
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "tools"));
        foreach (var dir in candidates)
        {
            var ff = Path.Combine(dir, "ffmpeg.exe");
            var fp = Path.Combine(dir, "ffprobe.exe");
            if (File.Exists(ff) && File.Exists(fp)) return new MediaTools(ff, fp);
        }
        throw new FileNotFoundException("ffmpeg.exe and ffprobe.exe were not found next to the app.");
    }

    // ---------- probing ----------

    public async Task<MediaInfo> ProbeAsync(string path, CancellationToken ct = default)
    {
        var (_, output, _) = await RunAsync(Ffprobe,
            new[] { "-v", "error",
                    "-show_entries", "stream=codec_type,codec_name,width,height,bit_rate,avg_frame_rate,r_frame_rate:format=duration,size,bit_rate:chapter=start_time:chapter_tags=title",
                    "-of", "json", path }, ct);
        using var doc = System.Text.Json.JsonDocument.Parse(output);
        var root = doc.RootElement;
        static double Num(System.Text.Json.JsonElement e, string name)
        {
            if (e.TryGetProperty(name, out var v))
            {
                if (v.ValueKind == System.Text.Json.JsonValueKind.Number) return v.GetDouble();
                if (v.ValueKind == System.Text.Json.JsonValueKind.String &&
                    double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
            }
            return 0;
        }
        // "30000/1001" or "25/1"; 0/0 means unknown
        static double Rate(System.Text.Json.JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out var v) || v.ValueKind != System.Text.Json.JsonValueKind.String) return 0;
            var parts = (v.GetString() ?? "").Split('/');
            if (parts.Length == 2 &&
                double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var n) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d > 0 && n > 0) return n / d;
            return 0;
        }
        string vcodec = ""; int w = 0, h = 0; double vbr = 0, abr = 0, fps = 0; bool hasAudio = false, haveVideo = false;
        var audioCodecs = new List<string>();
        var subtitleCodecs = new List<string>();
        if (root.TryGetProperty("streams", out var streams))
            foreach (var s in streams.EnumerateArray())
            {
                string type = s.TryGetProperty("codec_type", out var t) ? t.GetString() ?? "" : "";
                string codec = s.TryGetProperty("codec_name", out var cn) ? cn.GetString() ?? "" : "";
                if (type == "audio") audioCodecs.Add(codec);
                else if (type == "subtitle") subtitleCodecs.Add(codec);
                if (type == "video" && !haveVideo)
                {
                    haveVideo = true;
                    vcodec = s.TryGetProperty("codec_name", out var c) ? c.GetString() ?? "" : "";
                    w = (int)Num(s, "width"); h = (int)Num(s, "height"); vbr = Num(s, "bit_rate");
                    fps = Rate(s, "avg_frame_rate"); if (fps <= 0) fps = Rate(s, "r_frame_rate");
                }
                else if (type == "audio" && !hasAudio)
                {
                    hasAudio = true; abr = Num(s, "bit_rate");
                }
            }
        double dur = 0, size = 0, fbr = 0;
        if (root.TryGetProperty("format", out var fmt)) { dur = Num(fmt, "duration"); size = Num(fmt, "size"); fbr = Num(fmt, "bit_rate"); }
        if (vbr <= 0 && fbr > 0) vbr = Math.Max(0, fbr - (hasAudio ? (abr > 0 ? abr : 128_000) : 0));
        var chapters = new List<MediaChapter>();
        if (root.TryGetProperty("chapters", out var entries) && entries.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var entry in entries.EnumerateArray())
            {
                if (!entry.TryGetProperty("start_time", out var time) ||
                    !double.TryParse(time.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double start) ||
                    !double.IsFinite(start) || start < 0 || (dur > 0 && start >= dur)) continue;
                string title = "";
                if (entry.TryGetProperty("tags", out var tags))
                    foreach (var tag in tags.EnumerateObject())
                        if (tag.Name.Equals("title", StringComparison.OrdinalIgnoreCase) && tag.Value.ValueKind == System.Text.Json.JsonValueKind.String)
                        {
                            title = tag.Value.GetString()!.Trim();
                            break;
                        }
                chapters.Add(new MediaChapter(start, title));
            }
        }
        return new MediaInfo(dur, w, h, vcodec, (long)size, vbr, abr, hasAudio, fps)
        {
            AudioCodecs = audioCodecs,
            SubtitleCodecs = subtitleCodecs,
            Chapters = chapters.OrderBy(c => c.Start).DistinctBy(c => c.Start)
                .Select((c, i) => string.IsNullOrWhiteSpace(c.Title) ? c with { Title = $"Chapter {i + 1}" } : c)
                .ToArray()
        };
    }

    /// <summary>Times (seconds) of every keyframe in the first video stream. Reads packets only, no decoding.</summary>
    public async Task<IReadOnlyList<double>> KeyframesAsync(string path, CancellationToken ct = default)
    {
        using var proc = Process.Start(NewStart(Ffprobe,
            new[] { "-v", "error", "-select_streams", "v:0", "-show_entries", "packet=pts_time,flags",
                    "-of", "csv=p=0", path })) ?? throw new InvalidOperationException(Ffprobe + " did not start.");
        // Runs beside playback, so it gives way to it
        try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        using var reg = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(true); } catch { } });
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        var list = new List<double>();
        try
        {
            // One line per packet: read as they arrive, a long recording lists hundreds of thousands
            while (await proc.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                var parts = line.Trim().Split(',');
                if (parts.Length >= 2 && parts[1].StartsWith("K") &&
                    double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var t))
                    list.Add(t);
            }
            await proc.WaitForExitAsync(ct);
            ct.ThrowIfCancellationRequested();
        }
        finally
        {
            if (!proc.HasExited) { try { proc.Kill(true); } catch { } }
            await proc.WaitForExitAsync(CancellationToken.None);
            try { await errTask; } catch (OperationCanceledException) { }
        }
        list.Sort();
        return list;
    }

    // ---------- lossless cut ----------

    /// <summary>Joins the kept pieces of the source into one file without re-encoding.
    /// Cuts land on the keyframe at or before each start, so a piece can begin a little early.</summary>
    public async Task CutAsync(string source, IReadOnlyList<Piece> keep, string output,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (keep.Count == 0) throw new ArgumentException("Nothing to keep.", nameof(keep));
        var list = Path.Combine(Path.GetTempPath(), "screenbox-trim-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            var sb = new StringBuilder("ffconcat version 1.0\n");
            var escaped = source.Replace("\\", "/").Replace("'", "'\\''");
            foreach (var p in keep)
            {
                sb.Append("file '").Append(escaped).Append("'\n");
                sb.Append("inpoint ").Append(p.Start.ToString("0.######", CultureInfo.InvariantCulture)).Append('\n');
                sb.Append("outpoint ").Append(p.End.ToString("0.######", CultureInfo.InvariantCulture)).Append('\n');
            }
            await File.WriteAllTextAsync(list, sb.ToString(), new UTF8Encoding(false), ct);

            var total = keep.Sum(p => p.Length);
            await RunFfmpegAsync(new[]
            {
                "-y", "-f", "concat", "-safe", "0", "-i", list,
                "-map", "0:v", "-map", "0:a?", "-map", "0:s?", "-dn",
                "-c", "copy", "-avoid_negative_ts", "make_zero", output
            }, total, progress, ct);
        }
        finally { TryDelete(list); }
    }

    // ---------- compression ----------

    /// <summary>Maps the 1 to 100 quality slider (higher is better) to an encoder quality value.</summary>
    public static int QualityToCq(int quality)
    {
        quality = Math.Clamp(quality, 1, 100);
        return (int)Math.Round(40 - quality / 100.0 * 20); // 100 -> 20, 75 -> 25, 50 -> 30, 25 -> 35, 1 -> 40
    }

    /// <summary>Whether this PC's NVIDIA encoder really works (not just listed).</summary>
    public async Task<bool> HasHardwareHevcAsync(CancellationToken ct = default)
    {
        try
        {
            var (code, _, _) = await RunAsync(Ffmpeg,
                new[] { "-v", "error", "-f", "lavfi", "-i", "color=c=black:s=256x256:d=0.2", "-c:v", "hevc_nvenc", "-f", "null", "-" }, ct);
            return code == 0;
        }
        catch { return false; }
    }

    public static string CompressedExtension(string sourcePath)
    {
        var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
        return ext is ".mp4" or ".mkv" or ".mov" or ".m4v" ? ext : ".mp4";
    }

    /// <summary>Re-encodes the video to HEVC (H.265) and copies the audio.</summary>
    public async Task CompressAsync(string source, int quality, string output, double duration,
        bool hardware, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var cq = QualityToCq(quality);
        // What the source holds decides what can be copied as it is into the new file (2026-12-09)
        var info = await ProbeAsync(source, ct);
        var (audio, subtitles) = CompressStreams(info, Path.GetExtension(output));
        List<string> Args(bool gpu)
        {
            var args = new List<string> { "-y", "-i", source, "-map", "0:v:0", "-map", "0:a?" };
            if (subtitles != null) args.AddRange(new[] { "-map", "0:s?" });
            args.Add("-dn");
            if (gpu)
                args.AddRange(new[] { "-c:v", "hevc_nvenc", "-preset", "p5", "-tune", "hq", "-rc", "vbr",
                                      "-cq", cq.ToString(), "-b:v", "0" });
            else
                args.AddRange(new[] { "-c:v", "libx265", "-preset", "medium", "-crf", (cq + 2).ToString() });
            args.AddRange(new[] { "-tag:v", "hvc1" });
            args.AddRange(audio);
            if (subtitles != null) args.AddRange(new[] { "-c:s", subtitles });
            if (Path.GetExtension(output).ToLowerInvariant() is ".mp4" or ".mov" or ".m4v")
                args.AddRange(new[] { "-movflags", "+faststart" });
            args.Add(output);
            return args;
        }
        try { await RunFfmpegAsync(Args(hardware), duration, progress, ct); }
        // The graphics card's encoder can refuse a file the quick test passed (10-bit 4:2:2, very large pictures, no
        // free encoder session): do it on the processor instead of failing the save, as social copies already did
        catch (InvalidOperationException) when (hardware && !ct.IsCancellationRequested)
        {
            TryDelete(output);
            await RunFfmpegAsync(Args(false), duration, progress, ct);
        }
    }

    /// <summary>
    /// The audio and subtitle settings for a compress into <paramref name="extension"/>. Sound is copied when that file
    /// type can hold it and turned into AAC when it cannot: before, a WMV (wmav2), an AVI with PCM sound or a WebM with
    /// Vorbis failed the whole save. Subtitles: copied into MKV; text ones become MP4 text; picture subtitles (Blu-ray,
    /// DVD) cannot go into MP4, so they are left out instead of failing. Null subtitles means none are kept.
    /// </summary>
    public static (string[] Audio, string? Subtitles) CompressStreams(MediaInfo info, string extension)
    {
        string ext = extension.ToLowerInvariant();
        if (ext == ".mkv") return (new[] { "-c:a", "copy" }, info.SubtitleCodecs.Count > 0 ? "copy" : null);
        var mp4Audio = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "aac", "mp3", "ac3", "eac3", "alac", "opus", "flac" };
        bool movPcm(string codec) => ext == ".mov" && codec.StartsWith("pcm_", StringComparison.OrdinalIgnoreCase);
        bool copyAudio = info.AudioCodecs.All(codec => mp4Audio.Contains(codec) || movPcm(codec));
        var audio = copyAudio ? new[] { "-c:a", "copy" } : new[] { "-c:a", "aac", "-b:a", "192k" };
        var text = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "subrip", "srt", "ass", "ssa", "mov_text", "webvtt", "text" };
        string? subtitles = info.SubtitleCodecs.Count > 0 && info.SubtitleCodecs.All(text.Contains) ? "mov_text" : null;
        return (audio, subtitles);
    }

    public const long SocialMaxBytes = 20_000_000;

    // Prefer motion at 720p or better. Below that budget, spend bits on detail.
    // Scale by pixel area so ultrawide and portrait sources keep their shape.
    public static (int Width, int Height, double Fps) SocialFormat(MediaInfo info, long rate)
    {
        int w = info.Width, h = info.Height;
        if (w < 2 || h < 2) throw new InvalidDataException("Cannot read video dimensions.");
        double pixels = (double)w * h;
        double fps = info.FrameRate > 0 && double.IsFinite(info.FrameRate) ? Math.Min(info.FrameRate, 60) : 30;
        const double bitsPerPixel = 0.065;
        if (rate < Math.Min(pixels, 1280 * 720) * fps * bitsPerPixel)
            fps = Math.Min(fps, 30);
        double budget = rate / (fps * bitsPerPixel);
        double area = budget >= pixels && pixels <= 1920 * 1080 ? pixels :
            budget >= 1920 * 1080 ? 1920 * 1080 : budget >= 1280 * 720 ? 1280 * 720 :
            budget >= 960 * 540 ? 960 * 540 : budget >= 640 * 360 ? 640 * 360 : 426 * 240;
        double factor = Math.Min(1, Math.Sqrt(area / pixels));
        int Even(int value) => Math.Max(2, (int)Math.Round(value * factor / 2) * 2);
        return (Even(w), Even(h), fps);
    }

    /// <summary>Encode a separate size-limited copy in the source codec and container.</summary>
    public async Task CompressSocialAsync(string source, string output, MediaInfo info, bool hardware,
        IProgress<double>? progress, CancellationToken ct)
    {
        if (!double.IsFinite(info.Duration) || info.Duration <= 0)
            throw new InvalidDataException("Trimbox could not read the video duration.");
        var encoders = info.VideoCodec switch
        {
            "h264" => ("h264_nvenc", "libx264"),
            "hevc" => ("hevc_nvenc", "libx265"),
            "av1" => ("av1_nvenc", "libsvtav1"),
            _ => throw new InvalidDataException("Social compression supports H.264, HEVC and AV1 videos without changing the video format.")
        };
        const int audioRate = 96_000;
        long rate = (long)(19_000_000d * 8 / info.Duration) - (info.HasAudio ? audioRate : 0);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (rate < 40_000)
                throw new InvalidDataException("This video is too long to fit under 20 MB. Try a shorter cut.");
            var format = SocialFormat(info, rate);
            string fps = format.Fps.ToString("0.######", CultureInfo.InvariantCulture);
            string filter = $"fps={fps}";
            if (format.Width != info.Width || format.Height != info.Height)
                filter += $",scale={format.Width}:{format.Height}:flags=lanczos";
            async Task EncodeAsync(bool gpu)
            {
                var args = new List<string> { "-y", "-i", source, "-map", "0:v:0", "-map", "0:a:0?",
                    "-vf", filter, "-c:v", gpu ? encoders.Item1 : encoders.Item2,
                    "-b:v", rate.ToString(CultureInfo.InvariantCulture),
                    "-c:a", "aac", "-b:a", audioRate.ToString(CultureInfo.InvariantCulture) };
                if (gpu) args.AddRange(new[] { "-preset", "p5", "-rc", "vbr",
                    "-maxrate", (rate * 12 / 10).ToString(CultureInfo.InvariantCulture),
                    "-bufsize", rate.ToString(CultureInfo.InvariantCulture) });
                else if (info.VideoCodec == "av1") args.AddRange(new[] { "-preset", "10" });
                else args.AddRange(new[] { "-preset", "fast" });
                if (Path.GetExtension(output).ToLowerInvariant() is ".mp4" or ".mov" or ".m4v")
                    args.AddRange(new[] { "-movflags", "+faststart" });
                args.Add(output);
                await RunFfmpegAsync(args, info.Duration, progress, ct);
            }
            try { await EncodeAsync(hardware); }
            catch (InvalidOperationException) when (hardware)
            {
                ct.ThrowIfCancellationRequested();
                hardware = false;
                await EncodeAsync(false);
            }
            long actual = new FileInfo(output).Length;
            if (actual < SocialMaxBytes) return;
            double soundBytes = info.HasAudio ? audioRate * info.Duration / 8 : 0;
            rate = (long)(rate * Math.Max(0, 18_000_000d - soundBytes) / Math.Max(1, actual - soundBytes));
        }
        throw new InvalidDataException("The export could not fit under 20 MB. Try a shorter cut.");
    }

    /// <summary>Estimates the compressed file size by encoding a few short samples at the chosen quality.</summary>
    public async Task<long> EstimateCompressedSizeAsync(string source, MediaInfo info, int quality, bool hardware,
        double keptSeconds, CancellationToken ct = default)
    {
        double video = await MeasureVideoBytesPerSecondAsync(source, info, QualityToCq(quality), hardware, ct) * keptSeconds;
        double audio = info.HasAudio ? (info.AudioBitrate > 0 ? info.AudioBitrate : 128_000) / 8.0 * keptSeconds : 0;
        return (long)(video + audio);
    }

    /// <summary>Encodes three short samples (the video only) at this encoder quality and returns the video bytes per second they came to.</summary>
    public async Task<double> MeasureVideoBytesPerSecondAsync(string source, MediaInfo info, int cq, bool hardware,
        CancellationToken ct = default)
    {
        // Three short samples from different parts of the video, encoded at the same time
        const double sample = 2.0;
        var starts = new List<double>();
        bool whole = info.Duration <= sample * 3;
        if (whole) starts.Add(0);
        else foreach (var f in new[] { 0.2, 0.5, 0.8 }) starts.Add(Math.Max(0, info.Duration * f - sample / 2));
        double len = whole ? info.Duration : sample;

        async Task<long> EncodeSample(double s)
        {
            var tmp = Path.Combine(Path.GetTempPath(), "screenbox-trim-est-" + Guid.NewGuid().ToString("N") + ".mkv");
            try
            {
                var args = new List<string> { "-hide_banner", "-v", "error", "-y",
                    "-ss", s.ToString("0.###", CultureInfo.InvariantCulture), "-t", len.ToString("0.###", CultureInfo.InvariantCulture),
                    "-i", source, "-map", "0:v:0", "-an", "-sn", "-dn" };
                if (hardware) args.AddRange(new[] { "-c:v", "hevc_nvenc", "-preset", "p5", "-tune", "hq", "-rc", "vbr", "-cq", cq.ToString(), "-b:v", "0" });
                else args.AddRange(new[] { "-c:v", "libx265", "-preset", "veryfast", "-crf", (cq + 2).ToString() });
                args.Add(tmp);
                var (code, _, _) = await RunAsync(Ffmpeg, args, ct);
                return code == 0 && File.Exists(tmp) ? new FileInfo(tmp).Length : 0;
            }
            finally { TryDelete(tmp); }
        }

        var sizes = await Task.WhenAll(starts.Select(EncodeSample));
        long bytes = sizes.Where(b => b > 0).Sum();
        double seconds = sizes.Count(b => b > 0) * len;
        if (seconds <= 0) throw new InvalidOperationException("Could not estimate the size.");
        return bytes / seconds;
    }

    // ---------- checking ----------

    /// <summary>Opens the result, compares its length to what was expected, and decodes the first and last seconds.</summary>
    public async Task<(bool Ok, string Message)> VerifyAsync(string path, double expectedDuration,
        double toleranceSeconds, CancellationToken ct = default)
    {
        if (!File.Exists(path) || new FileInfo(path).Length == 0) return (false, "The new file is empty.");
        MediaInfo info;
        try { info = await ProbeAsync(path, ct); }
        catch (Exception ex) { return (false, "The new file could not be opened: " + ex.Message); }
        if (info.Duration <= 0) return (false, "The new file has no length.");
        if (Math.Abs(info.Duration - expectedDuration) > toleranceSeconds)
            return (false, $"The new file is {info.Duration:0.0} s long but {expectedDuration:0.0} s was expected.");

        var (c1, _, e1) = await RunAsync(Ffmpeg, new[] { "-v", "error", "-t", "3", "-i", path, "-f", "null", "-" }, ct);
        if (c1 != 0 || e1.Trim().Length > 0) return (false, "The start of the new file does not play cleanly.");
        var (c2, _, e2) = await RunAsync(Ffmpeg, new[] { "-v", "error", "-sseof", "-3", "-i", path, "-f", "null", "-" }, ct);
        if (c2 != 0 || e2.Trim().Length > 0) return (false, "The end of the new file does not play cleanly.");
        return (true, "Checked");
    }

    // ---------- process plumbing ----------

    private async Task RunFfmpegAsync(IEnumerable<string> args, double totalSeconds, IProgress<double>? progress, CancellationToken ct)
    {
        var all = new List<string> { "-hide_banner", "-v", "error", "-nostats", "-progress", "pipe:1" };
        all.AddRange(args);
        var psi = NewStart(Ffmpeg, all);
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("ffmpeg did not start.");
        var err = new StringBuilder();
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) err.AppendLine(e.Data); };
        proc.BeginErrorReadLine();
        using var reg = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(true); } catch { } });

        string? line;
        while ((line = await proc.StandardOutput.ReadLineAsync(ct).AsTask().ContinueWith(t => t.IsCompletedSuccessfully ? t.Result : null)) != null)
        {
            if (line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                long.TryParse(line.AsSpan(12), out var us) && totalSeconds > 0)
                progress?.Report(Math.Clamp(us / 1_000_000.0 / totalSeconds, 0, 1));
        }
        await proc.WaitForExitAsync(CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        if (proc.ExitCode != 0) throw new InvalidOperationException("ffmpeg failed: " + err.ToString().Trim());
        progress?.Report(1);
    }

    private static async Task<(int Code, string Out, string Err)> RunAsync(string exe, IEnumerable<string> args, CancellationToken ct)
    {
        using var proc = Process.Start(NewStart(exe, args)) ?? throw new InvalidOperationException(exe + " did not start.");
        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        using var reg = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(true); } catch { } });
        try
        {
            await proc.WaitForExitAsync(ct);
            ct.ThrowIfCancellationRequested();
            return (proc.ExitCode, await outTask, await errTask);
        }
        finally
        {
            // Cancellation must stop the encoder/probe and drain redirected streams before returning.
            if (!proc.HasExited) { try { proc.Kill(true); } catch { } }
            await proc.WaitForExitAsync(CancellationToken.None);
            try { await Task.WhenAll(outTask, errTask); } catch (OperationCanceledException) { }
        }
    }

    private static ProcessStartInfo NewStart(string exe, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    private static void TryDelete(string path) { try { File.Delete(path); } catch { } }
}
