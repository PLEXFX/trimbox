using System.Diagnostics;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using Microsoft.UI.Xaml.Media;

namespace ScreenboxTrim;

// Every jump in the video goes through here: the play bar, the Trim strip, the bottom player's slider and the keys.
//
// Why scrubbing was rough before (seen in the session logs): jumps went out on a fixed 50 ms beat whether or not
// the last one had produced a picture; the video kept playing underneath, so the player threw late pictures away
// and the sound came out in fragments; the same spot was sent again and again; a plain click jumped twice; and
// the time readout was written by both the pointer and the player.
//
// The rules now:
//  - A drag pauses the video and resumes it afterwards if it was playing.
//  - The player is sent one jump at a time, and the next waits until the picture for the last one has been
//    decoded, so pictures are never thrown away half made. Only the newest position is kept while waiting.
//    LibVLC has no event for "picture ready", but it logs two debug lines that say it: "end of video preroll"
//    (always, when the jump lands after frames it had to decode and drop) and "Received first picture" (only
//    when decoding is quicker than its read-ahead, which while paused takes a few milliseconds). Measured on
//    this PC: a paused jump onto a keyframe of a 1080p H.264 file gave neither line. So drag jumps land a few
//    frames past the keyframe, which makes the first line reliable, and when neither line comes the jump is
//    given a short fixed time instead.
//  - While the pointer moves fast the player goes to the nearest keyframe (a few frames to decode). When the
//    pointer slows inside the same stretch, or rests, it goes to the exact frame.
//  - The same spot is never sent twice, a click is one exact jump, and letting go always lands exactly.
//  - During a drag the pointer alone decides the playhead and the time readout. After a jump, times the player
//    reports are ignored until they belong to the new position.
public sealed partial class MainWindow
{
    private const double MinGapMs = 30;       // jumps are never closer together than this
    private const double ShowGapMs = 20;      // a picture that just arrived stays up at least this long
    private const double RestMs = 110;        // pointer still this long during a drag: show the exact frame
    private const double KeyWaitMs = 250;     // longest wait for a keyframe picture before moving on
    private const double ExactWaitMs = 700;   // the same for an exact frame (a whole stretch may need decoding)
    private const double BlindGapMs = 70;     // the time a jump gets when this video's pictures are not announced
    private const double AudioPaceMs = 60;    // songs have no pictures to wait for
    private const double KeyMargin = 0.09;    // drag jumps land this far past the keyframe (seconds), see above
    private const double PauseLeadMs = 35;    // see PauseHere

    private DispatcherQueueTimer _seekTimer;
    private double _seekWanted = -1;          // newest position asked for and not yet sent (seconds)
    private bool _seekWantedExact;
    private long _seekSentMs = -1;            // where the paused player was last sent; -1 once it may have moved on
    private long _seekLastMs = -1;            // the last jump of any kind
    private long _seekPreviousMs = -1;        // and the one before it (scrub test only)
    private long _seekSentStamp;
    private bool _seekSentExact;
    private bool _seekSentAnnounced;          // the last jump decodes frames first, so its picture will be announced
    private int _seekMisses;                  // jumps in a row whose picture was never announced
    private long _seekKeyMs = -1;             // the keyframe nearest the last jump
    private int _seekState;                   // 0 idle, 1 sent, 2 the player has started on it (set from VLC threads)
    private long _pictureStamp;               // when the picture for the last jump arrived (set from a VLC thread)
    private int _anyPictures;                 // every first picture, for the scrub test
    private long _anyPictureStamp;
    private bool _scrubActive, _scrubResume, _scrubMoved;
    private long _scrubMoveStamp, _scrubStartStamp;
    private double _dragVelocity, _dragLastPosition;
    private int _statJumps, _statKey, _statExact, _statPictures;
    private double _statWaitSum, _statWaitMax;

    // The position shown between the player's coarse time reports
    private double _clockMs;
    private long _clockStamp;
    private long _reportedMs = -1, _reportedStamp;
    private readonly object _reportLock = new();
    private long _eventMs = -1, _eventStamp;  // the player's last announced time and when (set from a VLC thread)
    private bool _playingNow;
    private long _pauseStamp;                 // when this code last paused the video
    private double _rateNow = 1;
    private bool _seekGuard;
    private long _seekGuardMs, _seekGuardStamp;
    private bool _framesHooked;

