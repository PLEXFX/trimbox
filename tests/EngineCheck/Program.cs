using ScreenboxTrim.Engine;

// Usage: EngineCheck <ffmpeg-folder> <work-folder-with-src.mp4>
// Works on COPIES of src.mp4 inside the work folder. Never point it at a real video folder.
bool logicOnly = args.Length == 1 && args[0] == "logic";
bool diagnosticsOnly = args.Length > 0 && args[0] == "diagnostics";
var tools = logicOnly || diagnosticsOnly ? null! : MediaTools.Locate(args[0]);
var work = logicOnly ? "" : args[1];

if (args.Length >= 3 && args[2] == "matrix")
{
    foreach (int length in new[]{15,30,60})
    {
        var input = Path.Combine(work, $"{length}.mp4");
        var result = await new Saver(tools).RunAsync(new SaveRequest(input, SaveKind.Compress, Social:true), null, null, CancellationToken.None);
        var o = await tools.ProbeAsync(result.NewPath);
        Console.WriteLine($"{length}s {o.Width}x{o.Height} {o.FrameRate:F3}fps {o.SizeBytes} bytes {o.Duration:F3}s {result.NewPath}");
        if (o.SizeBytes >= 20_000_000 || !o.HasAudio || Math.Abs(o.Duration-length)>0.5) return 1;
    }
    return 0;
}

// Social preset checks: EngineCheck <tools> <work> social
if (args.Length >= 3 && args[2] == "social")
{
    string source = Path.Combine(work, "src.mp4");
    var sourceInfo = await tools.ProbeAsync(source);
    var original = new FileInfo(source);
    var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(source)));
    if (original.Length <= MediaTools.SocialMaxBytes || sourceInfo.FrameRate < 50 || !sourceInfo.HasAudio)
        throw new InvalidDataException("Test needs a >20 MB, high-frame-rate MP4 with audio.");

    var saver = new Saver(tools);
    var gpu = await tools.HasHardwareHevcAsync();
    foreach (bool hardware in gpu ? new[] { true, false } : new[] { false })
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = await saver.RunAsync(new SaveRequest(source, SaveKind.Compress, Hardware: hardware,
            Mode: SaveMode.Replace, Social: true), null, null, CancellationToken.None);
        var output = await tools.ProbeAsync(result.NewPath);
        CheckSocial(result, output, sourceInfo.Duration);
        Console.WriteLine($"PASS Social whole clip ({(hardware ? "GPU requested" : "CPU")}): {output.SizeBytes} bytes, {output.FrameRate} FPS, {sw.Elapsed.TotalSeconds:0.0}s");
    }

    var sourceKeys = await tools.KeyframesAsync(source);
    var keep = new[] { new Piece(0, 4), new Piece(8, 12) };
    var cut = await saver.RunAsync(new SaveRequest(source, SaveKind.CutAndCompress, keep, Hardware: gpu, Social: true),
        sourceKeys, null, CancellationToken.None);
    CheckSocial(cut, await tools.ProbeAsync(cut.NewPath), Saver.SnapRanges(keep, sourceKeys, sourceInfo.Duration).Sum(x => x.Length));
    Console.WriteLine("PASS Social multi-cut");
    if (hash != Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(source))))
        throw new InvalidDataException("The original was changed.");
    Console.WriteLine("PASS original unchanged");
    return 0;

    void CheckSocial(SwapResult result, MediaInfo output, double duration)
    {
        if (result.Mode != SaveMode.Copy || !Path.GetExtension(result.NewPath).Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
            output.VideoCodec != sourceInfo.VideoCodec || output.Width > sourceInfo.Width || output.Height > sourceInfo.Height || !output.HasAudio ||
            output.FrameRate <= 0 || output.FrameRate > 60.01 || Math.Abs(output.Duration - duration) > 1 ||
            output.SizeBytes <= 0 || output.SizeBytes >= MediaTools.SocialMaxBytes)
            throw new InvalidDataException($"Unexpected Social export: {output}");
    }
}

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
var high = new MediaInfo(15, 2560, 1440, "h264", 1, FrameRate:120);
Check("short gameplay", MediaTools.SocialFormat(high, 10000000) == (1920,1080,60d));
Check("medium gameplay", MediaTools.SocialFormat(high, 4900000) == (1280,720,60d));
Check("long gameplay", MediaTools.SocialFormat(high, 2400000) == (1280,720,30d));
Check("keep small 24 fps", MediaTools.SocialFormat(high with {Width=640, Height=360, FrameRate=24}, 10000000) == (640,360,24d));
var collision = new CutPlan(20);
collision.Split(3.8); collision.Split(4.1); collision.ToggleKeep(1);
collision.SetKeyframes(new double[]{0,4,8});
Check("overlapping early cuts block export without losing sections", !collision.Verified && collision.PieceCount == 3 && !collision.Pieces[1].Keep);
var early = new CutPlan(20);
early.BeginGesture();
early.MovePieceEdgeLive(0, true, 3.8);
early.EndGesture();
early.Split(9.7);
early.SetKeyframes(new double[]{0,2,4,6,8,10,12,14,16,18});
Check("early boundaries verified", early.Cuts.SequenceEqual(new double[]{4,10}));
early.Undo();
Check("undo preserves verified boundary", early.Cuts.SequenceEqual(new double[]{4}));
early.Redo();
Check("redo preserves verified boundaries", early.Cuts.SequenceEqual(new double[]{4,10}));
void Check(string name, bool ok, string detail = "")
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}  {detail}");
    if (!ok) failures++;
}


