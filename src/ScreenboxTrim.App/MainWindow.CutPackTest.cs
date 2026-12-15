using Microsoft.UI.Xaml;

namespace ScreenboxTrim;

// Test only (SCREENBOXTRIM_TEST_CUTPACK=1, with SCREENBOXTRIM_OPEN=<throwaway clip>): Trim removes 20-40 s, then
// "Save cut and compress" opens the Compress panel from the Save button and saves. Logs test.cutpack.* lines: the
// panel's title, button and estimate for the kept part, the save's progress stages, the new file and its length.
public sealed partial class MainWindow
{
    private bool _cutPackTestDone;

    private async void RunCutPackTestOnce()
    {
        if (_cutPackTestDone || Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_CUTPACK") != "1") return;
        _cutPackTestDone = true;
        try
        {
            await Task.Delay(1500);
            EnterEdit(true);
            await Task.Delay(1500);
            DoSplitAt(20); DoSplitAt(40);
            SeekBar.SelectedIndex = 1;
            DoToggleKeep();
            await Task.Delay(300);
            App.Event("test.cutpack.plan", $"kept={_plan.KeptDuration:0.0}; saveEnabled={SaveCutButton.IsEnabled}; choiceEnabled={SaveChoiceButton.IsEnabled}");
            PrefetchEstimate();
            OpenCompress(SaveGroup);
            for (int i = 0; i < 40 && (_sizeEstimator == null || !_sizeEstimator.Complete); i++) await Task.Delay(250);
            App.Event("test.cutpack.panel", $"open={_compressOpen}; cut={_compressCut}; title={CompressTitle.Text}; button={CompressStart.Content}; enabled={CompressStart.IsEnabled}; main={EstimateMain.Text}; saved={EstimateSaved.Text}; sub={EstimateSub.Text}; bar={EstimateBar.ActualWidth * EstimateBar.Scale.X:0}/{EstimateBarTrack.ActualWidth:0}");
            var titles = new List<string>();
            void Watch(object s, object e) { if (titles.Count == 0 || titles[^1] != SaveTitle.Text) titles.Add(SaveTitle.Text); }
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += Watch;
            new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(CompressStart).Invoke();
            for (int i = 0; i < 240 && !_saving; i++) await Task.Delay(50);
            for (int i = 0; i < 1200 && _saving; i++) await Task.Delay(100);
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= Watch;
            await Task.Delay(1500);
            App.Event("test.cutpack.saved", $"titles={string.Join(" > ", titles)}; open={Path.GetFileName(_path)}; length={_info?.Duration:0.0}; codec={_info?.VideoCodec}; card={SaveCard.Visibility}; cardOpacity={SaveCard.Opacity}");
            App.Event("test.cutpack.done", "finished");
        }
        catch (Exception ex) { App.Log("cutpack test", ex); }
    }
}
