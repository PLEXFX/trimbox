namespace ScreenboxTrim;

// Test only (SCREENBOXTRIM_TEST_TRIMTOOLS=1, 2026-12-09): after the first clip plays, opens Trim and checks I and O,
// zoom (in, slider level, fit) and the picture strip. Needs a throwaway clip of at least 40 s with regular
// keyframes. Logs test.trimtools.* and "test.trimtools passed" or "failed".
public sealed partial class MainWindow
{
    private bool _trimToolsTestDone;

    /// <summary>
    /// Test only (SCREENBOXTRIM_TEST_CARDOPEN=1): with Home showing a Recent card, clicks it (the clip grows out of the
    /// card), goes back to the bottom card, and opens the player again from there (it grows out of the bottom card).
    /// The log's motion.grow, motion.open_frames and open.first_picture lines tell how each went.
    /// </summary>
    private async void StartCardOpenTest()
    {
        if (Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_CARDOPEN") != "1") return;
        try
        {
            await Task.Delay(3000);
            var card = CollectCards(HomePage).OfType<Microsoft.UI.Xaml.Controls.Button>().FirstOrDefault();
            if (card == null) throw new InvalidOperationException("No card on Home.");
            App.Event("test.cardopen.click", "card found");
            new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(card).Invoke();
            await Task.Delay(1800);
            App.Event("test.cardopen.opened", $"shell={Shell.Visibility}; poster={Poster.Visibility}/{Poster.Opacity:0.0}; cover={PictureCover.Visibility}/{PictureCover.Opacity:0.0}; ring={OpeningRing.Visibility}/{OpeningRing.Opacity:0.0}; videoScale={_videoVisual?.Scale.X:0.00}; clip={_videoVisual?.Clip != null}");
            await CollapseToMiniAsync(true);
            await Task.Delay(900);
            ExpandToPlayer(true);
            await Task.Delay(900);
            App.Event("test.cardopen.expanded", $"mini={_mini}; videoScale={_videoVisual?.Scale.X:0.00}; clip={_videoVisual?.Clip != null}; video={VideoHost.ActualWidth:0}x{VideoHost.ActualHeight:0}");
            // Next clip inside the player: the cover dims the old picture, then the new one fades in
            OpenFile(_path, startMs: 5000);
            await Task.Delay(1200);
            App.Event("test.cardopen.reopen", $"cover={PictureCover.Visibility}; poster={Poster.Visibility}");
            App.Event("test.cardopen", "passed");
        }
        catch (Exception ex)
        {
            App.Log("card open test", ex);
            App.Event("test.cardopen", "failed: " + ex.Message);
        }
    }

    private async void RunTrimToolsTestOnce()
    {
        if (_trimToolsTestDone || Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_TRIMTOOLS") != "1") return;
        _trimToolsTestDone = true;
        try
        {
            await Task.Delay(1500);
            App.Event("test.trimtools.open", SeekBar.Describe());
            if (!await RequestEditAsync(animate: true)) throw new InvalidOperationException("Trim did not open.");
            for (int i = 0; i < 100 && !_keysReady; i++) await Task.Delay(100);
            if (!_keysReady) throw new InvalidOperationException("Cut points never arrived.");
            double length = _info.Duration;

            // I at 25% and O at 75%: one kept section in the middle, removed parts on both sides
            PauseHere();
            SeekToSeconds(length * 0.25); await Task.Delay(400);
            MarkAtPlayhead(start: true); await Task.Delay(300);
            SeekToSeconds(length * 0.75); await Task.Delay(400);
            MarkAtPlayhead(start: false); await Task.Delay(400);
            var pieces = _plan.Pieces;
            string shape = string.Join(" ", pieces.Select(p => $"{(p.Keep ? "keep" : "cut")}:{p.Start:0.0}-{p.End:0.0}"));
            App.Event("test.trimtools.marks", $"{shape}; selected={SeekBar.SelectedIndex}; {SeekBar.Describe()}");
            if (pieces.Count != 3 || pieces[0].Keep || !pieces[1].Keep || pieces[2].Keep || SeekBar.SelectedIndex != 1)
                throw new InvalidOperationException("I and O did not leave one kept section in the middle.");

            // Zoom in twice around the playhead, then check the view, the overview and the toolbar
            SeekBar.ZoomBy(1.6); SeekBar.ZoomBy(1.6);
            await Task.Delay(600);
            App.Event("test.trimtools.zoomed", $"{SeekBar.Describe()}; slider={ZoomSlider.Value:0.0}; text={ZoomText.Text}; fit={ZoomFitButton.Opacity}; out={ZoomOutButton.IsEnabled}");
            if (Math.Abs(SeekBar.Zoom - 2.56) > 0.05 || ZoomFitButton.Opacity < 1 || !ZoomOutButton.IsEnabled || ZoomSlider.Value <= 0)
                throw new InvalidOperationException("Zooming in did not reach 2.56x or the toolbar did not follow.");

            // The slider sets a level directly
            ZoomSlider.Value = 100;
            await Task.Delay(600);
            App.Event("test.trimtools.slider_max", $"{SeekBar.Describe()}; text={ZoomText.Text}; in={ZoomInButton.IsEnabled}");
            if (Math.Abs(SeekBar.Zoom - SeekBar.MaxZoom) > 0.05 * SeekBar.MaxZoom) throw new InvalidOperationException("The slider did not zoom all the way.");

            // A jump far away pages the zoomed view to keep the playhead in sight
            await Task.Delay(1600); // past the "Thomas just moved the view" pause
            SeekToSeconds(length * 0.1); await Task.Delay(700);
            App.Event("test.trimtools.follow", SeekBar.Describe());
            if (!SeekBar.Describe().Contains("head=shown")) throw new InvalidOperationException("The zoomed view did not follow the playhead.");

            SeekBar.ZoomToFit();
            await Task.Delay(600);
            App.Event("test.trimtools.fit", $"{SeekBar.Describe()}; text={ZoomText.Text}; fit={ZoomFitButton.Opacity}");
            if (Math.Abs(SeekBar.Zoom - 1) > 0.001) throw new InvalidOperationException("Fit did not show the whole video.");

            // Leave the editor without saving (no dialog in a test: undo everything first)
            while (_plan.CanUndo) _plan.Undo();
            await ExitEditAsync(animate: true);
            App.Event("test.trimtools", "passed");
        }
        catch (Exception ex)
        {
            App.Log("trim tools test", ex);
            App.Event("test.trimtools", "failed: " + ex.Message);
        }
    }
}