// Exercise the actual logger without launching or automating the app.
if (!logicOnly)
{
    var logWork = Path.Combine(work, "diagnostics-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(logWork);
    var legacy = Path.Combine(logWork, "crash.log");
    File.WriteAllText(legacy, "Earlier crash preserved\n");
    string session;
    var writeWatch = System.Diagnostics.Stopwatch.StartNew();
    using (var log = new ScreenboxTrim.DiagnosticLog(logWork, "regression-build", toDisk: true))
    {
        session = log.FilePath!;
        Check("diagnostics are active without an environment switch", File.Exists(session));
        log.SetMedia("disposable-test.mp4"); log.SetContext("dragging outer start handle");
        Parallel.For(0, 128, i => log.Write("parallel", "action " + i));
        var records = File.ReadAllLines(session).Select(line => System.Text.Json.JsonDocument.Parse(line)).ToArray();
        Check("parallel log records are flushed and valid JSON", records.Count(r => r.RootElement.GetProperty("eventName").GetString() == "parallel") == 128);
        Check("log records carry file, editor context and elapsed timing", records[^1].RootElement.GetProperty("media").GetString() == "disposable-test.mp4" && records[^1].RootElement.GetProperty("context").GetString() == "dragging outer start handle" && records[^1].RootElement.GetProperty("elapsedMs").GetDouble() >= 0);
        foreach (var record in records) record.Dispose();
        for (int i = 0; i < 60; i++) log.Write("recent", "recent-" + i);
        Exception captured;
        try { throw new InvalidOperationException("diagnostic regression exception"); } catch (Exception ex) { captured = ex; }
        log.Exception("UI thread", captured);
        string report = File.ReadAllText(Directory.GetFiles(log.Folder, "crash-*.txt").Single());
        Check("crash report includes exception stack, build, media and context", report.Contains("InvalidOperationException") && report.Contains("Program.cs:line") && report.Contains("regression-build") && report.Contains("disposable-test.mp4") && report.Contains("dragging outer start handle"));
        Check("crash history is preserved", File.ReadAllText(legacy).StartsWith("Earlier crash preserved\n"));
        Check("crash report has bounded recent actions", report.Contains("recent-59") && !report.Contains("\"message\":\"recent-0\""));
    }
    Check("clean shutdown is recorded", File.ReadLines(session).Last().Contains("session.end"));
    long originalLength = new FileInfo(session).Length;
    using (var another = new ScreenboxTrim.DiagnosticLog(logWork, "second-build", toDisk: true))
        Check("new launch uses a separate session log", another.FilePath != session && new FileInfo(session).Length == originalLength);
    using (var split = new ScreenboxTrim.DiagnosticLog(Path.Combine(logWork, "parts"), "part-test", toDisk: true, partLimit: 512))
    {
        var first = split.FilePath!;
        for (int i = 0; i < 8; i++) split.Write("part", new string('x', 512));
        Check("large logs split into new parts without removing earlier records", Directory.GetFiles(split.Folder, "session-*.jsonl").Length > 1 && File.Exists(first));
    }
    string blocked = Path.Combine(logWork, "not-a-directory");
    File.WriteAllText(blocked, "fixture");
    bool survived = true;
    try { using var log = new ScreenboxTrim.DiagnosticLog(blocked, "unwritable-test", toDisk: true); log.Write("test", "write"); log.Exception("test", new IOException("fixture")); }
    catch { survived = false; }
    Check("unwritable logs cannot crash the app", survived);
    Console.WriteLine("Diagnostic checks and flushed writes: " + writeWatch.ElapsedMilliseconds + " ms");
}
if (diagnosticsOnly) return failures;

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

// A completed drag must publish committed undo/redo state to the toolbar.
{
    var plan = new CutPlan(60);
    plan.SetKeyframes(Enumerable.Range(0, 31).Select(i => i * 2.0).ToArray());
    plan.Split(10); plan.Split(30); plan.Undo();
    bool notifiedCanRedo = true;
    plan.Changed += () => notifiedCanRedo = plan.CanRedo;
    plan.BeginGesture();
    plan.MoveCutLive(0, 14);
    plan.EndGesture();
    Check("drag completion notifies toolbar after clearing redo", !plan.CanRedo && !notifiedCanRedo);
    plan.Undo();
    Check("one undo restores entire drag", plan.Cuts.SequenceEqual(new[] { 10.0 }));
}

// Outer handles, repeated live moves, cancellation, and one-step undo.
{
    var plan = new CutPlan(60);
    plan.SetKeyframes(Enumerable.Range(0, 31).Select(i => i * 2.0).ToArray());
    plan.BeginGesture();
    var a = plan.MovePieceEdgeLive(0, true, 9);
    var b = plan.MovePieceEdgeLive(0, true, 13);
    plan.EndGesture();
    Check("start handle trims and snaps without accumulating pieces", a?.Time == 8 && b?.Index == 1 && plan.PieceCount == 2 && plan.KeptRanges().SequenceEqual(new[] { new Piece(12, 60) }));
    plan.Undo();
    Check("outer trim undoes as one gesture", plan.PieceCount == 1 && plan.IsUnchanged);
    plan.Redo();
    Check("outer trim redoes", plan.KeptRanges().SequenceEqual(new[] { new Piece(12, 60) }));
    plan.BeginGesture();
    plan.MovePieceEdgeLive(1, false, 45);
    plan.MovePieceEdgeLive(1, false, 41);
    plan.EndGesture();
    Check("end handle preserves both removed ends", plan.PieceCount == 3 && plan.KeptRanges().SequenceEqual(new[] { new Piece(12, 40) }));
    plan.BeginGesture();
    plan.MovePieceEdgeLive(1, true, 20);
    plan.CancelGesture();
    Check("interrupted trim restores the original edge", plan.KeptRanges().SequenceEqual(new[] { new Piece(12, 40) }));
    plan.BeginGesture();
    var invalid = plan.MovePieceEdgeLive(1, true, 59);
    plan.EndGesture();
    Check("handle cannot cross the opposite edge", invalid == null && plan.KeptDuration == 28);
    var cached = plan.Pieces;
    Check("reading pieces reuses the current snapshot", ReferenceEquals(cached, plan.Pieces));
    plan.Reset();
    Check("piece snapshot invalidates on edits", !ReferenceEquals(cached, plan.Pieces));
    plan.BeginGesture();
    plan.MovePieceEdgeLive(0, true, 10);
    plan.MovePieceEdgeLive(0, true, 0);
    plan.EndGesture();
    Check("dragging outer handle back restores full range", plan.PieceCount == 1 && plan.IsUnchanged);
}

// File endpoints are valid even when the first and last keyframes sit inside the clip.
foreach (bool start in new[] { true, false })
{
    var plan = new CutPlan(60);
    plan.SetKeyframes(new double[] { 2, 10, 20, 40, 50, 58 });
    double endpoint = start ? 0 : 60;
    plan.BeginGesture();
    plan.MovePieceEdgeLive(0, start, start ? 10 : 50);
    var back = plan.MovePieceEdgeLive(0, start, endpoint);
    plan.EndGesture();
    Check("outer handle reaches the file endpoint during the same gesture: " + start,
        back?.Time == endpoint && plan.PieceCount == 1 && plan.IsUnchanged);

    plan.BeginGesture();
    var inward = plan.MovePieceEdgeLive(0, start, start ? 10 : 50);
    plan.EndGesture();
    plan.BeginGesture();
    back = plan.MovePieceEdgeLive(inward!.Value.Index, start, endpoint);
    plan.EndGesture();
    Check("outer handle restores an already-trimmed end: " + start,
        back?.Time == endpoint && plan.KeptRanges().SequenceEqual(new[] { new Piece(0, 60) }));
    plan.Undo();
    Check("endpoint restoration is undoable: " + start, plan.PieceCount == 2);
}

// Rendering must hold a single snapshot while an outer drag adds/removes a piece.
{
    foreach (bool start in new[] { true, false })
    {
        var plan = new CutPlan(60);
        plan.SetKeyframes(Enumerable.Range(0, 31).Select(i => i * 2.0).ToArray());
        plan.BeginGesture(); plan.MovePieceEdgeLive(0, start, start ? 10 : 50);
        var snapshot = plan.Pieces;
        plan.CancelGesture();
        Check("outer-drag render snapshot survives cancellation: " + start, snapshot.Count == 2 && snapshot.All(p => p.Length > 0) && plan.PieceCount == 1);
    }
}

// ---------------- Drag notch (where a dragged handle is drawn) ----------------
{
    // Keyframe at 100 px, neighbours 60 px away: reach 16 px, hold 6.4 px
    Check("notch holds the handle on the keyframe", DragNotch.Place(104, 100, 60) == (100, true) && DragNotch.Place(95, 100, 60) == (100, true));
    Check("outside the reach the handle follows the pointer", DragNotch.Place(120, 100, 60) == (120, false) && DragNotch.Place(70, 100, 60) == (70, false));
    var (between, held) = DragNotch.Place(110, 100, 60);
    Check("between hold and reach the handle lags the pointer", !held && between > 100 && between < 110, $"x={between:0.00}");
    double last = double.NegativeInfinity, maxStep = 0;
    bool monotonic = true;
    for (double x = 60; x <= 140; x += 0.25)
    {
        double drawn = DragNotch.Place(x, 100, 60).X;
        if (drawn < last - 1e-9) monotonic = false;
        if (last > double.NegativeInfinity) maxStep = Math.Max(maxStep, drawn - last);
        last = drawn;
    }
    Check("handle never moves backwards across a notch", monotonic);
    Check("handle never jumps when leaving the notch", maxStep < 1.5, $"largest step {maxStep:0.00} px for 0.25 px of pointer");
    Check("dense keyframes leave no notch", DragNotch.Place(101.5, 100, 6) == (101.5, false));
}

// ---------------- Snap picker (which target a dragged handle holds) ----------------
{
    var targets = new[] { 100.0, 104.0, 300.0 };
    Check("a handle near a target is held by it", SnapPicker.Pick(95, targets, -1) == 0);
    Check("nothing is held out of reach", SnapPicker.Pick(200, targets, -1) == -1);
    Check("on a tie the higher priority target wins", SnapPicker.Pick(102, targets, -1) == 0);
    Check("the nearer of two targets wins", SnapPicker.Pick(107, targets, -1) == 1);
    Check("a held target is kept until the release reach", SnapPicker.Pick(113, new[] { 100.0 }, 0) == 0 && SnapPicker.Pick(115, new[] { 100.0 }, 0) == -1);
    Check("a new target needs the reach to take hold", SnapPicker.Pick(111, new[] { 100.0 }, -1) == -1 && SnapPicker.Pick(109, new[] { 100.0 }, -1) == 0);
    Check("a held target is not given up for one that is only slightly nearer", SnapPicker.Pick(102, new[] { 100.0, 103.5 }, 0) == 0);
    Check("a held target is given up for one that is clearly nearer", SnapPicker.Pick(110, new[] { 100.0, 111.0 }, 0) == 1);
    Check("no targets means no snap", SnapPicker.Pick(50, Array.Empty<double>(), -1) == -1 && SnapPicker.Pick(50, Array.Empty<double>(), 0) == -1);
}

// ---------------- Size curve and estimator plan ----------------
{
    var curve = new SizeCurve();
    Check("the curve has no answer before a measurement", curve.BytesPerSecond(30) == null);
    curve.Add(30, 1000);
    Check("one point is scaled by the typical slope", Math.Abs(curve.BytesPerSecond(30)!.Value - 1000) < 1e-6 && curve.BytesPerSecond(22) > 1000 && curve.BytesPerSecond(38) < 1000);
    curve.Add(38, 500); curve.Add(22, 2000); curve.Add(0, -5); curve.Add(31, double.NaN);
    Check("bad measurements are ignored", curve.Count == 3);
    Check("measured points come back exactly", Math.Abs(curve.BytesPerSecond(22)!.Value - 2000) < 1e-6 && Math.Abs(curve.BytesPerSecond(30)!.Value - 1000) < 1e-6 && Math.Abs(curve.BytesPerSecond(38)!.Value - 500) < 1e-6);
    bool falling = true; double prev = double.MaxValue;
    for (int cq = 20; cq <= 40; cq++) { double v = curve.BytesPerSecond(cq)!.Value; if (v >= prev) falling = false; prev = v; }
    Check("a worse quality setting always gives a smaller size", falling);
    Check("sizes between points follow the log line", Math.Abs(curve.BytesPerSecond(26)!.Value - Math.Sqrt(2000 * 1000)) < 1);
    Check("beyond the measured points the curve keeps going", curve.BytesPerSecond(20) > 2000 && curve.BytesPerSecond(40) < 500);
    var odd = new SizeCurve(); odd.Add(22, 1000); odd.Add(38, 1200); // a sample that grew with worse quality
    Check("an odd pair cannot bend the curve past its limit", odd.BytesPerSecond(40) < odd.BytesPerSecond(38) && odd.BytesPerSecond(20) > odd.BytesPerSecond(22));
    Check("the plan starts at the slider and spreads out", SizeEstimator.Plan(30).SequenceEqual(new[] { 30, 38, 22 }) && SizeEstimator.Plan(38).SequenceEqual(new[] { 38, 22, 30 }) && SizeEstimator.Plan(20).SequenceEqual(new[] { 20, 38, 30 }));
    bool spaced = true;
    for (int cq = 20; cq <= 40; cq++) { var plan = SizeEstimator.Plan(cq); if (plan.Length != 3 || plan.Distinct().Count() != 3 || plan[0] != cq) spaced = false; }
    Check("every start gives three distinct points", spaced);
}

// ---------------- Edge limits (what a dragged handle may reach) ----------------
{
    var plan = new CutPlan(60);
    plan.SetKeyframes(Enumerable.Range(0, 31).Select(i => i * 2.0).ToArray());
    plan.Split(10); plan.Split(30);
    Check("limits only exist during a drag", plan.EdgeLimits(1, true) == null);
    plan.BeginGesture();
    Check("a first piece's start can reach the video start", plan.EdgeLimits(0, true) == (0.0, 10.0));
    Check("an inner start edge stays inside its neighbours", plan.EdgeLimits(1, true) == (0.0, 30.0));
    Check("an inner end edge stays inside its neighbours", plan.EdgeLimits(1, false) == (10.0, 60.0));
    Check("the last piece's end can reach the video end", plan.EdgeLimits(2, false) == (30.0, 60.0));
    plan.CancelGesture();
}

// ---------------- Copy names and the Recycle Bin check (pure logic) ----------------
{
    var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    bool Exists(string p) => taken.Contains(p);
    string dir = @"C:\Videos";
    Check("a copy is named (edited)", FileSwap.CopyName(dir + @"\clip.mp4", null, Exists) == dir + @"\clip (edited).mp4");
    taken.Add(dir + @"\clip (edited).mp4");
    Check("a taken copy name counts up", FileSwap.CopyName(dir + @"\clip.mp4", null, Exists) == dir + @"\clip (edited 2).mp4");
    Check("a copy of a copy keeps one suffix", FileSwap.CopyName(dir + @"\clip (edited).mp4", null, Exists) == dir + @"\clip (edited 2).mp4");
    Check("a compressed copy takes the new extension", FileSwap.CopyName(dir + @"\other.mov", ".mp4", Exists) == dir + @"\other (edited).mp4");
    Check("a compressed copy skips a taken name", FileSwap.CopyName(dir + @"\clip.mov", ".mp4", Exists) == dir + @"\clip (edited 2).mp4");
    Check("a network path has no Recycle Bin", FileSwap.CheckRecycleBin(@"\\server\share\clip.mp4") == BinCheck.NoBin);
    Check("a permanent save cannot be undone", !new SwapResult("a", "b", 1, 1, SaveMode.ReplacePermanently).CanUndo);
}

// ---------------- Compact audio window: when and where (pure logic) ----------------
{
    WindowChange Open(bool external, bool audio, bool compact, bool appSession) => AudioWindowRules.OnOpen(external, audio, compact, appSession);
    Check("a sound file from File Explorer opens compact", Open(true, true, false, false) == WindowChange.Compact);
    Check("a sound file opened in the app keeps the window", Open(false, true, false, false) == WindowChange.Keep && Open(false, true, false, true) == WindowChange.Keep);
    Check("File Explorer does not shrink a window used as the app", Open(true, true, false, true) == WindowChange.Keep);
    Check("the next song stays compact", Open(true, true, true, false) == WindowChange.Keep && Open(false, true, true, false) == WindowChange.Keep);
    Check("a video restores a compact window", Open(true, false, true, false) == WindowChange.Restore && Open(false, false, true, true) == WindowChange.Restore);
    Check("a video in a normal window changes nothing", Open(true, false, false, false) == WindowChange.Keep);

    var screen = new WindowArea(0, 0, 1920, 1040);
    Check("the compact window is centred on the normal one", AudioWindowRules.Place(new WindowArea(100, 100, 1100, 700), 560, 400, screen) == new WindowArea(370, 250, 560, 400));
    Check("the compact window stays on the screen", AudioWindowRules.Place(new WindowArea(1700, 900, 1100, 700), 560, 400, screen) == new WindowArea(1360, 640, 560, 400));
    Check("a screen left of the main one keeps its own coordinates", AudioWindowRules.Place(new WindowArea(-1920, 0, 400, 300), 560, 400, new WindowArea(-1920, 0, 1920, 1040)) == new WindowArea(-1920, 0, 560, 400));
}

// ---------------- Sound-only files in video containers (hand-built headers) ----------------
{
    var folder = Path.Combine(Path.GetTempPath(), "trimbox-tracks-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try
    {
        byte[] Join(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
        byte[] Text(string s) => System.Text.Encoding.ASCII.GetBytes(s);
        byte[] Box(string type, params byte[][] content)
        {
            var body = Join(content);
            var size = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(size, body.Length + 8);
            return Join(size, Text(type), body);
        }
        byte[] Track(string kind) => Box("trak", Box("mdia", Box("hdlr", new byte[8], Text(kind), new byte[13])));
        byte[] Mp4(params byte[][] tracks) => Join(Box("ftyp", Text("isom"), new byte[4]), Box("mdat", new byte[100]), Box("moov", tracks));
        // One-byte lengths are enough for these small elements
        byte[] Element(byte[] id, params byte[][] content)
        {
            var body = Join(content);
            return Join(id, new[] { (byte)(0x80 | body.Length) }, body);
        }
        byte[] Entry(byte kind) => Element(new byte[] { 0xAE }, Element(new byte[] { 0x83 }, new[] { kind }));
        byte[] Mkv(params byte[][] entries) => Join(
            Element(new byte[] { 0x1A, 0x45, 0xDF, 0xA3 }),
            new byte[] { 0x18, 0x53, 0x80, 0x67, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }, // length not written
            Element(new byte[] { 0x16, 0x54, 0xAE, 0x6B }, entries),
            new byte[] { 0x1F, 0x43, 0xB6, 0x75, 0x80 });
        bool Sound(string name, byte[] bytes)
        {
            var file = Path.Combine(folder, name);
            File.WriteAllBytes(file, bytes);
            return TrackSniffer.IsAudioOnly(file);
        }
        Check("an mp4 with only sound is sound", Sound("voice.mp4", Mp4(Track("soun"))));
        Check("an mp4 with a picture is a video", !Sound("clip.mp4", Mp4(Track("soun"), Track("vide"))));
        Check("an mp4 with only a picture is a video", !Sound("silent.mp4", Mp4(Track("vide"))));
        var cut = Mp4(Track("soun"), Track("vide"));
        Check("a cut-off mp4 is not taken for sound", !Sound("cut.mp4", cut[..^20]));
        Check("a webm with only sound is sound", Sound("voice.webm", Mkv(Entry(2))));
        Check("a webm with a picture is a video", !Sound("clip.webm", Mkv(Entry(1), Entry(2))));
        Check("another kind of file is not sound", !Sound("other.mp4", new byte[64]) && !Sound("empty.mp4", Array.Empty<byte>()));
        Check("a missing file is not sound", !TrackSniffer.IsAudioOnly(Path.Combine(folder, "missing.mp4")));
    }
    finally { Directory.Delete(folder, true); }
}

if (logicOnly) return failures;

// ---------------- probe and keyframes ----------------
var info = await tools.ProbeAsync(src);
Check("probe", info.Duration > 59 && info.VideoCodec == "h264" && info.HasAudio && info.VideoBitrate > 1_000_000,
    $"{info.Duration:0.0}s {info.Width}x{info.Height} {info.VideoCodec} video {info.VideoBitrate / 1e6:0.0} Mbps audio {info.AudioBitrate / 1e3:0} kbps");
var keys = await tools.KeyframesAsync(src);
Check("keyframes", keys.Count >= 29, $"{keys.Count} found");

// ---------------- Cancellation must reap child encoders ----------------
{
    var beforeIds = System.Diagnostics.Process.GetProcessesByName("ffmpeg").Select(p => { using (p) return p.Id; }).ToHashSet();
    using var cts = new CancellationTokenSource(80);
    bool cancelled = false;
    var watch = System.Diagnostics.Stopwatch.StartNew();
    try { await tools.EstimateCompressedSizeAsync(src, info, 100, false, info.Duration, cts.Token); }
    catch (OperationCanceledException) { cancelled = true; }
    var observed = System.Diagnostics.Process.GetProcessesByName("ffmpeg").Select(p => { using (p) return (Id: p.Id, Running: !p.HasExited); }).Where(p => !beforeIds.Contains(p.Id)).ToArray();
    Console.WriteLine("Cancellation process observation: " + string.Join(", ", observed.Select(p => p.Id + " running=" + p.Running)));
    var remaining = observed.Where(p => p.Running).ToArray();
    Check("cancelled estimate reaps its encoder processes", cancelled && remaining.Length == 0, watch.ElapsedMilliseconds + " ms; remaining=" + remaining.Length);
}

if (args.Length >= 3 && args[2] == "cancel") return failures;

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
    var swap = await saver.RunAsync(new SaveRequest(victim, SaveKind.Cut, plan.KeptRanges(), Mode: SaveMode.Replace), keys,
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

// ---------------- Saver: the default saves a copy and leaves the original alone ----------------
{
    var victim = Path.Combine(work, "victim-copy.mp4");
    File.Copy(src, victim, true);
    foreach (var old in Directory.GetFiles(work, "victim-copy (edited*")) File.Delete(old);
    long before = new FileInfo(victim).Length;
    var stamp = File.GetLastWriteTimeUtc(victim);
    var plan = new CutPlan(info.Duration);
    plan.SetKeyframes(keys);
    plan.Split(10); plan.Split(20);
    plan.SetKeep(1, false); // remove 10-20
    var stages = new List<SaveStage>();
    bool released = false;
    var swap = await new Saver(tools).RunAsync(new SaveRequest(victim, SaveKind.Cut, plan.KeptRanges()), keys,
        new Progress<SaveProgress>(p => { if (stages.Count == 0 || stages[^1] != p.Stage) stages.Add(p.Stage); }), CancellationToken.None,
        beforeReplace: () => { released = true; return Task.CompletedTask; });
    await Task.Delay(200);
    string expected = Path.Combine(work, "victim-copy (edited).mp4");
    var copyInfo = await tools.ProbeAsync(swap.NewPath);
    Check("default save writes a copy named (edited)", swap.Mode == SaveMode.Copy && swap.NewPath == expected && File.Exists(expected), swap.NewPath);
    Check("the copy is cut", copyInfo.Duration > 49 && copyInfo.Duration < 51.5, $"{copyInfo.Duration:0.0}s");
    Check("the original is untouched", new FileInfo(victim).Length == before && File.GetLastWriteTimeUtc(victim) == stamp);
    Check("a copy does not ask the player to let go", !released);
    Check("copy save went through working, checking, saving", stages.SequenceEqual(new[] { SaveStage.Working, SaveStage.Checking, SaveStage.Saving }), string.Join(",", stages));
    Check("no temp file left behind after a copy", !Directory.GetFiles(work, ".*screenbox-trim*").Any());
    var second = await new Saver(tools).RunAsync(new SaveRequest(victim, SaveKind.Cut, plan.KeptRanges()), keys, null, CancellationToken.None);
    Check("a second copy counts up", Path.GetFileName(second.NewPath) == "victim-copy (edited 2).mp4", second.NewPath);
    FileSwap.Undo(second);
    FileSwap.Undo(swap);
    Check("undo removes the copy and keeps the original", !File.Exists(expected) && !File.Exists(second.NewPath) && new FileInfo(victim).Length == before);
    Check("the work folder's drive has a Recycle Bin", FileSwap.CheckRecycleBin(victim) == BinCheck.Ok, FileSwap.CheckRecycleBin(victim).ToString());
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

    var swap = await new Saver(tools).RunAsync(new SaveRequest(victim, SaveKind.Compress, null, quality, hw, SaveMode.Replace), null, null, CancellationToken.None);
    var after = await tools.ProbeAsync(victim);
    double err = Math.Abs(estimate - swap.NewSize) / (double)swap.NewSize;
    Check("compress replaced the original with HEVC", after.VideoCodec == "hevc" && Math.Abs(after.Duration - info.Duration) < 1, $"{before / 1e6:0.0} MB -> {swap.NewSize / 1e6:0.0} MB");
    Check("estimate is within 25% of the real size", err < 0.25, $"estimate {estimate / 1e6:0.0} MB, real {swap.NewSize / 1e6:0.0} MB, off by {err * 100:0}%");
    FileSwap.Undo(swap);
    Check("undo restored the original", new FileInfo(victim).Length == before);
}

// ---------------- Saver: cut and compress in one step (Spec v11) ----------------
{
    var victim = Path.Combine(work, "victim-cutpack.mp4");
    File.Copy(src, victim, true);
    foreach (var old in Directory.GetFiles(work, "victim-cutpack (edited*")) File.Delete(old);
    long before = new FileInfo(victim).Length;
    var plan = new CutPlan(info.Duration);
    plan.SetKeyframes(keys);
    plan.Split(10); plan.Split(20);
    plan.SetKeep(1, false); // remove 10-20
    // Progress arrives out of order in a console app (no UI thread), so check the ranges, not the order
    var reports = new System.Collections.Concurrent.ConcurrentBag<SaveProgress>();
    var swap = await new Saver(tools).RunAsync(new SaveRequest(victim, SaveKind.CutAndCompress, plan.KeptRanges(), 40, hw), keys,
        new Progress<SaveProgress>(reports.Add), CancellationToken.None);
    await Task.Delay(200);
    var packed = await tools.ProbeAsync(swap.NewPath);
    Check("cut and compress writes one HEVC copy", swap.Mode == SaveMode.Copy && packed.VideoCodec == "hevc" && File.Exists(swap.NewPath), swap.NewPath);
    Check("cut and compress keeps only the kept parts", packed.Duration > 49 && packed.Duration < 51.5, $"{packed.Duration:0.0}s");
    Check("cut and compress leaves the original alone", new FileInfo(victim).Length == before);
    var cutting = reports.Where(r => r.Stage == SaveStage.Working && r.Message == "Cutting").Select(r => r.Fraction).ToList();
    var packing = reports.Where(r => r.Stage == SaveStage.Working && r.Message == "Compressing").Select(r => r.Fraction).ToList();
    Check("one bar: cutting fills the first 10%, compressing the rest",
        cutting.Count > 0 && packing.Count > 0 && cutting.All(f => f <= 0.1001) && packing.All(f => f >= 0.0999 && f <= 1.0001),
        $"cut {cutting.Count} updates up to {cutting.DefaultIfEmpty().Max():0.00}, compress {packing.Count} from {packing.DefaultIfEmpty().Min():0.00} to {packing.DefaultIfEmpty().Max():0.00}");
    Check("no cut or temp file left behind", !Directory.GetFiles(work, ".*screenbox-trim*").Any());
    FileSwap.Undo(swap);
    Check("undo removes the cut and compressed copy", !File.Exists(swap.NewPath) && new FileInfo(victim).Length == before);
}

// ---------------- Estimator: three measured points answer every slider position ----------------
{
    var estimator = new SizeEstimator(tools, src, info, hw);
    var done = new TaskCompletionSource();
    estimator.Updated += () => { if (estimator.Complete) done.TrySetResult(); };
    var watch = System.Diagnostics.Stopwatch.StartNew();
    estimator.Start(MediaTools.QualityToCq(50));
    await Task.WhenAny(done.Task, Task.Delay(180_000));
    Check("the estimator measures its three points", estimator.Complete && !estimator.Failed && estimator.Points == 3, $"{estimator.Points} points in {watch.Elapsed.TotalSeconds:0.0}s");
    foreach (int q in new[] { 15, 35, 65, 85 })
    {
        long fromCurve = estimator.Estimate(q, info.Duration) ?? 0;
        long direct = await tools.EstimateCompressedSizeAsync(src, info, q, hw, info.Duration);
        double off = Math.Abs(fromCurve - direct) / (double)direct;
        Check($"curve estimate at quality {q} is close to a direct estimate", off < 0.2, $"curve {fromCurve / 1e6:0.00} MB, direct {direct / 1e6:0.00} MB, off by {off * 100:0}%");
    }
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

static async Task RunFfmpeg(string ffmpeg, string[] arguments)
{
    var psi = new System.Diagnostics.ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true };
    foreach (var a in arguments) psi.ArgumentList.Add(a);
    using var p = System.Diagnostics.Process.Start(psi)!;
    await p.WaitForExitAsync();
    if (p.ExitCode != 0) throw new InvalidOperationException("ffmpeg could not make the test file");
}

// ---------------- Compress: sound and subtitles a new file type cannot hold (2026-12-09) ----------------
if (!logicOnly && !diagnosticsOnly)
{
    MediaInfo With(string[] audio, string[] subs) => new(10, 64, 64, "h264", 1) { AudioCodecs = audio, SubtitleCodecs = subs };
    var (a1, s1) = MediaTools.CompressStreams(With(new[] { "aac" }, new[] { "subrip" }), ".mp4");
    Check("mp4: AAC sound is copied and text subtitles kept", a1.SequenceEqual(new[] { "-c:a", "copy" }) && s1 == "mov_text");
    var (a2, _) = MediaTools.CompressStreams(With(new[] { "wmav2" }, Array.Empty<string>()), ".mp4");
    Check("mp4: WMV sound becomes AAC", a2.Contains("aac"));
    var (a3, _) = MediaTools.CompressStreams(With(new[] { "pcm_s16le" }, Array.Empty<string>()), ".mov");
    Check("mov: PCM sound is copied", a3.SequenceEqual(new[] { "-c:a", "copy" }));
    var (_, s4) = MediaTools.CompressStreams(With(new[] { "aac" }, new[] { "hdmv_pgs_subtitle" }), ".mp4");
    Check("mp4: picture subtitles are left out instead of failing", s4 == null);
    var (a5, s5) = MediaTools.CompressStreams(With(new[] { "vorbis" }, new[] { "hdmv_pgs_subtitle" }), ".mkv");
    Check("mkv: everything is copied", a5.SequenceEqual(new[] { "-c:a", "copy" }) && s5 == "copy");

    foreach (var (name, make) in new[]
    {
        ("wmv-wma.wmv", new[] { "-c:v", "wmv2", "-c:a", "wmav2" }),
        ("avi-pcm.avi", new[] { "-c:v", "mpeg4", "-c:a", "pcm_s16le" }),
    })
    {
        var odd = Path.Combine(work, name);
        await RunFfmpeg(tools.Ffmpeg, new[] { "-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30", "-f", "lavfi", "-i", "sine=frequency=440",
            "-t", "4", "-shortest" }.Concat(make).Append(odd).ToArray());
        string? error = null;
        try
        {
            var swap = await new Saver(tools).RunAsync(new SaveRequest(odd, SaveKind.Compress, null, 50, false), null, null, CancellationToken.None);
            var outInfo = await tools.ProbeAsync(swap.NewPath);
            Check($"compress works on {name} (sound kept)", outInfo.HasAudio && outInfo.VideoCodec == "hevc", outInfo.AudioCodecs.FirstOrDefault() ?? "no sound");
            File.Delete(swap.NewPath);
        }
        catch (Exception ex) { error = ex.Message; Check($"compress works on {name} (sound kept)", false, error); }
    }

    // A 10-bit 4:2:2 picture, which many graphics card encoders refuse: compress must still finish (on the processor if needed)
    var pro = Path.Combine(work, "pro-422.mov");
    await RunFfmpeg(tools.Ffmpeg, new[] { "-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30", "-t", "3",
        "-c:v", "prores_ks", "-profile:v", "3", "-pix_fmt", "yuv422p10le", pro });
    try
    {
        var swap = await new Saver(tools).RunAsync(new SaveRequest(pro, SaveKind.Compress, null, 50, Hardware: true), null, null, CancellationToken.None);
        Check("compress finishes when the graphics card encoder refuses the file", File.Exists(swap.NewPath));
        File.Delete(swap.NewPath);
    }
    catch (Exception ex) { Check("compress finishes when the graphics card encoder refuses the file", false, ex.Message); }
}

// ---------------- Permanent replace puts the new file in place first ----------------
if (!logicOnly && !diagnosticsOnly)
{
    var orig = Path.Combine(work, "perm.mp4");
    var made = Path.Combine(work, ".perm.screenbox-trim.mp4");
    File.WriteAllText(orig, "old"); File.WriteAllText(made, "new");
    var swap = FileSwap.Replace(orig, made, orig, permanent: true);
    Check("permanent replace with the same name swaps in the new file", File.ReadAllText(orig) == "new" && !File.Exists(made) && !swap.CanUndo);
    var orig2 = Path.Combine(work, "perm2.mov");
    var made2 = Path.Combine(work, ".perm2.screenbox-trim.mp4");
    var target2 = Path.Combine(work, "perm2.mp4");
    File.WriteAllText(orig2, "old"); File.WriteAllText(made2, "new");
    FileSwap.Replace(orig2, made2, target2, permanent: true);
    Check("permanent replace to a new name keeps the new file and removes the old", File.ReadAllText(target2) == "new" && !File.Exists(orig2) && !File.Exists(made2));
    File.Delete(orig); File.Delete(target2);
}

Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
return failures;