    private static double Ms(long from, long to) => (to - from) * 1000.0 / Stopwatch.Frequency;

    private void WireSeek()
    {
        _seekTimer = DispatcherQueue.CreateTimer();
        _seekTimer.Interval = TimeSpan.FromMilliseconds(8);
        _seekTimer.IsRepeating = true;
        _seekTimer.Tick += (_, _) => PumpSeek();
        SeekBar.DragStarted += BeginScrub;
        SeekBar.DragMoved += ScrubTo;
        SeekBar.EdgeCommitted += ApplyScannedKeys;
        SeekBar.DragEnded += seconds =>
        {
            ApplyScannedKeys();
            EndScrub(seconds);
            UpdateEditUi();
        };
    }

    private double ClampSeek(double seconds) => Math.Clamp(seconds, 0, Math.Max(0, CurrentLength - 0.05));

    /// <summary>Shows a position at once (playhead, readout, bottom bar) and makes it the clock's starting point.</summary>
    private void ShowPosition(double seconds)
    {
        long now = Stopwatch.GetTimestamp();
        _clockMs = seconds * 1000;
        _clockStamp = now;
        _seekGuard = true; _seekGuardMs = (long)_clockMs; _seekGuardStamp = now;
        _currentSec = seconds;
        SeekBar.Time = seconds;
        UpdateTimeText();
        if (_mini) UpdateMiniProgress();
    }

    // ---------- one jump (keys, buttons, the editor) ----------

    private void SeekToSeconds(double seconds, bool userInitiated = true)
    {
        if (_mp == null || _path == null) return;
        if (_scrubActive) { ScrubTo(seconds, true); return; }
        if (userInitiated) _lastUserSeek = DateTime.UtcNow;
        seconds = ClampSeek(seconds);
        _seekWanted = seconds; _seekWantedExact = true;
        ShowPosition(seconds);
        PumpSeek();
    }

    // ---------- pausing ----------

    /// <summary>
    /// Pauses a playing video and sends it straight to the spot it is already at.
    /// Why: LibVLC's hardware decoder keeps decoding after a pause until it has used up its few picture
    /// buffers, then waits a full second for one. A jump made in that second (roughly 0.15 to 1.2 s after
    /// pausing) shows nothing until the wait is over: the picture freezes for about a second, and LibVLC logs
    /// "hardware acceleration picture allocation failed". A jump made right at the pause empties the decoder
    /// before it gets there, and every jump after that answers in a few milliseconds. Measured in the scrub
    /// test: about 1030 ms without this, 5 to 8 ms with it, on HEVC 5120x1440 and on H.264 1080p.
    /// </summary>
    /// <param name="jumpNow">False when another jump is about to be asked for (a click on the bar): that one does the job.</param>
    private void PauseHere(bool jumpNow = true)
    {
        if (_mp == null || _path == null) return;
        long now = Stopwatch.GetTimestamp();
        // A song has no pictures to get stuck on
        if (_isAudio) { _mp.SetPause(true); _playingNow = false; _pauseStamp = now; _seekSentMs = -1; return; }
        // The picture on screen when the pause lands is a little ahead of the time the player last announced
        // (measured with photos of a frame counter: 20 to 45 ms), so aim that far ahead to keep the same picture
        double at = ClampSeek(Math.Max(0, (ClockAt(now) + PauseLeadMs) / 1000.0));
        _mp.SetPause(true);
        _playingNow = false; _pauseStamp = now;
        _seekSentMs = -1;
        _seekWanted = at; _seekWantedExact = true;
        ShowPosition(at);
        if (jumpNow) PumpSeek(); else StartSeekTimer();
    }

