using System.Diagnostics;

namespace ScreenboxTrim;

// Test only. SCREENBOXTRIM_TEST_SCRUB=1 runs a scripted scrub after the first video plays and logs test.scrub.*:
// how long jumps take, the old way of dragging against the new one, and photos of the screen mid-drag.
// SCREENBOXTRIM_TEST_SCRUB_TRACE=1 logs everything LibVLC says around single jumps, =2 probes the stall after a
// pause (see PauseHere), =3 photographs how far the picture moves when pausing. Nothing here runs in normal use.
public sealed partial class MainWindow
{
    private bool _scrubTestDone;
    private System.Collections.Concurrent.ConcurrentQueue<string> _vlcTrace;   // test only: every LibVLC message

    /// <summary>
    /// Test only: play, pause, wait, then jump in the given way. Photographs the screen 350 ms after the jump and
    /// reports how long the picture took to be announced (-1: not within 2.5 s).
    /// </summary>
    private async Task StallProbeAsync(string name, int waitMs, long ms, Func<long, Task> send, Func<Task> onPause = null)
    {
        _mp.SetPause(false);
        await Task.Delay(1200);
        _mp.SetPause(true);
        if (onPause != null) await onPause();
        if (waitMs > 0) await Task.Delay(waitMs);
        int before = Volatile.Read(ref _anyPictures);
        long sent = Stopwatch.GetTimestamp();
        await send(ms);
        for (int i = 0; i < 250 && Volatile.Read(ref _anyPictures) == before; i++) await Task.Delay(10);
        double announced = Volatile.Read(ref _anyPictures) == before ? -1 : Ms(sent, Volatile.Read(ref _anyPictureStamp));
        await Task.Delay(500);
        App.Event("test.scrub.stall", $"{name}; waitMs={waitMs}; askedMs={ms}; announcedMs={announced:0}; playerMs={_mp.Time}");
    }

    /// <summary>Test only: one jump, with everything LibVLC says for a while afterwards and a snapshot of the picture on screen.</summary>
    private async Task TraceJumpAsync(string name, long ms, bool playing)
    {
        _mp.SetPause(!playing);
        await Task.Delay(500);
        var trace = _vlcTrace = new();
        long sent = Stopwatch.GetTimestamp();
        _mp.Time = ms;
        await Task.Delay(400);
        _vlcTrace = null;
        int n = 0;
        foreach (var line in trace)
        {
            var parts = line.Split('|', 4);
            if (++n > 45) break;
            App.Event("test.scrub.trace", $"{name} +{Ms(sent, long.Parse(parts[0])):0.0}ms {parts[1]} {parts[2]}: {parts[3]}");
        }
        string shot = Path.Combine(App.DataDir, $"shot-{name}.png");
        bool ok = _mp.TakeSnapshot(0, shot, 0, 0);
        await Task.Delay(700);
        App.Event("test.scrub.shot", $"{name}; askedMs={ms}; ok={ok}; file={shot}; exists={File.Exists(shot)}");
    }

    /// <summary>Sends one jump directly and returns how long its first picture took (ms), or -1 if none came.</summary>
    private async Task<double> TimeJumpAsync(long ms)
    {
        int before = Volatile.Read(ref _anyPictures);
        long sent = Stopwatch.GetTimestamp();
        _mp.Time = ms;
        for (int i = 0; i < 150 && Volatile.Read(ref _anyPictures) == before; i++) await Task.Delay(10);
        await Task.Delay(60);
        return Volatile.Read(ref _anyPictures) == before ? -1 : Ms(sent, Volatile.Read(ref _anyPictureStamp));
    }

    /// <summary>Test only: pictures the player says it put on screen and threw away so far.</summary>
    private (int Shown, int Lost) PictureCounts()
    {
        using var media = _mp.Media;
        if (media == null) return (0, 0);
        var stats = media.Statistics;
        return (stats.DisplayedPictures, stats.LostPictures);
    }

