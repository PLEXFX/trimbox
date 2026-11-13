using System.Diagnostics;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using ScreenboxTrim.Engine;

namespace ScreenboxTrim;

// The cut editor, the compress panel and saving.
public sealed partial class MainWindow
{
    private bool _editing;
    private bool _saving;
    private bool _keysReady;
    private CutPlan _plan;
    private IReadOnlyList<double> _keys;
    private CancellationTokenSource _saveCts;
    private SwapResult _lastSwap;
    private long _resumeMs;
    private bool _closedForSwap;

    // for skipping removed pieces while previewing
    private int _prevIndex = -1;
    private bool _prevKept = true;
    private double _prevSec;

    private DispatcherQueueTimer _estimateTimer;
    private CancellationTokenSource _estimateCts;

    private void WireEditor()
    {
        EditToggle.Click += (_, _) => ToggleEdit();
        CloseEditButton.Click += (_, _) => ToggleEdit();
        SplitButton.Click += (_, _) => DoSplit();
        RemoveButton.Click += (_, _) => DoToggleKeep();
        JoinButton.Click += (_, _) => DoJoin();
        UndoButton.Click += (_, _) => _plan?.Undo();
        RedoButton.Click += (_, _) => _plan?.Redo();
        ResetButton.Click += (_, _) => _plan?.Reset();
        SaveCutButton.Click += async (_, _) => await StartSaveAsync(SaveKind.Cut);

        CompressFlyout.Opening += (_, _) => OnCompressOpening();
        CompressFlyout.Opened += (_, _) => _menusOpen++;
        CompressFlyout.Closed += (_, _) => { _menusOpen = Math.Max(0, _menusOpen - 1); _estimateCts?.Cancel(); RestartIdle(); };
        QualitySlider.ValueChanged += (_, _) => ScheduleEstimate();
        CompressCancel.Click += (_, _) => CompressFlyout.Hide();
        CompressStart.Click += async (_, _) =>
        {
            _settings.CompressQuality = (int)QualitySlider.Value;
            CompressFlyout.Hide();
            await StartSaveAsync(SaveKind.Compress);
        };

        SaveCancel.Click += (_, _) => { _saveCts?.Cancel(); SaveCancel.IsEnabled = false; };
        ToastAction.Click += async (_, _) => { var a = _toastAction; HideToast(); if (a != null) await a(); };
        ToastClose.Click += (_, _) => HideToast();

        _estimateTimer = DispatcherQueue.CreateTimer();
        _estimateTimer.Interval = TimeSpan.FromMilliseconds(350);
        _estimateTimer.IsRepeating = false;
        _estimateTimer.Tick += async (_, _) => await RunEstimateAsync();
    }