    /// <summary>Pauses just before a jump that is asked for in the same moment (that jump does what PauseHere's does).</summary>
    private void PauseForJump()
    {
        _mp.SetPause(true);
        _playingNow = false; _pauseStamp = Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// Makes a paused player show the picture it is already on once more. LibVLC only fills a screenshot request when
    /// it next displays a picture, and paused it displays none: every request then ran into LibVLC's own 500 ms limit
    /// ("Failed to grab a snapshot"). The request must already be waiting when this is called.
    /// This is not a jump of the user's, so none of the jump bookkeeping changes: ReleaseStillAfterRedraw must not
    /// take it for one. False when there is nothing to do, or a jump on its way will show a picture anyway.
    /// </summary>
    private bool ShowPausedPictureAgain()
    {
        if (_mp == null || _path == null || _isAudio || _opening || _ended || _scrubActive || _seekWanted >= 0 || _mp.IsPlaying) return false;
        if (Volatile.Read(ref _seekState) != 0 && _seekSentAnnounced && Ms(_seekSentStamp, Stopwatch.GetTimestamp()) < ExactWaitMs) return false;
        _mp.Time = _seekSentMs >= 0 ? _seekSentMs : (long)(_currentSec * 1000);
        return true;
    }

    // ---------- a drag ----------

    /// <summary>A drag began on one of the bars: hold the video still until it ends.</summary>
    private void BeginScrub()
    {
        if (_scrubActive || _mp == null || _path == null) return;
        _scrubActive = true; _scrubMoved = false;
        if (_opening)
        {
            // Still opening: let it open paused, and start it when the drag ends
            _scrubResume = _autoplayOnPlaying;
            _autoplayOnPlaying = false;
        }
        else
        {
            _scrubResume = !_ended && _mp.IsPlaying;
            // A press that moves the playhead asks for its own jump in this same moment; a press that picks
            // the playhead or a handle up does not, so the jump "to where it already is" goes out on the next tick
            if (_scrubResume) PauseHere(jumpNow: false);
        }
        _seekKeyMs = -1;
        _dragVelocity = 0;
        _dragLastPosition = _currentSec;
        _scrubStartStamp = _scrubMoveStamp = Stopwatch.GetTimestamp();
        _statJumps = _statKey = _statExact = _statPictures = 0;
        _statWaitSum = _statWaitMax = 0;
        _lastUserSeek = DateTime.UtcNow;
    }

    /// <summary>The drag is now here. <paramref name="exact"/> asks for the exact frame straight away (a click).</summary>
    private void ScrubTo(double seconds, bool exact)
    {
        if (_mp == null || _path == null) return;
        if (!_scrubActive) BeginScrub();
        seconds = ClampSeek(seconds);
        _seekWanted = seconds; _seekWantedExact = exact;
        if (!exact) _scrubMoved = true;
        long now = Stopwatch.GetTimestamp();
        double gap = Ms(_scrubMoveStamp, now);
        if (exact || gap >= RestMs) _dragVelocity = 0;
        else _dragVelocity = 0.65 * _dragVelocity + 0.35 * (seconds - _dragLastPosition) * 1000 / Math.Max(4, gap);
        _dragLastPosition = seconds;
        _scrubMoveStamp = now;
        _lastUserSeek = DateTime.UtcNow;
        ShowPosition(seconds);
        PumpSeek();
    }

    /// <summary>The drag ended: land exactly, then carry on playing if it was playing.</summary>
    private void EndScrub(double seconds)
    {
        if (!_scrubActive) { SeekToSeconds(seconds); return; }
        bool resume = _scrubResume;
        _scrubActive = false; _scrubResume = false;
        if (_mp == null || _path == null) { _seekWanted = -1; _seekTimer.Stop(); return; }
        seconds = ClampSeek(seconds);
        _seekWanted = seconds; _seekWantedExact = true;
        _lastUserSeek = DateTime.UtcNow;
        ShowPosition(seconds);
        PumpSeek(final: true);
        if (resume)
        {
            if (_opening) _autoplayOnPlaying = true;
            else if (!_ended) { _mp.SetPause(false); _seekSentMs = -1; }
        }
        UpdatePlayIcon();
        double average = _statPictures > 0 ? _statWaitSum / _statPictures : 0;
        App.Event("player.scrub", $"ms={Ms(_scrubStartStamp, Stopwatch.GetTimestamp()):0}; jumps={_statJumps}; keyframe={_statKey}; exact={_statExact}; pictures={_statPictures}; avgWaitMs={average:0}; maxWaitMs={_statWaitMax:0}; resumed={resume}; seconds={seconds:0.000}");
    }

    /// <summary>Forgets anything half done. Used when another video is opened or this one closes.</summary>
    private void ResetSeek(long positionMs)
    {
        _scrubActive = false; _scrubResume = false;
        _seekWanted = -1; _seekSentMs = _seekLastMs = _seekKeyMs = -1;
        _seekMisses = 0;
        _seekTimer?.Stop();
        Volatile.Write(ref _seekState, 0);
        _clockMs = positionMs; _clockStamp = Stopwatch.GetTimestamp();
        _reportedMs = -1; _seekGuard = false;
        lock (_reportLock) _eventMs = -1;
    }

    // ---------- sending ----------

    /// <summary>Index of the keyframe nearest a time, or -1 when the keyframes are not known.</summary>
    private int NearestKeyIndex(double seconds)
    {
        var keys = FileKeyframes;
        if (keys == null || keys.Count == 0) return -1;
        int lo = 0, hi = keys.Count - 1;
        while (lo < hi) { int mid = (lo + hi) / 2; if (keys[mid] < seconds) lo = mid + 1; else hi = mid; }
        return lo > 0 && Math.Abs(keys[lo - 1] - seconds) < Math.Abs(keys[lo] - seconds) ? lo - 1 : lo;
    }

    private double NearestKeyframe(double seconds)
    {
        int i = NearestKeyIndex(seconds);
        return i < 0 ? seconds : Math.Max(0, FileKeyframes[i]);
    }

    /// <summary>
    /// Where a drag jump to the keyframe nearest a time is sent (ms): a little past the keyframe, so the player
    /// decodes the keyframe and a few frames after it and then says the picture is ready. Never as far as
    /// halfway to the next keyframe, and never short of the keyframe, which would decode the whole stretch before it.
    /// </summary>
    private long KeyMs(double seconds)
    {
        int i = NearestKeyIndex(seconds);
        if (i < 0) return (long)(seconds * 1000);
        var keys = FileKeyframes;
        double key = Math.Max(0, keys[i]);
        double room = (i + 1 < keys.Count ? keys[i + 1] : CurrentLength) - key;
        return (long)Math.Ceiling((key + Math.Clamp(room * 0.4, 0, KeyMargin)) * 1000 - 1e-6);
    }

    /// <summary>True when a jump to this time makes the player decode and drop frames first (it is clearly past a keyframe).</summary>
    private bool DecodesAhead(long ms)
    {
        var keys = FileKeyframes;
        if (keys == null || keys.Count == 0) return false;
        double seconds = ms / 1000.0;
        int lo = 0, hi = keys.Count - 1;
        while (lo < hi) { int mid = (lo + hi + 1) / 2; if (keys[mid] <= seconds) lo = mid; else hi = mid - 1; }
        return seconds - keys[lo] >= 0.07;
    }

    private void StartSeekTimer() { if (!_seekTimer.IsRunning) _seekTimer.Start(); }

    /// <summary>Sends the newest wanted position when the player is ready for it. Runs on the UI thread only.</summary>
    private void PumpSeek(bool final = false)
    {
        if (_mp == null || _path == null || _seekWanted < 0) { _seekTimer.Stop(); return; }
        long now = Stopwatch.GetTimestamp();
        if (_ended)
        {
            // The video stopped at its end: open it again, paused, at the new spot
            _ended = false;
            long at = (long)(_seekWanted * 1000);
            _seekWanted = -1; _seekSentMs = -1; _seekTimer.Stop();
            _ = StartPlaybackAsync(_path, at, false, _openGeneration, _openCts.Token);
            return;
        }
        if (_opening)
        {
            // Still opening: it starts at the newest spot asked for
            _startOnPlayingMs = (long)(_seekWanted * 1000);
            if (final || !_scrubActive) { _seekWanted = -1; _seekTimer.Stop(); } else StartSeekTimer();
            return;
        }

        double sinceSend = Ms(_seekSentStamp, now);
        bool scrub = _scrubActive && !final;
        var keys = FileKeyframes;

        // Where to send the player: the exact spot, or the nearest keyframe while the pointer is moving fast
        long ms = (long)(_seekWanted * 1000);
        bool exact = true;
        if (scrub && !_seekWantedExact && keys != null && keys.Count > 0)
        {
            long keyMs = KeyMs(_seekWanted);
            bool resting = Ms(_scrubMoveStamp, now) >= RestMs;
            // Avoid jumping to a future keyframe and then decoding backwards as
            // the mouse keeps moving forward. Slow drags follow exact frames.
            bool fast = Math.Abs(_dragVelocity) >= 5;
            bool ahead = _dragVelocity > 0 ? keyMs > ms : keyMs < ms;
            if (!resting && fast && (keyMs != _seekKeyMs || (ahead && !_seekSentExact)))
            {
                ms = keyMs;
                exact = false;
            }
        }

        // Already there: nothing to send
        bool sameSpot = ms == _seekSentMs || (final && !_scrubMoved && ms == _seekLastMs && sinceSend < 1000);
        if (sameSpot)
        {
            if (exact) { _seekWanted = -1; _seekTimer.Stop(); } else StartSeekTimer();
            return;
        }

        if (!final)
        {
            if (Volatile.Read(ref _seekState) != 0)
            {
                // The last jump has not announced its picture yet. A keyframe is the quickest thing the player
                // can show, so it is always allowed to finish. An exact frame can take long on videos whose
                // keyframes are far apart: if the pointer has moved on to another stretch since, it is replaced.
                // Jumps that are not expected to announce a picture, and videos that have stopped announcing
                // them, get a short fixed time instead.
                double limit = !_seekSentAnnounced || _seekMisses >= 2 ? BlindGapMs : _seekSentExact ? ExactWaitMs : KeyWaitMs;
                // Bound stale waits during continuous motion, including before indexing.
                // Keep the one-slot target and the precise final seek on release.
                bool movedOn = _scrubMoved && Math.Abs(ms - _seekLastMs) >= 400;
                bool replace = scrub && !_isAudio && ((_seekSentExact && !exact && sinceSend >= MinGapMs)
                    || (movedOn && sinceSend >= BlindGapMs));
                if (sinceSend < limit && !replace) { StartSeekTimer(); return; }
                if (!replace && _seekSentAnnounced) _seekMisses++;
            }
            else if (sinceSend < (_isAudio ? AudioPaceMs : MinGapMs) || Ms(Volatile.Read(ref _pictureStamp), now) < ShowGapMs)
            {
                StartSeekTimer();
                return;
            }
        }

        _seekKeyMs = keys != null && keys.Count > 0 ? KeyMs(_seekWanted) : -1;
        bool playing = !_scrubActive && _mp.IsPlaying;
        _seekPreviousMs = _seekLastMs;
        _seekLastMs = ms;
        _seekSentMs = playing ? -1 : ms;
        _seekSentExact = exact;
        _seekSentAnnounced = DecodesAhead(ms);
        Volatile.Write(ref _seekSentStamp, now);
        Volatile.Write(ref _seekState, _isAudio ? 0 : 1);
        _mp.Time = ms;
        _statJumps++;
        if (exact) _statExact++; else _statKey++;
        // After a keyframe the exact spot is still owed: it follows when the pointer slows down or rests
        if (exact) { _seekWanted = -1; _seekTimer.Stop(); } else StartSeekTimer();
    }

    /// <summary>VLC thread: the player emptied its buffer, so it has started on the newest jump.</summary>
    private void OnPlayerStartedJump() => Interlocked.CompareExchange(ref _seekState, 2, 1);

    /// <summary>VLC thread: the first picture after a jump was decoded and handed to the screen.</summary>
    private void OnFirstPicture()
    {
        NoteFirstPictureForCover();
        if (Volatile.Read(ref _clipReady)?.Task.IsCompleted == false)
            DispatchPlayback(() =>
            {
                // VLC can still deliver a picture from the previous clip before the new one plays.
                if (!_opening) _clipReady?.TrySetResult("first_picture");
            });
        long now = Stopwatch.GetTimestamp();
        // Both debug lines can come for one jump, a moment apart: count the picture once
        if (Ms(Volatile.Read(ref _anyPictureStamp), now) > 3) Interlocked.Increment(ref _anyPictures);
        Volatile.Write(ref _anyPictureStamp, now);
        int state = Volatile.Read(ref _seekState);
        if (state == 0) return;
        // Normally the player has announced the jump first. If that was missed, a picture well after the jump still counts.
        if (state == 1 && Ms(Volatile.Read(ref _seekSentStamp), now) < 150) return;
        if (Interlocked.CompareExchange(ref _seekState, 0, state) != state) return;
        Volatile.Write(ref _pictureStamp, now);
        DispatcherQueue.TryEnqueue(() =>
        {
            double wait = Ms(_seekSentStamp, Volatile.Read(ref _pictureStamp));
            _seekMisses = 0;
            if (wait >= 0) { _statPictures++; _statWaitSum += wait; _statWaitMax = Math.Max(_statWaitMax, wait); }
            if (!_closing) PumpSeek();
        });
    }

    // ---------- the clock ----------

    /// <summary>
    /// LibVLC reports its time in coarse steps (about four a second), so the position in between is worked out
    /// from the last report. Small differences between that and a new report are eased in, so the playhead does
    /// not hop; a big difference is a real change of position and is taken at once.
    /// </summary>
    private void UpdateClock(long polledMs, long now)
    {
        // The player takes a moment to say it has paused; right after pausing it here, it has
        bool playing = _mp.IsPlaying && Ms(_pauseStamp, now) > 150;
        if (playing != _playingNow)
        {
            // Keep the position where it has got to when pausing, and count on from now when starting
            _clockMs = ClockAt(now); _clockStamp = now; _playingNow = playing;
        }
        _rateNow = Math.Max(0.1, _mp.Rate);

        // A report is the time the player announced and the moment it announced it. Stamping it then, and not
        // when this timer happens to look, keeps the clock from running up to a tick behind the picture.
        long ms, stamp;
        lock (_reportLock) { ms = _eventMs; stamp = _eventStamp; }
        if (ms < 0) { ms = polledMs; stamp = now; if (ms == _reportedMs) return; }
        else if (stamp == _reportedStamp) return;
        if (ms < 0) return;
        _reportedMs = ms; _reportedStamp = stamp;
        if (_seekGuard)
        {
            // After a jump the player can still report where it was. Paused, the position is simply the one asked for.
            if (!playing || stamp <= _seekGuardStamp) return;
            double since = Ms(_seekGuardStamp, now);
            bool plausible = ms >= _seekGuardMs - 300 && ms <= _seekGuardMs + since * _rateNow + 300;
            if (!plausible && since < 800) return;
            _seekGuard = false;
        }
        double reported = playing ? ms + Math.Min(Ms(stamp, now), 400) * _rateNow : ms;
        double predicted = ClockAt(now), error = reported - predicted;
        _clockMs = playing && Math.Abs(error) < 250 ? predicted + error * 0.5 : reported;
        _clockStamp = now;
    }

    /// <summary>VLC thread: the player announced a new time.</summary>
    private void OnPlayerTime(long ms)
    {
        long now = Stopwatch.GetTimestamp();
        lock (_reportLock) { _eventMs = ms; _eventStamp = now; }
    }

    private double ClockAt(long now) => _playingNow ? _clockMs + Math.Min(Ms(_clockStamp, now), 400) * _rateNow : _clockMs;

    /// <summary>While playing with the controls showing, the playhead moves every screen frame, not 30 times a second.</summary>
    private void HookFrames(bool on)
    {
        if (on == _framesHooked) return;
        _framesHooked = on;
        if (on) CompositionTarget.Rendering += OnFrame; else CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object sender, object e)
    {
        if (_mp == null || _path == null || _opening || _scrubActive || !_playingNow) return;
        SeekBar.Time = Math.Max(0, ClockAt(Stopwatch.GetTimestamp()) / 1000.0);
    }
}