    /// <summary>Test only: the counts are refreshed by the player on a jump, so nudge it and read them.</summary>
    private async Task<string> PicturesSinceAsync((int Shown, int Lost) before)
    {
        _mp.SetPause(true);
        await Task.Delay(300);
        _mp.Time = _mp.Time + 1;
        await Task.Delay(300);
        var now = PictureCounts();
        return $"onScreen={now.Shown - before.Shown}; thrownAway={now.Lost - before.Lost}";
    }

    /// <summary>The way the bar used to scrub: a jump to the nearest keyframe every 50 ms, whatever the player is doing.</summary>
    private async Task<string> OldDragAsync(double from, double to, int ms, bool playing)
    {
        _mp.SetPause(!playing);
        await Task.Delay(400);
        var counts = PictureCounts();
        int before = Volatile.Read(ref _anyPictures), jumps = 0;
        long start = Stopwatch.GetTimestamp();
        while (Ms(start, Stopwatch.GetTimestamp()) < ms)
        {
            double p = Ms(start, Stopwatch.GetTimestamp()) / ms;
            _mp.Time = (long)(NearestKeyframe(from + (to - from) * p) * 1000);
            jumps++;
            await Task.Delay(50);
        }
        int pictures = Volatile.Read(ref _anyPictures) - before;
        return $"jumps={jumps}; pictures={pictures}; {await PicturesSinceAsync(counts)}";
    }

    /// <summary>A drag through the real path: the pointer position changes about every 8 ms, as a mouse does.</summary>
    private async Task<string> NewDragAsync(double from, double to, int ms)
    {
        var counts = PictureCounts();
        int before = Volatile.Read(ref _anyPictures);
        bool wasPlaying = _mp.IsPlaying;
        BeginScrub();
        long start = Stopwatch.GetTimestamp();
        while (Ms(start, Stopwatch.GetTimestamp()) < ms)
        {
            ScrubTo(from + (to - from) * Ms(start, Stopwatch.GetTimestamp()) / ms, false);
            await Task.Delay(8);
        }
        int jumps = _statJumps, key = _statKey, exact = _statExact;
        _scrubResume = false;
        EndScrub(to);
        await Task.Delay(300);
        double average = _statPictures > 0 ? _statWaitSum / _statPictures : 0;
        string result = $"jumps={jumps}; keyframe={key}; exact={exact}; pictures={Volatile.Read(ref _anyPictures) - before}; avgWaitMs={average:0}; maxWaitMs={_statWaitMax:0}; {await PicturesSinceAsync(counts)}";
        if (wasPlaying) _mp.SetPause(false);
        await Task.Delay(300);
        return result;
    }

    /// <summary>
    /// Test only: drag fast, stop feeding positions at an arbitrary moment and photograph what is on screen right
    /// then. The frame counter in the photo shows whether the pictures of the latest jumps really reached the screen.
    /// </summary>
    private async Task FreezeShotAsync(int index, double from, double to, int ms)
    {
        if (_mp.IsPlaying) PauseHere();
        await Task.Delay(300);
        BeginScrub();
        long start = Stopwatch.GetTimestamp();
        while (Ms(start, Stopwatch.GetTimestamp()) < ms)
        {
            ScrubTo(from + (to - from) * Ms(start, Stopwatch.GetTimestamp()) / ms, false);
            await Task.Delay(8);
        }
        _seekWanted = -1; _seekTimer.Stop();
        long now = Stopwatch.GetTimestamp();
        string state = $"lastSentMs={_seekLastMs}; previousSentMs={_seekPreviousMs}; waiting={Volatile.Read(ref _seekState) != 0}; sinceSendMs={Ms(_seekSentStamp, now):0}; sincePictureMs={Ms(Volatile.Read(ref _pictureStamp), now):0}; jumps={_statJumps}";
        string shot = Path.Combine(App.DataDir, $"freeze-{index}.png");
        _mp.TakeSnapshot(0, shot, 0, 0);
        await Task.Delay(800);
        App.Event("test.scrub.freeze", $"{index}; {state}; photo={File.Exists(shot)}");
        EndScrub(_currentSec);
        await Task.Delay(300);
    }

