using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace ScreenboxTrim;

// Test only (SCREENBOXTRIM_TEST_TRIMMOTION=1, with SCREENBOXTRIM_OPEN=<throwaway clip>): opens Trim, waits, closes it,
// twice, and logs every rendered frame of each move (test.trimmotion.frame) so jumps and flashes show up as numbers.
public sealed partial class MainWindow
{
    private bool _trimMotionTestDone;

    private async void RunTrimMotionTestOnce()
    {
        if (_trimMotionTestDone || Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_TRIMMOTION") != "1" || Environment.GetEnvironmentVariable("SCREENBOXTRIM_HOME") == null) return;
        _trimMotionTestDone = true;
        try
        {
            await Task.Delay(2500);
            // Paused, the controls stay up and the picture is still, so the frames show only what Trim changes
            if (Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_TRIMMOTION_PAUSE") == "1") { PauseHere(); ShowControls(); await Task.Delay(800); }
            for (int round = 0; round < 2; round++)
            {
                App.Event("test.trimmotion.enter_soon", "round=" + round);
                await Task.Delay(700);
                var watch = WatchFrames("enter", 600);
                await RequestEditAsync(animate: true);
                await watch;
                await Task.Delay(1200);
                App.Event("test.trimmotion.exit_soon", "round=" + round);
                await Task.Delay(700);
                watch = WatchFrames("exit", 600);
                await ExitEditAsync(animate: true);
                await watch;
                await Task.Delay(1200);
            }
            App.Event("test.trimmotion", "done");
        }
        catch (Exception ex) { App.Log("trim motion test", ex); App.Event("test.trimmotion", "failed"); }
    }

    private Task WatchFrames(string name, int ms)
    {
        var done = new TaskCompletionSource();
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        double last = 0;
        EventHandler<object> tick = null;
        tick = (_, _) =>
        {
            double t = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            double seekY = (SeekBar.RenderTransform as TranslateTransform)?.Y ?? 0;
            double barY = (EditBar.RenderTransform as TranslateTransform)?.Y ?? 0;
            double seekTop = 0, overlayTop = 0;
            try
            {
                seekTop = SeekBar.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
                overlayTop = ControlsOverlay.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            }
            catch { }
            App.Event("test.trimmotion.frame", $"{name}; t={t:0}; gap={t - last:0.0}; editVis={EditBar.Visibility}; editOp={EditBar.Opacity:0.00}; barY={barY:0.0}; seekY={seekY:0.0}; seekTop={seekTop:0.0}; seekH={SeekBar.ActualHeight:0}; blackTop={overlayTop + BackdropShift.Y:0.0}; overlayTop={overlayTop:0.0}; overlayH={ControlsOverlay.ActualHeight:0}; overlayOp={ControlsOverlay.Opacity:0.00}; video={VideoHost.ActualWidth:0}x{VideoHost.ActualHeight:0}; {SeekBar.Describe()}");
            last = t;
            if (t > ms) { CompositionTarget.Rendering -= tick; done.TrySetResult(); }
        };
        CompositionTarget.Rendering += tick;
        return done.Task;
    }
}
