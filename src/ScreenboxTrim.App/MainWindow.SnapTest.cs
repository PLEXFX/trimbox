using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;

namespace ScreenboxTrim;

// Test only: scripted checks of Trim snapping and the Compress panel inside the real window.
public sealed partial class MainWindow
{
    private bool _snapTestDone;
    private TaskCompletionSource _earlyGate;

    private async Task CheckEarlyEditAsync()
    {
        try
        {
            _earlyGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!await RequestEditAsync(true)) throw new InvalidOperationException("Trim did not open");
            await Task.Delay(500);
            if (_keysReady || !SplitButton.IsEnabled) throw new InvalidOperationException("Early split unavailable");
            DoSplitAt(19.8); DoSplitAt(39.8);
            SeekBar.SelectedIndex = 1;
            foreach (var line in SeekBar.RunSnapTest()) App.Event("test.early.drag", line);
            SeekBar.SelectedIndex = 1;
            DoToggleKeep();
            if (_plan.PieceCount != 3 || _plan.IsUnchanged || SaveCutButton.IsEnabled)
                throw new InvalidOperationException("Provisional edit or save guard failed");
            SeekBar.TestScrubStart(24);
            _earlyGate.TrySetResult();
            for (int i = 0; i < 100 && _keys == null; i++) await Task.Delay(50);
            if (_keys == null || _keysReady || SplitButton.IsEnabled) throw new InvalidOperationException("Scan during drag");
            SeekBar.TestScrubEnd();
            if (!_plan.Verified || !SplitButton.IsEnabled || !SaveCutButton.IsEnabled || _plan.PieceCount != 3)
                throw new InvalidOperationException("Release did not restore commands");
            App.Event("test.early.pass", string.Join(",", _plan.Cuts));
            _plan.Reset();
            await ExitEditAsync(true);
        }
        catch (Exception ex) { App.Event("test.early.fail", ex.ToString()); }
        finally { _earlyGate?.TrySetResult(); _earlyGate = null; }
    }

    private async Task CheckCompressMotionAsync()
    {
        try
        {
            await Task.Delay(500);
            OpenCompress();
            await Task.Delay(350);
            if (CompressFlyout.AreOpenCloseAnimationsEnabled != new Microsoft.UI.Xaml.Controls.MenuFlyout().AreOpenCloseAnimationsEnabled
                || CompressPanel.OpacityTransition != null || CompressPanel.TranslationTransition != null)
                throw new InvalidOperationException("Compress must use the menu's native popup animation.");
            double qualityHeight = CompressModeViewport.ActualHeight;
            string originalSize = CompressNow.Text;
            CompressModePicker.SelectedIndex = 1;
            await Task.Delay(110);
            double middleHeight = CompressModeViewport.ActualHeight;
            CompressModePicker.SelectedIndex = 0;
            await Task.Delay(35);
            CompressModePicker.SelectedIndex = 1;
            await Task.Delay(400);
            double socialHeight = CompressModeViewport.ActualHeight;
            if (!_compressOpen || string.IsNullOrWhiteSpace(originalSize) || CompressNow.Text != originalSize
                || !SocialMode || (string)CompressStart.Content != "Save copy" || socialHeight >= qualityHeight
                || _compressModeAnimating || CompressModeViewport.Clip != null)
                throw new InvalidOperationException("Compress mode switch did not settle.");
            CompressFlyout.Hide();
            await Task.Delay(200);

            if (_compressOpen || CompressButton.IsChecked == true)
                throw new InvalidOperationException("Compress did not reset after dismissal.");
            OpenCompress();
            await Task.Delay(250);
            CompressModePicker.SelectedIndex = 0;
            await Task.Delay(330);
            if (Math.Abs(CompressModeViewport.ActualHeight - qualityHeight) > 1 ||
                !CompressModeContent.IsHitTestVisible || !CompressStart.IsEnabled || CompressModeContent.Opacity != 1)
                throw new InvalidOperationException("Compress did not restore Quality on reopen.");
            CompressFlyout.Hide();
            await Task.Delay(250);

            ShowSaveCard(true);
            await Task.Delay(180);
            if (!_edges.Any(edge => edge.Element == SaveCard && edge.IsAllowed))
                throw new InvalidOperationException("The save progress panel has no edge light.");
            ShowSaveCard(false);
            await Task.Delay(180);

            var dialog = new Microsoft.UI.Xaml.Controls.ContentDialog {
                XamlRoot = Root.XamlRoot, Title = "Trimbox test", CloseButtonText = "Close"
            };
            bool dialogLit = false;
            dialog.Opened += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                dialogLit = _edges.Any(edge => edge.Element.Name == "BackgroundElement");
                App.Event("test.dialog.surface", $"lit={dialogLit}; children={VisualTreeHelper.GetChildrenCount(dialog)}; popups={string.Join(",", VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Select(p => p.Child?.GetType().Name))}; surface={FindDialogSurface(dialog)?.Name}");
                dialog.Hide();
            });
            await ShowLitDialogAsync(dialog);
            if (!dialogLit || _edges.Any(edge => edge.Element.Name == "BackgroundElement"))
                throw new InvalidOperationException("Dialog edge light did not attach and detach.");
            App.Event("test.compress_motion.pass", $"quality={qualityHeight:0.0}; mid={middleHeight:0.0}; social={socialHeight:0.0}; progressEdge=true; dialogEdge=true");
            CompressModePicker.SelectedIndex = 0;
        }
        catch (Exception ex) { App.Log("test.compress_motion.fail", ex); }
    }

    /// <summary>
    /// SCREENBOXTRIM_TEST_SNAP=1: after the first video plays, opens Trim, splits it, drags the end handle through the snap
    /// places (Timeline.RunSnapTest), toggles Snap, closes Trim, then opens the Compress panel and logs its size while the
    /// estimate arrives and while the slider moves. Everything is logged as test.snap.* events.
    /// </summary>
    private async void RunSnapTestOnce()
    {
        if (_snapTestDone) return;
        if (Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_EARLY") == "1" &&
            Environment.GetEnvironmentVariable("SCREENBOXTRIM_HOME") != null)
        {
            _snapTestDone = true;
            await CheckEarlyEditAsync();
            return;
        }
        if (Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_COMPRESS_MOTION") == "1")
        {
            _snapTestDone = true;
            await CheckCompressMotionAsync();
            return;
        }
        if (Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_SNAP") != "1") return;
        _snapTestDone = true;
        try
        {
            await Task.Delay(1500);
            EnterEdit(true);
            await Task.Delay(1500);
            DoSplitAt(20); DoSplitAt(40);
            // Park the playhead on a keyframe in the middle section and let the clock settle there
            PauseHere();
            SeekToSeconds(30);
            await Task.Delay(900);
            SeekBar.SelectedIndex = 1;
            foreach (var line in SeekBar.RunSnapTest()) App.Event("test.snap", line);
            await Task.Delay(500);
            App.Event("test.snap.state", $"pieces={_plan.PieceCount}; unchanged={_plan.IsUnchanged}; summary={EditSummary.Text}; removeLabelW={RemoveLabelHost.ActualWidth:0.0}");
            SetSnap(false);
            App.Event("test.snap.button", $"on={_settings.SnapOn}; checked={SnapButton.IsChecked}; seekbar={SeekBar.SnapEnabled}");
            SetSnap(true);
            App.Event("test.snap.button", $"on={_settings.SnapOn}; checked={SnapButton.IsChecked}; seekbar={SeekBar.SnapEnabled}");
            _plan.Reset();
            await Task.Delay(300);
            await ExitEditAsync(true);
            App.Event("test.snap.closed", $"editing={_editing}");

            // Compress panel: how tall it is while the numbers arrive, and how fast the slider answers
            PrefetchEstimate();
            await Task.Delay(200);
            OpenCompress();
            var panel = (FrameworkElement)CompressFlyout.Content;
            await Task.Delay(150);
            var presenter = VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot)
                .Select(popup => FindPresenter(popup.Child))
                .OfType<Microsoft.UI.Xaml.Controls.FlyoutPresenter>()
                .FirstOrDefault();
            // Spec v10: the same surface as the 3-dot menu (desktop acrylic backdrop behind the menu's own see-through brush)
            bool backdrop = CompressFlyout.SystemBackdrop is Microsoft.UI.Xaml.Media.DesktopAcrylicBackdrop;
            var menuBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["MenuFlyoutPresenterBackground"];
            bool sameBrush = presenter?.Background is Microsoft.UI.Xaml.Media.SolidColorBrush mine && menuBrush is Microsoft.UI.Xaml.Media.SolidColorBrush menu
                ? mine.Color == menu.Color : ReferenceEquals(presenter?.Background, menuBrush);
            bool contrastFallback = _accessibility.HighContrast &&
                presenter?.Background is Microsoft.UI.Xaml.Media.SolidColorBrush { Color.A: 255 };
            if (CompressButton.IsChecked != true || !((backdrop && sameBrush) || contrastFallback))
                throw new InvalidOperationException("Compress must use the menu's surface and a checked button.");
            App.Event("test.snap.material", $"backdrop={backdrop}; sameBrushAsMenu={sameBrush}; brush={presenter?.Background?.GetType().Name}; highContrast={_accessibility.HighContrast}; checked={CompressButton.IsChecked}");
            foreach (int wait in new[] { 100, 700, 1500, 3000 })
            {
                await Task.Delay(wait == 100 ? 100 : wait - (wait == 700 ? 100 : wait == 1500 ? 700 : 1500));
                App.Event("test.snap.compress", $"t={wait}ms; panel={panel.ActualWidth:0}x{panel.ActualHeight:0}; main={EstimateMain.Text}; saved={EstimateSaved.Text}; ring={EstimateRing.IsActive}; points={_sizeEstimator?.Points}; complete={_sizeEstimator?.Complete}");
            }
            foreach (int q in new[] { 10, 50, 90 })
            {
                QualitySlider.Value = q;
                App.Event("test.snap.slider", $"quality={q}; main={EstimateMain.Text}; saved={EstimateSaved.Text}");
            }
            CompressFlyout.Hide();
            await Task.Delay(300);
            if (CompressButton.IsChecked == true)
                throw new InvalidOperationException("The Compress button stayed checked after dismissal.");
            OpenCompress();
            await Task.Delay(60);
            App.Event("test.snap.reopen", $"main={EstimateMain.Text}; saved={EstimateSaved.Text}; panel={panel.ActualWidth:0}x{panel.ActualHeight:0}");
            CompressFlyout.Hide();
            App.Event("test.snap.done", "finished");
        }
        catch (Exception ex) { App.Log("snap test", ex); }
    }
}
