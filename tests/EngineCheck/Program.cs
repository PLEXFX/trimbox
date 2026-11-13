using ScreenboxTrim.Engine;

// Usage: EngineCheck <ffmpeg-folder> <work-folder-with-src.mp4>
// Works on COPIES of src.mp4 inside the work folder. Never point it at a real video folder.
var tools = MediaTools.Locate(args[0]);
var work = args[1];

// Real-file mode: EngineCheck <tools> <work> real <copy-of-a-video>
// Reports estimate time and accuracy and an SSIM quality score for several slider positions. Reads the file only.
if (args.Length >= 4 && args[2] == "real")
{
    var real = args[3];
    var rinfo = await tools.ProbeAsync(real);
    bool rhw = await tools.HasHardwareHevcAsync();
    Console.WriteLine($"{Path.GetFileName(real)}: {rinfo.Duration:0.0}s {rinfo.Width}x{rinfo.Height} {rinfo.VideoCodec} {rinfo.VideoBitrate / 1e6:0.0} Mbps, {rinfo.SizeBytes / 1e6:0.0} MB, hardware={rhw}");
    foreach (var q in new[] { 20, 40, 60, 80, 100 })
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long est = await tools.EstimateCompressedSizeAsync(real, rinfo, q, rhw, rinfo.Duration);
        var estTime = sw.Elapsed.TotalSeconds;
        var outp = Path.Combine(work, $"real-q{q}.mp4");
        sw.Restart();
        await tools.CompressAsync(real, q, outp, rinfo.Duration, rhw);
        var encTime = sw.Elapsed.TotalSeconds;
        long actual = new FileInfo(outp).Length;
        // SSIM of the compressed file against the source (1.0 is identical)
        var psi = new System.Diagnostics.ProcessStartInfo(tools.Ffmpeg) { RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-hide_banner", "-i", outp, "-i", real, "-lavfi", "[0:v][1:v]ssim", "-f", "null", "-" }) psi.ArgumentList.Add(a);
        using var pr = System.Diagnostics.Process.Start(psi)!;
        var err = await pr.StandardError.ReadToEndAsync();
        await pr.WaitForExitAsync();
        var m = System.Text.RegularExpressions.Regex.Match(err, @"All:([0-9.]+)");
        Console.WriteLine($"q{q,3}: estimate {est / 1e6,6:0.0} MB in {estTime,4:0.0}s | real {actual / 1e6,6:0.0} MB ({actual * 100.0 / rinfo.SizeBytes,3:0}% of source) in {encTime,4:0.0}s | SSIM {(m.Success ? m.Groups[1].Value : "?")} | estimate off by {Math.Abs(est - actual) * 100.0 / actual:0}%");
        File.Delete(outp);
    }
    return 0;
}
var src = Path.Combine(work, "src.mp4");
int failures = 0;
void Check(string name, bool ok, string detail = "")
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}  {detail}");
    if (!ok) failures++;
}

// ---------------- CutPlan (pure logic) ----------------
{
    var plan = new CutPlan(60);
    plan.SetKeyframes(Enumerable.Range(0, 30).Select(i => i * 2.0).ToArray());
    Check("plan starts as one kept piece", plan.PieceCount == 1 && plan.IsUnchanged && !plan.CanUndo);
    Check("snap to nearest keyframe", plan.SnapToKeyframe(13.1) == 14 && plan.SnapToKeyframe(12.9) == 12 && plan.SnapToKeyframe(0.4) == 0);

    var c1 = plan.Split(20.7);   // -> 20 (nearest keyframe)
    var c2 = plan.Split(40.2);   // -> 40
    Check("split snaps and adds pieces", c1 == 20 && c2 == 40 && plan.PieceCount == 3);
    Check("split on an existing cut does nothing", plan.Split(20.4) == null && plan.PieceCount == 3);
    Check("split at the very start or end does nothing", plan.Split(0.02) == null && plan.Split(59.99) == null && plan.PieceCount == 3);
    Check("a split near the end snaps to the last keyframe before it", plan.Split(59.5) == 58 && plan.PieceCount == 4);
    plan.Undo();

    plan.SetKeep(1, false);      // remove 20-40
    Check("removed piece", !plan.Pieces[1].Keep && Math.Abs(plan.KeptDuration - 40) < 1e-9 && Math.Abs(plan.RemovedDuration - 20) < 1e-9);
    var ranges = plan.KeptRanges();
    Check("kept ranges are 0-20 and 40-60", ranges.Count == 2 && ranges[0] == new Piece(0, 20) && ranges[1] == new Piece(40, 60));

    plan.SetKeep(1, true);
    Check("neighbouring kept pieces join into one range", plan.KeptRanges().Count == 1 && plan.KeptRanges()[0] == new Piece(0, 60));
    plan.SetKeep(1, false);

    // cannot remove everything
    plan.SetKeep(0, false); plan.SetKeep(2, false);
    Check("cannot remove the last kept piece", plan.KeptCount >= 1);

    plan.Undo(); // undoes whatever last change applied
    plan.Reset();
    Check("reset restores one piece", plan.PieceCount == 1 && plan.IsUnchanged);
    plan.Undo();
    Check("undo after reset brings the cuts back", plan.PieceCount == 3);
    plan.Redo();
    Check("redo applies the reset again", plan.PieceCount == 1);

    plan.Undo();
    plan.MergeWithNext(0);
    Check("merge removes a cut point", plan.PieceCount == 2 && plan.Cuts.Count == 1);
    Check("keyframe stepping", plan.NextKeyframe(14.1) == 16 && plan.PreviousKeyframe(14.1) == 14 && plan.PreviousKeyframe(14) == 12);
}