    /// <summary>Test only (SCREENBOXTRIM_TEST_SCRUB=1): times jumps and compares the old and new ways of dragging. Logs test.scrub.*</summary>
    private async void RunScrubTestOnce()
    {
        if (_scrubTestDone || Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_SCRUB") != "1") return;
        _scrubTestDone = true;
        try
        {
            for (int i = 0; i < 150 && FileKeyframes == null; i++) await Task.Delay(100);
            await Task.Delay(600);
            var keys = FileKeyframes;
            double length = CurrentLength;
            if (keys == null || keys.Count < 4 || length <= 0) { App.Event("test.scrub.done", "no keyframes"); return; }
            double spacing = (keys[^1] - keys[0]) / (keys.Count - 1);
            App.Event("test.scrub.start", $"length={length:0.000}; keyframes={keys.Count}; spacing={spacing:0.000}; video={_info?.VideoCodec} {_info?.Width}x{_info?.Height}");

            // 1. How long one jump takes to show its picture, paused, by where it lands between two keyframes
            _mp.SetPause(true);
            await Task.Delay(500);
            double key = keys[keys.Count / 2];
            var cost = new List<string>();
            foreach (var (name, at) in new (string, double)[]
            {
                ("keyUp", Math.Ceiling(key * 1000 - 1e-6) / 1000), ("keyDown", Math.Floor(key * 1000 - 0.5) / 1000),
                ("quarter", key + spacing * 0.25), ("half", key + spacing * 0.5), ("almostNext", key + spacing * 0.95),
                ("dragJump", KeyMs(key) / 1000.0),
            })
            {
                await TimeJumpAsync((long)(keys[2] * 1000));
                cost.Add($"{name}={await TimeJumpAsync((long)Math.Round(at * 1000)):0}");
            }
            App.Event("test.scrub.cost", string.Join("; ", cost) + $"; key={key:0.0000}");
            if (Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_SCRUB_TRACE") == "3")
            {
                // How far the picture moves when a pause is followed by a jump "to where it already is":
                // a photo at the pause, the jump, and a photo afterwards
                for (int i = 0; i < 4; i++)
                {
                    _mp.SetPause(false);
                    await Task.Delay(900 + i * 137);
                    double at = ClampSeek((ClockAt(Stopwatch.GetTimestamp()) + PauseLeadMs) / 1000.0);
                    _mp.SetPause(true);
                    _mp.TakeSnapshot(0, Path.Combine(App.DataDir, $"nudge-{i * 2}.png"), 0, 0);
                    _mp.Time = (long)(at * 1000);
                    await Task.Delay(1800);
                    _mp.TakeSnapshot(0, Path.Combine(App.DataDir, $"nudge-{i * 2 + 1}.png"), 0, 0);
                    await Task.Delay(300);
                    App.Event("test.scrub.nudge", $"{i}; clockMs={at * 1000:0}; playerMs={_mp.Time}");
                }
                App.Event("test.scrub.done", "nudge");
                return;
            }
            if (Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_SCRUB_TRACE") == "2")
            {
                // Which jumps stall after "play, pause, wait", and what avoids it
                int k = keys.Count / 5;
                Task Jump(long ms) { _mp.Time = ms; return Task.CompletedTask; }
                await StallProbeAsync("0-plain-wait500", 500, KeyMs(keys[k]), Jump);
                await StallProbeAsync("1-plain-wait200", 200, KeyMs(keys[k + 1]), Jump);
                await StallProbeAsync("2-plain-wait1500", 1500, KeyMs(keys[k + 2]), Jump);
                // A: step one frame right at the pause
                await StallProbeAsync("A-step-at-pause", 600, KeyMs(keys[k + 3]), Jump, () => { _mp.NextFrame(); return Task.CompletedTask; });
                // B: jump to where it already is, right at the pause
                await StallProbeAsync("B-samespot-at-pause", 600, KeyMs(keys[k + 4]), Jump, () => { _mp.Time = _mp.Time; return Task.CompletedTask; });
                // C: step one frame just before the jump
                await StallProbeAsync("C-step-before-jump", 600, KeyMs(keys[k + 5]), async ms => { _mp.NextFrame(); await Task.Delay(50); _mp.Time = ms; });
                // D: play for a moment, pause again, then jump
                await StallProbeAsync("D-play60-pause-jump", 600, KeyMs(keys[k + 6]), async ms => { _mp.SetPause(false); await Task.Delay(60); _mp.SetPause(true); _mp.Time = ms; });
                // E: jump while playing, pause once it is on its way
                await StallProbeAsync("E-play-jump-pause80", 600, KeyMs(keys[k + 7]), async ms => { _mp.SetPause(false); _mp.Time = ms; await Task.Delay(80); _mp.SetPause(true); });
                // F: jump while playing, pause at once
                await StallProbeAsync("F-play-jump-pause0", 600, KeyMs(keys[k + 8]), ms => { _mp.SetPause(false); _mp.Time = ms; _mp.SetPause(true); return Task.CompletedTask; });
                App.Event("test.scrub.done", "stall");
                return;
            }
            if (Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_SCRUB_TRACE") == "1")
            {
                int n = keys.Count;
                await TraceJumpAsync("pausedKey", (long)(keys[n / 4] * 1000), false);
                await TraceJumpAsync("pausedKeyPlus1", (long)(keys[n / 3] * 1000) + 1, false);
                await TraceJumpAsync("pausedLate", (long)((keys[n / 2] + spacing * 0.9) * 1000), false);
                await TraceJumpAsync("playingKey", (long)(keys[n * 2 / 3] * 1000), true);
                // Play for a while, pause, wait, then jump: the case where the first freeze test showed no picture
                _mp.SetPause(false);
                await Task.Delay(1500);
                await TraceJumpAsync("afterPause1", KeyMs(keys[n / 5]), false);
                await TraceJumpAsync("afterPause2", KeyMs(keys[n / 5 + 2]), false);
                App.Event("test.scrub.done", "trace");
                return;
            }

            double a = length * 0.1, b = length * 0.9;
            // 2. A fast drag across most of the video, three seconds: the old way while playing and paused, then the new way
            App.Event("test.scrub.old_playing", await OldDragAsync(a, b, 3000, playing: true));
            App.Event("test.scrub.old_paused", await OldDragAsync(b, a, 3000, playing: false));
            _mp.SetPause(false);
            await Task.Delay(600);
            App.Event("test.scrub.new_fast", await NewDragAsync(a, b, 3000) + $"; playingAfter={_mp.IsPlaying}");
            await Task.Delay(400);
            for (int i = 0; i < 5; i++) await FreezeShotAsync(i, a, b, 700 + i * 173);
            _mp.SetPause(false);
            await Task.Delay(500);

            // 3. A slow drag inside two stretches: the exact frames should show
            App.Event("test.scrub.new_slow", await NewDragAsync(key, key + spacing * 2, 3000) + $"; playingAfter={_mp.IsPlaying}");

            // 4. A click while playing: one jump, and it keeps playing from there
            double click = length * 0.3;
            BeginScrub(); ScrubTo(click, true);
            await Task.Delay(90);
            EndScrub(click);
            int clickJumps = _statJumps;
            await Task.Delay(700);
            App.Event("test.scrub.click", $"jumps={clickJumps}; playing={_mp.IsPlaying}; asked={click:0.000}; shown={_currentSec:0.000}; player={_mp.Time / 1000.0:0.000}");

            // 5. Paused: drag, rest (the exact frame should follow), let go; the readout must stay where it was dropped
            if (_mp.IsPlaying) PauseHere();
            await Task.Delay(500);
            double drop = key + spacing * 0.4;
            BeginScrub(); ScrubTo(drop - 3, false);
            await Task.Delay(30);
            ScrubTo(drop, false);
            await Task.Delay(450);
            string rest = $"restJumps={_statJumps}; restExact={_statExact}; lastSentMs={_seekLastMs}";
            EndScrub(drop);
            int dropJumps = _statJumps;
            await Task.Delay(900);
            App.Event("test.scrub.drop", $"{rest}; jumps={dropJumps}; asked={drop:0.000}; shown={_currentSec:0.000}; bar={SeekBar.Time:0.000}; player={_mp.Time / 1000.0:0.000}; playing={_mp.IsPlaying}");
            App.Event("test.scrub.done", "ok");
        }
        catch (Exception ex) { App.Log("scrub test", ex); App.Event("test.scrub.done", "failed"); }
    }
}