    private void UpdateCompactLabels()
    {
        bool wide = Root.ActualWidth >= 1000;
        var v = wide ? Visibility.Visible : Visibility.Collapsed;
        SplitLabel.Visibility = v;
        RemoveLabel.Visibility = v;
        JoinLabel.Visibility = v;
        EditToggleLabel.Visibility = v;
        VolumeSlider.Visibility = Root.ActualWidth >= 700 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- entering and leaving ----------

    private void ToggleEdit()
    {
        if (_saving || _path == null) return;
        if (_editing) _ = ExitEditAsync(); else EnterEdit();
    }

    private void EnterEdit()
    {
        if (_info == null || _info.Duration <= 0 || _tools == null)
        {
            EditToggle.IsChecked = false;
            ShowToast(_tools == null ? "ffmpeg is missing, so editing is not available." : "The video is still loading. Try again in a moment.");
            return;
        }
        var plan = new CutPlan(_info.Duration);
        _plan = plan;
        _keys = null;
        _keysReady = false;
        plan.Changed += OnPlanChanged;
        SeekBar.Length = _info.Duration;
        SeekBar.Plan = plan;
        SeekBar.IsEditing = true;
        EditBar.Visibility = Visibility.Visible;
        ControlsOverlay.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xE6, 0x1C, 0x1C, 0x1C));
        EditToggle.IsChecked = true;
        _editing = true;
        _prevIndex = -1;
        ShowControls();
        UpdateEditUi();
        _ = LoadKeyframesAsync(_path, plan);
    }

    private async Task LoadKeyframesAsync(string path, CutPlan plan)
    {
        try
        {
            var keys = await _tools.KeyframesAsync(path);
            if (_plan != plan) return;
            if (keys.Count == 0) throw new InvalidOperationException("No keyframes found.");
            _keys = keys;
            plan.SetKeyframes(keys);
            _keysReady = true;
        }
        catch (Exception ex)
        {
            App.Log("keyframes", ex);
            if (_plan == plan) ShowToast("Could not find the cut points in this video, so it cannot be cut.", seconds: 6);
        }
        UpdateEditUi();
    }

    private async Task ExitEditAsync()
    {
        if (_plan != null && !_plan.IsUnchanged)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                Title = "Discard your cuts?",
                Content = "You have cuts that are not saved.",
                PrimaryButtonText = "Discard",
                CloseButtonText = "Keep editing",
                DefaultButton = ContentDialogButton.Close,
                RequestedTheme = ElementTheme.Dark,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) { EditToggle.IsChecked = true; return; }
        }
        DiscardEditState();
    }

    private void DiscardEditState()
    {
        _editing = false;
        if (_plan != null) _plan.Changed -= OnPlanChanged;
        _plan = null;
        _keys = null;
        _keysReady = false;
        SeekBar.Plan = null;
        SeekBar.IsEditing = false;
        EditBar.Visibility = Visibility.Collapsed;
        ControlsOverlay.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0, 0, 0));
        EditToggle.IsChecked = false;
        CompressFlyout.Hide();
        RestartIdle();
    }

    // ---------- the toolbar ----------

    private void OnPlanChanged() => UpdateEditUi();

    private void UpdateEditUi()
    {
        var plan = _plan;
        if (plan == null) return;
        var pieces = plan.Pieces;
        int idx = Math.Min(plan.IndexAt(_currentSec), pieces.Count - 1);
        bool kept = pieces[idx].Keep;

        SplitButton.IsEnabled = _keysReady;
        RemoveLabel.Text = kept ? "Remove piece" : "Keep piece";
        RemoveIcon.Glyph = kept ? "" : "";
        RemoveButton.IsEnabled = _keysReady && (!kept || plan.KeptCount > 1);
        JoinButton.IsEnabled = plan.PieceCount > 1;
        UndoButton.IsEnabled = plan.CanUndo;
        RedoButton.IsEnabled = plan.CanRedo;
        ResetButton.IsEnabled = plan.PieceCount > 1 || !plan.IsUnchanged;
        SaveCutButton.IsEnabled = _keysReady && !plan.IsUnchanged;

        if (!_keysReady)
            EditSummary.Text = "Finding cut points...";
        else if (plan.PieceCount == 1 && plan.IsUnchanged)
            EditSummary.Text = "Move to where you want a cut, then press S or Split.";
        else
            EditSummary.Text = $"Keeping {MediaFolder.FormatTime(plan.KeptDuration)} of {MediaFolder.FormatTime(plan.Duration)}"
                + $"  ·  {plan.PieceCount} pieces";
    }

    private void DoSplit()
    {
        if (_plan == null || !_keysReady) return;
        var t = _plan.Split(_currentSec);
        if (t == null)
        {
            ShowToast("Cannot split here. Move away from the start, the end and the existing cuts.");
            return;
        }
        SeekToSeconds(t.Value);
        ShowOsd("Cut at " + MediaFolder.FormatTime(t.Value));
    }

    private void DoToggleKeep()
    {
        if (_plan == null || !_keysReady) return;
        int idx = _plan.IndexAt(_currentSec);
        var p = _plan.Pieces[idx];
        if (p.Keep && _plan.KeptCount <= 1) { ShowToast("Keep at least one piece."); return; }
        _plan.ToggleKeep(idx);
        ShowOsd(p.Keep ? "Removed" : "Kept");
    }

    private void DoJoin()
    {
        if (_plan == null || _plan.PieceCount < 2) return;
        int idx = _plan.IndexAt(_currentSec);
        if (idx < _plan.Cuts.Count) _plan.MergeWithNext(idx); else _plan.MergeWithNext(idx - 1);
    }

    private bool HandleEditKey(VirtualKey key, bool ctrl, bool shift)
    {
        // Outside the editor, Ctrl+Z takes back the last save
        if (!_editing && key == VirtualKey.Z && ctrl && !shift && _lastSwap != null) { _ = UndoSaveAsync(); return true; }
        if (!_editing || _plan == null) return false;
        switch (key)
        {
            case VirtualKey.S when !ctrl && !shift: DoSplit(); return true;
            case VirtualKey.S when ctrl: _ = StartSaveAsync(SaveKind.Cut); return true;
            case VirtualKey.Delete:
            case VirtualKey.X when !ctrl: DoToggleKeep(); return true;
            case VirtualKey.Z when ctrl && !shift: _plan.Undo(); return true;
            case VirtualKey.Z when ctrl && shift:
            case VirtualKey.Y when ctrl: _plan.Redo(); return true;
            case (VirtualKey)219: SeekToSeconds(_plan.PreviousKeyframe(_currentSec)); return true; // [
            case (VirtualKey)221: SeekToSeconds(_plan.NextKeyframe(_currentSec)); return true;     // ]
        }
        return false;
    }

    /// <summary>Runs on every tick in edit mode: keeps the toolbar current and skips removed pieces while playing.</summary>
    private void OnEditTick()
    {
        var plan = _plan;
        if (plan == null || _mp == null) return;
        int idx = plan.IndexAt(_currentSec);
        if (idx != _prevIndex)
        {
            var pieces = plan.Pieces;
            idx = Math.Min(idx, pieces.Count - 1);
            bool kept = pieces[idx].Keep;

            bool crossedForward = _prevIndex >= 0 && idx > _prevIndex && _currentSec >= _prevSec && _currentSec - _prevSec < 1.0;
            bool userJustSeeked = (DateTime.UtcNow - _lastUserSeek).TotalMilliseconds < 700;
            if (_mp.IsPlaying && !kept && _prevKept && crossedForward && !userJustSeeked)
            {
                int next = -1;
                for (int j = idx + 1; j < pieces.Count; j++) if (pieces[j].Keep) { next = j; break; }
                if (next >= 0) SeekToSeconds(pieces[next].Start, userInitiated: false);
                else { _mp.SetPause(true); ShowOsd("End of the kept footage"); }
            }
            _prevIndex = idx;
            _prevKept = kept;
            UpdateEditUi();
        }
        _prevSec = _currentSec;
    }

    // ---------- compress panel ----------

    private void OpenCompress()
    {
        if (_path == null || _saving) return;
        if (!_editing) EnterEdit();
        if (!_editing) return;
        CompressFlyout.ShowAt(CompressButton);
    }

    private void OnCompressOpening()
    {
        QualitySlider.Value = Math.Clamp(_settings.CompressQuality, 1, 100);
        CompressNote.Text = _plan != null && !_plan.IsUnchanged
            ? "Your unsaved cuts are not included. Save the cut first, then compress. Replaces the original; the old file goes to the Recycle Bin."
            : "Replaces the original. The old file goes to the Recycle Bin.";
        ScheduleEstimate();
    }

    private void ScheduleEstimate()
    {
        EstimateMain.Text = "Working out the size...";
        EstimateSub.Text = "";
        _estimateCts?.Cancel();
        _estimateTimer.Stop();
        _estimateTimer.Start();
    }

    private async Task RunEstimateAsync()
    {
        if (_path == null || _info == null || _tools == null) return;
        _estimateCts?.Cancel();
        var cts = _estimateCts = new CancellationTokenSource();
        int quality = (int)QualitySlider.Value;
        string path = _path;
        try
        {
            long bytes = await _tools.EstimateCompressedSizeAsync(path, _info, quality, _hardware, _info.Duration, cts.Token);
            if (cts.IsCancellationRequested) return;
            long source = new FileInfo(path).Length;
            double saved = 1 - bytes / (double)source;
            EstimateMain.Text = "About " + MediaFolder.FormatSize(bytes);
            string how = _hardware ? "HEVC, using your graphics card" : "HEVC, using the processor (slower)";
            EstimateSub.Text = (saved > 0.01
                ? $"From {MediaFolder.FormatSize(source)}, about {saved:P0} smaller. "
                : $"From {MediaFolder.FormatSize(source)}. This setting would not make the file smaller. ") + how + ".";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Log("estimate", ex);
            if (!cts.IsCancellationRequested) { EstimateMain.Text = "Could not work out the size"; EstimateSub.Text = ""; }
        }
    }

    // ---------- saving ----------

    private async Task StartSaveAsync(SaveKind kind)
    {
        if (_saving || _path == null || _tools == null || _info == null || _mp == null) return;
        if (kind == SaveKind.Cut && (_plan == null || _plan.IsUnchanged || !_keysReady)) return;

        var request = new SaveRequest(_path, kind,
            kind == SaveKind.Cut ? _plan.KeptRanges() : null, _settings.CompressQuality, _hardware);
        var keys = _keys;
        string original = _path;
        // Reopen where you were, unless you were in the last couple of seconds
        _resumeMs = _currentSec > _info.Duration - 2 ? 0 : (long)(_currentSec * 1000);
        _closedForSwap = false;

        _saving = true;
        _mp.SetPause(true);
        HideToast();
        SaveTitle.Text = kind == SaveKind.Cut ? "Cutting video" : "Compressing video";
        SaveBar.IsIndeterminate = false;
        SaveBar.Value = 0;
        SaveDetail.Text = "Starting...";
        SaveCancel.IsEnabled = true;
        SaveCard.Visibility = Visibility.Visible;
        ControlsOverlay.IsHitTestVisible = false;
        ControlsOverlay.Opacity = 0.5;
        _saveCts = new CancellationTokenSource();
        var watch = Stopwatch.StartNew();

        var progress = new Progress<SaveProgress>(p =>
        {
            switch (p.Stage)
            {
                case SaveStage.Working:
                    SaveBar.IsIndeterminate = false;
                    SaveBar.Value = p.Fraction;
                    string eta = "";
                    if (p.Fraction > 0.04 && watch.Elapsed.TotalSeconds > 2)
                    {
                        double left = watch.Elapsed.TotalSeconds / p.Fraction * (1 - p.Fraction);
                        eta = left < 90 ? $"  ·  about {Math.Max(1, (int)Math.Round(left))} s left" : $"  ·  about {(int)Math.Round(left / 60)} min left";
                    }
                    SaveDetail.Text = $"{(int)(p.Fraction * 100)}%{eta}";
                    break;
                case SaveStage.Checking:
                    SaveBar.IsIndeterminate = true;
                    SaveDetail.Text = "Checking the new file...";
                    SaveCancel.IsEnabled = true;
                    break;
                case SaveStage.Replacing:
                    SaveBar.IsIndeterminate = true;
                    SaveDetail.Text = "Replacing the original...";
                    SaveCancel.IsEnabled = false;
                    break;
            }
        });

        try
        {
            var swap = await new Saver(_tools).RunAsync(request, keys, progress, _saveCts.Token, beforeReplace: async () =>
            {
                await Task.Run(() => _mp.Stop());
                _closedForSwap = true;
            });
            _lastSwap = swap;
            FinishSave();
            DiscardEditState();
            OpenFile(swap.NewPath, kind == SaveKind.Compress ? _resumeMs : 0);
            ShowToast($"Saved. {MediaFolder.FormatSize(swap.OldSize)} to {MediaFolder.FormatSize(swap.NewSize)}",
                "Undo", UndoSaveAsync, seconds: 12);
        }
        catch (OperationCanceledException)
        {
            FinishSave();
            if (_closedForSwap) OpenFile(original, _resumeMs);
            ShowToast("Cancelled. Your original was not changed.");
        }
        catch (Exception ex)
        {
            App.Log("save", ex);
            FinishSave();
            if (_closedForSwap) OpenFile(original, _resumeMs);
            ShowToast(ex.Message, seconds: 8);
        }
    }

    private void FinishSave()
    {
        _saving = false;
        SaveCard.Visibility = Visibility.Collapsed;
        ControlsOverlay.IsHitTestVisible = true;
        ControlsOverlay.Opacity = 1;
        _saveCts?.Dispose();
        _saveCts = null;
        RestartIdle();
    }

    private async Task UndoSaveAsync()
    {
        var swap = _lastSwap;
        if (swap == null || _mp == null) return;
        try
        {
            await Task.Run(() => _mp.Stop());
            await Task.Run(() => FileSwap.Undo(swap));
            _lastSwap = null;
            OpenFile(swap.OriginalPath, _resumeMs);
            ShowToast("Restored the original.");
        }
        catch (Exception ex)
        {
            App.Log("undo", ex);
            ShowToast("Could not restore the original: " + ex.Message + " It is in the Recycle Bin.", seconds: 10);
        }
    }
}
