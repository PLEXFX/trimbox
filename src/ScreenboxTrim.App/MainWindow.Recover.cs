namespace ScreenboxTrim;

// A clip whose picture froze for good (Thomas, 2026-11-18). Log of the case: a 5120x1440 HEVC clip opened with
// "d3d11va: not enough decoding slices in the texture (6/28)", then "hardware acceleration picture allocation
// failed", then "avcodec: avcodec_send_packet critical error"; after that every seek logged "main: buffer deadlock
// prevented" and showed no new picture. The graphics card's decoder had broken. The fix: reopen the clip at the
// same spot with the processor decoding it (":avcodec-hw=none"), for the rest of this run, and say so once.
public sealed partial class MainWindow
{
    /// <summary>Clips that play without the graphics card for the rest of this run.</summary>
    private readonly HashSet<string> _softwareDecode = new(StringComparer.OrdinalIgnoreCase);

    private static bool IsDecoderBroken(string module, string message) =>
        (module == "avcodec" && message.StartsWith("avcodec_send_packet critical error", StringComparison.Ordinal))
        || (module == "main" && message.StartsWith("buffer deadlock prevented", StringComparison.Ordinal));

    private void RecoverFrozenVideo(string reason)
    {
        if (_closing || _saving || _path == null || _isAudio) return;
        // Once per clip: if it happens again on the processor, it is not the graphics card
        if (!_softwareDecode.Add(_path)) return;
        long at = Math.Max(1, (long)(_currentSec * 1000));
        App.Event("player.recover", $"reason={reason}; atMs={at}; editing={_editing}");
        if (_editing)
        {
            // Reopening would leave Trim; the next open of this clip uses the processor
            ShowToast("The picture froze. Close Trim and open the video again to fix it.");
            return;
        }
        OpenFile(_path, startMs: at, autoplay: true, showPlayer: !_mini);
        ShowToast("The picture froze, so the video was reopened using the processor.");
    }

    private bool _recoverTestDone;

    /// <summary>Test only (SCREENBOXTRIM_TEST_RECOVER=1): 1.5 s after the first video plays, acts as if the decoder broke.</summary>
    private async void RunRecoverTestOnce()
    {
        if (_recoverTestDone || Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_RECOVER") != "1") return;
        _recoverTestDone = true;
        try
        {
            await Task.Delay(1500);
            double before = _currentSec;
            RecoverFrozenVideo("test");
            await Task.Delay(2000);
            App.Event("test.recover", $"before={before:0.00}; now={_currentSec:0.00}; playing={_mp?.IsPlaying}; processor={_path != null && _softwareDecode.Contains(_path)}; toast={ToastText.Text}; poster={Poster.Visibility}");
        }
        catch (Exception ex) { App.Log("recover test", ex); }
    }
}