// ---------------- probe and keyframes ----------------
var info = await tools.ProbeAsync(src);
Check("probe", info.Duration > 59 && info.VideoCodec == "h264" && info.HasAudio && info.VideoBitrate > 1_000_000,
    $"{info.Duration:0.0}s {info.Width}x{info.Height} {info.VideoCodec} video {info.VideoBitrate / 1e6:0.0} Mbps audio {info.AudioBitrate / 1e3:0} kbps");
var keys = await tools.KeyframesAsync(src);
Check("keyframes", keys.Count >= 29, $"{keys.Count} found");

// ---------------- Saver: lossless cut, replace, undo ----------------
{
    var victim = Path.Combine(work, "victim-cut.mp4");
    File.Copy(src, victim, true);
    long before = new FileInfo(victim).Length;
    var plan = new CutPlan(info.Duration);
    plan.SetKeyframes(keys);
    plan.Split(10); plan.Split(20); plan.Split(40); plan.Split(50);
    plan.SetKeep(1, false); // remove 10-20
    plan.SetKeep(3, false); // remove 40-50
    var stages = new List<SaveStage>();
    var saver = new Saver(tools);
    var swap = await saver.RunAsync(new SaveRequest(victim, SaveKind.Cut, plan.KeptRanges()), keys,
        new Progress<SaveProgress>(p => { if (stages.Count == 0 || stages[^1] != p.Stage) stages.Add(p.Stage); }), CancellationToken.None);
    await Task.Delay(200);
    var after = await tools.ProbeAsync(victim);
    Check("save cut replaced the original", File.Exists(victim) && after.Duration > 39 && after.Duration < 41.5 && swap.NewSize < before,
        $"{before / 1e6:0.0} MB {info.Duration:0.0}s -> {swap.NewSize / 1e6:0.0} MB {after.Duration:0.0}s");
    Check("save went through working, checking, replacing", stages.SequenceEqual(new[] { SaveStage.Working, SaveStage.Checking, SaveStage.Replacing }), string.Join(",", stages));
    Check("no temp file left behind", !Directory.GetFiles(work, ".*screenbox-trim*").Any());
    Check("cut kept the codec", after.VideoCodec == "h264");
    FileSwap.Undo(swap);
    Check("undo restored the original", new FileInfo(victim).Length == before);
}

// ---------------- Saver: compress, estimate, replace, undo ----------------
bool hw = await tools.HasHardwareHevcAsync();
Console.WriteLine($"hardware HEVC encoder: {hw}");
{
    var victim = Path.Combine(work, "victim-compress.mp4");
    File.Copy(src, victim, true);
    long before = new FileInfo(victim).Length;
    int quality = 40;
    var sw = System.Diagnostics.Stopwatch.StartNew();
    long estimate = await tools.EstimateCompressedSizeAsync(victim, info, quality, hw, info.Duration);
    sw.Stop();
    Check("estimate finishes quickly", sw.Elapsed.TotalSeconds < 15, $"{estimate / 1e6:0.0} MB in {sw.Elapsed.TotalSeconds:0.0}s");

    var swap = await new Saver(tools).RunAsync(new SaveRequest(victim, SaveKind.Compress, null, quality, hw), null, null, CancellationToken.None);
    var after = await tools.ProbeAsync(victim);
    double err = Math.Abs(estimate - swap.NewSize) / (double)swap.NewSize;
    Check("compress replaced the original with HEVC", after.VideoCodec == "hevc" && Math.Abs(after.Duration - info.Duration) < 1, $"{before / 1e6:0.0} MB -> {swap.NewSize / 1e6:0.0} MB");
    Check("estimate is within 25% of the real size", err < 0.25, $"estimate {estimate / 1e6:0.0} MB, real {swap.NewSize / 1e6:0.0} MB, off by {err * 100:0}%");
    FileSwap.Undo(swap);
    Check("undo restored the original", new FileInfo(victim).Length == before);
}

// ---------------- Saver: cancel leaves the original alone ----------------
{
    var victim = Path.Combine(work, "victim-cancel.mp4");
    File.Copy(src, victim, true);
    long before = new FileInfo(victim).Length;
    using var cts = new CancellationTokenSource();
    var task = new Saver(tools).RunAsync(new SaveRequest(victim, SaveKind.Compress, null, 90, false), null,
        new Progress<SaveProgress>(p => { if (p.Fraction > 0.05) cts.Cancel(); }), cts.Token);
    bool cancelled = false;
    try { await task; } catch (OperationCanceledException) { cancelled = true; }
    await Task.Delay(300);
    Check("cancel stops the save and keeps the original", cancelled && new FileInfo(victim).Length == before && !Directory.GetFiles(work, ".*screenbox-trim*").Any());
}

Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
return failures;
