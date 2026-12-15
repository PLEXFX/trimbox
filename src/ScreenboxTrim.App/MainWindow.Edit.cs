using System.Diagnostics;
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
    private bool _exitingEdit, _compressOpen;
    /// <summary>The Compress panel is for the cut (Trim has changes): it saves the kept parts compressed, in one step.</summary>
    private bool _compressCut;
    /// <summary>When the panel last closed. A click on the Compress button that closed it must not open it again.</summary>
    private long _compressClosedAt;
    private CutPlan _plan;
    private IReadOnlyList<double> _keys;
    private CancellationTokenSource _saveCts;
    private SwapResult _lastSwap;
    private long _resumeMs;
    private bool _closedForSwap;

    // The compress estimate: real encodes of a few samples at three quality levels, kept for the open video
    private SizeEstimator _sizeEstimator;
    private bool _suppressQuality;
    private int _summaryKind = -1;

    private void WireEditor()
    {
        EditToggle.Click += (_, _) => ToggleEdit(true);
        CloseEditButton.Click += (_, _) => GoBack();
        EditMoreButton.Click += (_, _) => ShowEditMoreMenu();
        SeekBar.RenderTransform = new Microsoft.UI.Xaml.Media.TranslateTransform();
        SeekBar.SelectionChanged += UpdateEditUi;
        SnapButton.IsChecked = _settings.SnapOn;
        SeekBar.SnapEnabled = _settings.SnapOn;
        SnapButton.Click += (_, _) => SetSnap(SnapButton.IsChecked == true);
        SplitButton.Click += (_, _) => DoSplit();
        WireTrimTools();
        RemoveButton.Click += (_, _) => DoToggleKeep();
        JoinButton.Click += (_, _) => DoJoin();
        UndoButton.Click += (_, _) => { App.Event("edit.undo", "Toolbar"); _plan?.Undo(); };
        RedoButton.Click += (_, _) => { App.Event("edit.redo", "Toolbar"); _plan?.Redo(); };
        ResetButton.Click += (_, _) => _plan?.Reset();
        SaveCutButton.Click += async (_, _) => await StartSaveAsync(SaveKind.Cut);
        SaveCutItem.Click += async (_, _) => await StartSaveAsync(SaveKind.Cut);
        // The panel opens by the Save button it came from, already set for the cut
        SaveCompressItem.Click += (_, _) => OpenCompress(SaveGroup);
        LightPopup(SaveChoiceMenu);
        SaveChoiceMenu.Opened += (_, _) => _menusOpen++;
        SaveChoiceMenu.Closed += (_, _) => { _menusOpen = Math.Max(0, _menusOpen - 1); RestartIdle(); };

        CompressButton.Click += (_, _) =>
        {
            // Clicking the button while the panel is open: the panel's light dismiss has already closed it on the
            // press, so this click must not open it again (that was a close-and-reopen flash)
            bool justClosed = Stopwatch.GetElapsedTime(_compressClosedAt).TotalMilliseconds < 350;
            if (_compressOpen) CompressFlyout.Hide();
            else if (!justClosed) OpenCompress();
            CompressButton.IsChecked = _compressOpen;
        };
        CompressFlyout.Opening += (_, _) => OnCompressOpening();
        void RevealPanel()
        {
            CompressPanel.Opacity = 1;
            CompressPanel.Translation = System.Numerics.Vector3.Zero;
        }
        CompressPanel.Loaded += (_, _) => RevealPanel();
        CompressFlyout.Opened += (_, _) => { _menusOpen++; RevealPanel(); };
        CompressFlyout.Closing += (_, _) =>
        {
            if (!Animate || _accessibility.HighContrast) return;
            // The presenter owns light dismiss, focus and the acrylic surface. Let its
            // native close run immediately while the contents settle toward the button.
            CompressPanel.Translation = new System.Numerics.Vector3(0, 5, 0);
            CompressPanel.Opacity = 0;
        };
        CompressFlyout.Closed += (_, _) =>
        {
            _compressOpen = false;
            CompressPanel.OpacityTransition = null;
            CompressPanel.TranslationTransition = null;
            CompressPanel.Opacity = 1;
            CompressPanel.Translation = System.Numerics.Vector3.Zero;
            ResetCompressModeMotion();
            _compressClosedAt = Stopwatch.GetTimestamp();
            CompressButton.IsChecked = false;
            _menusOpen = Math.Max(0, _menusOpen - 1);
            RestartIdle();
        };
        // Every slider position is answered from the measured curve at once, so there is nothing to wait for
        QualitySlider.ValueChanged += (_, _) => { if (!_suppressQuality) ShowEstimate(); };
        CompressButton.PointerEntered += (_, _) => PrefetchEstimate();
        CompressCancel.Click += (_, _) => CompressFlyout.Hide();
        CompressModePicker.SelectionChanged += (_, _) =>
        {
            if (!_compressOpen) return;
            SwitchCompressMode();
            if (!SocialMode) _ = StartEstimateAsync();
        };
        CompressStart.Click += async (_, _) =>
        {
            bool social = SocialMode;
            if (!social) _settings.CompressQuality = (int)QualitySlider.Value;
            var kind = _compressCut ? SaveKind.CutAndCompress : SaveKind.Compress;
            CompressFlyout.Hide();
            await StartSaveAsync(kind, social);
        };

        SaveCancel.Click += (_, _) => { _saveCts?.Cancel(); SaveCancel.IsEnabled = false; };
        ToastAction.Click += async (_, _) => { var a = _toastAction; HideToast(); if (a != null) await a(); };
        ToastClose.Click += (_, _) => HideToast();
    }

    /// <summary>Snap on or off for Trim: the button, the N key and the saved setting.</summary>
    private void SetSnap(bool on)
    {
        _settings.SnapOn = on;
        SnapButton.IsChecked = on;
        SeekBar.SnapEnabled = on;
        ToolTipService.SetToolTip(SnapButton, on ? "Snapping is on (N)" : "Snapping is off (N)");
        SaveSettingsSoon();
        ShowOsd(on ? "Snap on" : "Snap off");
    }

    private void UpdateCompactLabels()
    {
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
        {
            double scale = Root.XamlRoot?.RasterizationScale ?? 1;
            int minWidth = (int)Math.Ceiling(640 * scale), minHeight = (int)Math.Ceiling(400 * scale);
            if (presenter.PreferredMinimumWidth != minWidth) presenter.PreferredMinimumWidth = minWidth;
            if (presenter.PreferredMinimumHeight != minHeight) presenter.PreferredMinimumHeight = minHeight;
        }
        // Only the window width changes these. Opening or closing Trim never adds or removes anything on the
        // bottom row, so its buttons and time stay exactly where they are (previous and next are only disabled).
        bool wide = Root.ActualWidth >= 1000;
        var v = wide ? Visibility.Visible : Visibility.Collapsed;
        SplitLabel.Visibility = RemoveLabelHost.Visibility = SnapLabel.Visibility = v;
        ZoomSlider.Visibility = Root.ActualWidth >= 900 ? Visibility.Visible : Visibility.Collapsed;
        ZoomText.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        RedoButton.Visibility = Root.ActualWidth >= 800 ? Visibility.Visible : Visibility.Collapsed;
        EditSummary.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        VolumeSlider.Visibility = Root.ActualWidth >= 800 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- entering and leaving ----------

    private async void ToggleEdit(bool animate = false)
    {
        if (_saving || _path == null || _exitingEdit || _isAudio) return;
        if (_editing) await ExitEditAsync(true); else await RequestEditAsync(animate);
    }

    private async Task<bool> RequestEditAsync(bool animate = false)
    {
        int generation = _openGeneration;
        if (_info == null && _tools != null)
        {
            App.Event("edit.wait_for_probe", $"generation={generation}");
            ShowOsd("Preparing Trim…");
            await EnsureClipProbeAsync();
        }
        if (_closing || _saving || generation != _openGeneration || _path == null) return false;
        if (!_editing) EnterEdit(animate);
        return _editing;
    }

    private void EnterEdit(bool animate = false)
    {
        if (_info == null || _info.Duration <= 0 || _tools == null)
        {
            EditToggle.IsChecked = false;
            ShowToast(_tools == null ? "ffmpeg is missing, so editing is not available." : "The video is still loading. Try again in a moment.");
            return;
        }
        App.Event("edit.enter", $"seconds={_currentSec:0.000}; duration={_info.Duration:0.000}");
        double trackBefore = animate ? TrackLineY() : 0;
        double overlayBefore = animate ? ControlsOverlay.ActualHeight : 0;
        _summaryKind = -1;
        var plan = new CutPlan(_info.Duration);
        _plan = plan;
        _keys = null;
        _keysReady = false;
        plan.Changed += OnPlanChanged;
        SeekBar.Length = _info.Duration;
        SeekBar.Plan = plan;
        SeekBar.IsEditing = true;
        EditBar.IsHitTestVisible = true;
        EditBar.Opacity = 1;
        EditBar.Visibility = Visibility.Visible;
        EditToggle.IsChecked = true;
        _editing = true;
        SeekBar.SelectedIndex = plan.IndexAt(_currentSec);
        RefreshNeighbourButtons();
        ShowControls();
        // Cut points were found in the background when the video opened, so they are normally ready right now
        _ = LoadKeyframesAsync(_path, plan);
        UpdateEditUi();
        _editEntrance = animate ? PlayEditEnter(trackBefore, overlayBefore) : Task.CompletedTask;
    }

    // ---------- cut points, found in the background when a video opens ----------

    private Task<IReadOnlyList<double>> _keyTask;
    private string _keyTaskPath;
    private CancellationTokenSource _keyPreloadCts;
    private TaskCompletionSource _keyPreloadNow;

    /// <summary>The open video's keyframes once found (used for Trim and for smooth scrubbing), otherwise null.</summary>
    private IReadOnlyList<double> FileKeyframes =>
        _keyTask is { IsCompletedSuccessfully: true } && string.Equals(_keyTaskPath, _path, StringComparison.OrdinalIgnoreCase) ? _keyTask.Result : null;

    /// <summary>Starts finding the keyframes shortly after a video opens (packets only, no decoding), so Trim opens ready.</summary>
    private void PreloadKeyframes(string path, int delayMs = 600)
    {
        if (_tools == null || MediaFolder.IsAudio(path)) return;
        if (_keyTask != null && string.Equals(_keyTaskPath, path, StringComparison.OrdinalIgnoreCase) && !_keyTask.IsFaulted && !_keyTask.IsCanceled)
        {
            // Trim needs the same scan now. Wake its delay without restarting a probe already in flight.
            if (delayMs == 0) _keyPreloadNow.TrySetResult();
            return;
        }
        _keyPreloadCts?.Cancel();
        var cts = _keyPreloadCts = new CancellationTokenSource();
        var startNow = _keyPreloadNow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tools = _tools;
        _keyTaskPath = path;
        _keyTask = Task.Run(async () =>
        {
            var watch = Stopwatch.StartNew();
            if (delayMs > 0) await Task.WhenAny(Task.Delay(delayMs, cts.Token), startNow.Task);
            cts.Token.ThrowIfCancellationRequested();
            var keys = await tools.KeyframesAsync(path, cts.Token);
            App.Event("keyframes.complete", $"elapsedMs={watch.ElapsedMilliseconds}; count={keys.Count}");
            return keys;
        }, cts.Token);
    }

    /// <summary>Where the bar's track line is on screen; the animation starts the editing strip from here.</summary>
    private double TrackLineY()
    {
        try
        {
            double top = SeekBar.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            // The bar says where its own track line is, for the thin bar and for the editing strip
            return top + SeekBar.TrackCenter;
        }
        catch { return 0; }
    }

    private Task _editEntrance = Task.CompletedTask;

    // Keep the strip and backdrop together, with the tools following once there is room.
    private Task PlayEditEnter(double trackBefore, double overlayBefore)
    {
        var seekShift = (Microsoft.UI.Xaml.Media.TranslateTransform)SeekBar.RenderTransform;
        if (!_uiSettings.AnimationsEnabled)
        {
            return Motion.Run(null, new Motion.Tween(EditBar, "Opacity", 0, 1, Motion.EnterMs));
        }
        // Measure the new layout now, then hold everything at its start pose from this very frame:
        // the strip sits where the thin bar was, flat, and the tools are invisible. No frame shows the end pose early.
        ControlsOverlay.UpdateLayout();
        double delta = trackBefore > 0 ? Math.Clamp(trackBefore - TrackLineY(), 0, 200) : 0;
        double grow = overlayBefore > 0 ? Math.Clamp(ControlsOverlay.ActualHeight - overlayBefore, 0, 300) : delta;
        var toolShift = EditBarShift();
        var tweens = new List<Motion.Tween>
        {
            new(seekShift, "Y", delta, 0, Motion.TrimEnterMs, Motion.Curve.Travel),
            new(BackdropShift, "Y", grow, 0, Motion.TrimEnterMs, Motion.Curve.Travel),
            new(EditBar, "Opacity", 0, 1, Motion.TrimEnterMs - 65, Motion.Curve.Travel, 65),
            new(toolShift, "Y", 8, 0, Motion.TrimEnterMs - 65, Motion.Curve.Travel, 65),
        };
        tweens.AddRange(SeekBar.ExpandTweens(Motion.TrimEnterMs, Motion.Curve.Travel));
        // The thin bar fades out over the first part while the strip fades in on the same line
        SeekBar.HoldNormalBar(1);
        tweens.AddRange(SeekBar.NormalBarTweens(1, 0, Motion.TrimEnterMs));
        return Motion.Run(SeekBar.ReleaseNormalBar, tweens.ToArray());
    }


    private Microsoft.UI.Xaml.Media.TranslateTransform BackdropShift => (Microsoft.UI.Xaml.Media.TranslateTransform)ControlsBackdrop.RenderTransform;

    private Microsoft.UI.Xaml.Media.TranslateTransform EditBarShift()
    {
        if (EditBar.RenderTransform is not Microsoft.UI.Xaml.Media.TranslateTransform t) EditBar.RenderTransform = t = new Microsoft.UI.Xaml.Media.TranslateTransform();
        return t;
    }

    /// <summary>
    /// The reverse of opening: the tools fade and sink first while the strip flattens and moves down to where
    /// the thin play bar will be, and the black comes down with it to the closed panel's height, so the last frame of the
    /// motion is exactly the closed layout. <paramref name="finish"/> closes the editor in that same frame. Reduced
    /// motion: the tools fade only.
    /// </summary>
    private Task PlayEditExitAsync(Action finish)
    {
        EditBar.IsHitTestVisible = false;
        if (!_uiSettings.AnimationsEnabled)
            return Motion.PlayThen(finish, Motion.Anim(EditBar, "Opacity", 1, 0, Motion.ExitMs));
        var seekShift = (Microsoft.UI.Xaml.Media.TranslateTransform)SeekBar.RenderTransform;
        // Use current geometry even after a resize or a keyboard entry.
        double shrink = EditBar.ActualHeight + SeekBar.Height - SeekBar.PlaybackHeight;
        double drop = shrink - (SeekBar.TrackCenter - SeekBar.PlaybackCenter);
        var anims = new List<Microsoft.UI.Xaml.Media.Animation.Timeline>
        {
            Motion.Travel(EditBar, "Opacity", 1, 0, 100),
            Motion.Travel(EditBarShift(), "Y", 0, 8, 100),
            Motion.Travel(seekShift, "Y", 0, drop, Motion.TrimExitMs),
            Motion.Travel(BackdropShift, "Y", 0, shrink, Motion.TrimExitMs),
        };
        anims.AddRange(SeekBar.CollapseAnimations(Motion.TrimExitMs));
        SeekBar.HoldNormalBar(0);
        anims.AddRange(SeekBar.NormalBarAnimations(0, 1, Motion.TrimExitMs));
        return Motion.PlayThen(() => { finish(); SeekBar.ReleaseNormalBar(); }, anims.ToArray());
    }

    private async Task LoadKeyframesAsync(string path, CutPlan plan)
    {
        try
        {
            PreloadKeyframes(path, delayMs: 0);
            bool ready = _keyTask.IsCompletedSuccessfully;
            App.Event("keyframes.editor", "readyOnOpen=" + ready);
            var keys = await _keyTask;
            if (_plan != plan) return;
            if (keys.Count == 0) throw new InvalidOperationException("No keyframes found.");
            _keys = keys;
            _keysReady = true;
            plan.SetKeyframes(keys);
            if (_splitWhenReady >= 0) { double at = _splitWhenReady; _splitWhenReady = -1; UpdateEditUi(); DoSplitAt(at); }
            RunWaitingMark();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Log("keyframes", ex);
            if (_plan == plan) ShowToast("Could not find the cut points in this video, so it cannot be cut.", seconds: 6);
        }
        UpdateEditUi();
    }

    private async Task ExitEditAsync(bool animate = false)
    {
        if (_exitingEdit) return;
        _exitingEdit = true;
        try
        {
            // Let a fast second click finish the entrance before checking for unsaved changes.
            if (animate && !_editEntrance.IsCompleted)
            {
                var openingPlan = _plan;
                await _editEntrance;
                if (openingPlan == null || openingPlan != _plan) return;
            }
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
                if (await ShowLitDialogAsync(dialog) != ContentDialogResult.Primary) { EditToggle.IsChecked = true; return; }
            }
            if (animate) await PlayEditExitAsync(DiscardEditState);
            else DiscardEditState();
        }
        finally { _exitingEdit = false; }
    }

    private void DiscardEditState()
    {
        App.Event("edit.close", "Discard editor state");
        _splitWhenReady = -1;
        _markWhenReady = -1;
        _editing = false;
        if (_plan != null) _plan.Changed -= OnPlanChanged;
        _plan = null;
        _keys = null;
        _keysReady = false;
        SeekBar.Plan = null;
        SeekBar.IsEditing = false;
        EditBar.Visibility = Visibility.Collapsed;
        EditBar.Opacity = 1;
        EditToggle.IsChecked = false;
        RefreshNeighbourButtons();
        RestartIdle();
    }

    // ---------- the toolbar ----------

    private void OnPlanChanged() => UpdateEditUi();

    private void UpdateEditUi()
    {
        var plan = _plan;
        if (plan == null) return;
        var pieces = plan.Pieces;
        int idx = Math.Min(SeekBar.SelectedIndex, pieces.Count - 1);
        bool kept = pieces[idx].Keep;
        App.Context($"editing; seconds={_currentSec:0.000}; section={idx}; pieces={pieces.Count}; start={pieces[idx].Start:0.000}; end={pieces[idx].End:0.000}; dragging={SeekBar.IsDragging}");

        SplitButton.IsEnabled = _keysReady && !SeekBar.IsDragging;
        RemoveLabel.Text = kept ? "Remove" : "Keep";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(RemoveButton, kept ? "Remove selected section" : "Keep selected section");
        ToolTipService.SetToolTip(RemoveButton, kept ? "Remove selected section (Delete)" : "Keep selected section (Delete)");
        RemoveIcon.Glyph = kept ? "" : "";
        RemoveButton.IsEnabled = _keysReady && (!kept || plan.KeptCount > 1);
        JoinButton.IsEnabled = plan.PieceCount > 1;
        UndoButton.IsEnabled = plan.CanUndo;
        RedoButton.IsEnabled = plan.CanRedo;
        ResetButton.IsEnabled = plan.PieceCount > 1 || !plan.IsUnchanged;
        SaveCutButton.IsEnabled = SaveChoiceButton.IsEnabled = _keysReady && !plan.IsUnchanged;

        // No "loading" message: in the rare case the cut points are not ready yet, the tools simply wait a moment
        if (!_keysReady)
            SetSummary(0, "");
        else if (plan.PieceCount == 1)
            SetSummary(0, "");
        else
            SetSummary(2, $"Section {idx + 1} of {plan.PieceCount}   ·   Keeping {MediaFolder.FormatTime(plan.KeptDuration)} of {MediaFolder.FormatTime(plan.Duration)}");
        ToolTipService.SetToolTip(SeekBar, _keysReady
            ? $"Section {idx + 1}: {MediaFolder.FormatTime(pieces[idx].Start)} to {MediaFolder.FormatTime(pieces[idx].End)}. Drag the handles or split at the playhead."
            : "Drag across the bar to pick a spot, or press C to cut at the playhead.");
    }

    /// <summary>
    /// The line in the tool row. Its left edge never moves. A different kind of message (none, the hint, the section
    /// count) eases in; the numbers changing inside one kind do not flicker.
    /// </summary>
    private void SetSummary(int kind, string text)
    {
        if (EditSummary.Text != text) EditSummary.Text = text;
        if (kind == _summaryKind) return;
        bool first = _summaryKind == -1;
        _summaryKind = kind;
        EditSummary.OpacityTransition = null;
        EditSummary.Opacity = 1;
        if (first || kind == 0 || !_uiSettings.AnimationsEnabled) return;
        EditSummary.Opacity = 0;
        DispatcherQueue.TryEnqueue(() =>
        {
            EditSummary.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) };
            EditSummary.Opacity = 1;
        });
    }

    private double _splitWhenReady = -1;

    /// <summary>C: cut at the playhead. Opens the editor first if needed; if the cut points are still loading, the cut happens as soon as they are ready.</summary>
    private async void CutAtPlayhead()
    {
        if (_path == null || _saving || _isAudio) return;
        double seconds = _currentSec;
        if (!_editing && !await RequestEditAsync()) return;
        if (!_keysReady) { _splitWhenReady = seconds; return; }
        DoSplitAt(seconds);
    }

    private void DoSplit() => DoSplitAt(_currentSec);

    private void DoSplitAt(double seconds)
    {
        if (_plan == null || !_keysReady || SeekBar.IsDragging) return;
        App.Event("edit.split", "seconds=" + seconds.ToString("0.000"));
        var t = _plan.Split(seconds);
        if (t == null)
        {
            ShowToast("Cannot split here. Move away from the start, the end and the existing cuts.");
            return;
        }
        SeekBar.SelectedIndex = _plan.IndexAt(t.Value);
        SeekToSeconds(t.Value);
        ShowOsd("Cut at " + MediaFolder.FormatTime(t.Value));
    }

    private void DoToggleKeep()
    {
        if (_plan == null || !_keysReady || SeekBar.IsDragging) return;
        int idx = SeekBar.SelectedIndex;
        var p = _plan.Pieces[idx];
        if (p.Keep && _plan.KeptCount <= 1) { ShowToast("Keep at least one piece."); return; }
        App.Event("edit.keep", $"section={idx}; keep={!p.Keep}");
        _plan.ToggleKeep(idx);
        ShowOsd(p.Keep ? "Removed" : "Kept");
    }

    private void DoJoin()
    {
        if (_plan == null || _plan.PieceCount < 2 || SeekBar.IsDragging) return;
        int idx = SeekBar.SelectedIndex;
        App.Event("edit.join", "section=" + idx);
        if (idx < _plan.Cuts.Count) _plan.MergeWithNext(idx); else _plan.MergeWithNext(idx - 1);
    }

    private bool HandleEditKey(VirtualKey key, bool ctrl, bool shift)
    {
        // Outside the editor, Ctrl+Z takes back the last save
        if (!_editing && key == VirtualKey.Z && ctrl && !shift && _lastSwap != null) { _ = UndoSaveAsync(); return true; }
        if (!_editing || _plan == null) return false;
        if (SeekBar.IsDragging) return true;
        switch (key)
        {
            case VirtualKey.S when !ctrl && !shift: DoSplit(); return true;
            case VirtualKey.S when ctrl: _ = StartSaveAsync(SaveKind.Cut); return true;
            case VirtualKey.N when !ctrl && !shift: SetSnap(!_settings.SnapOn); return true;
            case VirtualKey.Back:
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

    /// <summary>Preview skips removed sections; it never changes the editing selection.</summary>
    private void OnEditTick()
    {
        var plan = _plan;
        if (plan == null || _mp == null || !_mp.IsPlaying || SeekBar.IsDragging) return;
        int idx = plan.IndexAt(_currentSec);
        var pieces = plan.Pieces;
        if (pieces[idx].Keep || (DateTime.UtcNow - _lastUserSeek).TotalMilliseconds < 700) return;
        for (int j = idx + 1; j < pieces.Count; j++)
            if (pieces[j].Keep) { SeekToSeconds(pieces[j].Start, userInitiated: false); return; }
        PauseForJump();
        SeekToSeconds(Math.Max(0, pieces.Last(p => p.Keep).End - 0.05), userInitiated: false);
        ShowOsd("End of the kept footage");
    }

    // ---------- compress panel ----------

    /// <param name="anchor">Where the panel opens: the Compress button, or the Save button for "Save cut and compress".</param>
    private void OpenCompress(FrameworkElement anchor = null)
    {
        if (_path == null || _saving || _mini || _isAudio) return;
        CompressFlyout.ShowAt(anchor ?? CompressButton);
    }

    /// <summary>Trim has changes, so Compress works on the kept parts (one step, one file).</summary>
    private bool CutPending => _editing && _plan != null && !_plan.IsUnchanged;

    /// <summary>Seconds of video the cut keeps (the whole video with no cut).</summary>
    private double KeptSeconds() =>
        _compressCut && _plan != null ? _plan.KeptRanges().Sum(r => r.End - r.Start) : _info?.Duration ?? 0;

    private bool _panelOpening;
    private int _compressModeMotion;
    private bool _compressModeAnimating;
    private bool SocialMode => CompressModePicker.SelectedIndex == 1;

    private void OnCompressOpening()
    {
        _compressOpen = true;
        if (Animate && !_accessibility.HighContrast)
        {
            CompressPanel.Opacity = 0;
            CompressPanel.Translation = new System.Numerics.Vector3(0, 6, 0);
            CompressPanel.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) };
            CompressPanel.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(145) };
        }
        _compressCut = CutPending;
        CompressButton.IsChecked = true;
        CompressStart.IsEnabled = !_compressCut || _keysReady;
        CompressTitle.Text = _compressCut ? "Save cut and compress" : "Compress video";
        try { CompressNow.Text = _path != null ? "Now " + MediaFolder.FormatSize(new FileInfo(_path).Length) : ""; } catch { CompressNow.Text = ""; }
        // Setting the slider here is not a move by Thomas, so it must not trigger a second estimate
        _suppressQuality = true;
        QualitySlider.Value = Math.Clamp(_settings.CompressQuality, 1, 100);
        _suppressQuality = false;
        _panelOpening = true;
        try { UpdateCompressMode(); }
        finally { _panelOpening = false; }
        if (!SocialMode) _ = StartEstimateAsync();
    }

    private void ResetCompressModeMotion()
    {
        ++_compressModeMotion;
        _compressModeAnimating = false;
        CompressModeViewport.Height = double.NaN;
        CompressModeViewport.Clip = null;
        CompressModeContent.Opacity = 1;
        CompressModeContent.IsHitTestVisible = true;
        CompressStart.IsEnabled = !_compressCut || _keysReady;
    }

    private void SwitchCompressMode()
    {
        double from = CompressModeViewport.ActualHeight;
        double width = CompressModeViewport.ActualWidth;
        int motion = ++_compressModeMotion;
        if (!Animate || _accessibility.HighContrast || from < 1 || width < 1)
        {
            ResetCompressModeMotion();
            UpdateCompressMode();
            return;
        }

        // Keep the current pose on reversal. Swap only when the old controls are invisible.
        _compressModeAnimating = true;
        CompressModeContent.IsHitTestVisible = false;
        CompressStart.IsEnabled = false;
        CompressModeViewport.Height = from;
        double opacity = CompressModeContent.Opacity;
        if (opacity < 0.01) ResizeCompressMode(motion, from, width);
        else Motion.Drive(Math.Max(1, (int)(45 * opacity)), p => CompressModeContent.Opacity = opacity * (1 - p),
            () => ResizeCompressMode(motion, from, width),
            () => _compressOpen && motion == _compressModeMotion, Motion.Curve.Linear);
    }

    private void ResizeCompressMode(int motion, double from, double width)
    {
        UpdateCompressMode();
        CompressModeContent.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
        double to = CompressModeContent.DesiredSize.Height;
        if (!double.IsFinite(to) || to < 1)
        {
            ResetCompressModeMotion();
            return;
        }

        var clip = CompressModeViewport.Clip as Microsoft.UI.Xaml.Media.RectangleGeometry
            ?? new Microsoft.UI.Xaml.Media.RectangleGeometry();
        CompressModeViewport.Clip = clip;
        double scale = Root.XamlRoot?.RasterizationScale ?? 1;
        Motion.Drive(165, p =>
        {
            // Keep the flyout's placement and the clip aligned to the same physical pixel.
            double eased = p * p * (3 - 2 * p);
            double height = Math.Round((from + (to - from) * eased) * scale) / scale;
            if (CompressModeViewport.Height != height) CompressModeViewport.Height = height;
            if (clip.Rect.Height != height || clip.Rect.Width != width)
                clip.Rect = new Windows.Foundation.Rect(0, 0, width, height);
            CompressModeContent.Opacity = Motion.CubicOutAt(Math.Max(0, (p - 0.18) / 0.82));
        }, ResetCompressModeMotion, () => _compressOpen && motion == _compressModeMotion, Motion.Curve.Linear);
    }

    private void UpdateCompressMode()
    {
        bool social = SocialMode;
        CompressQualityControls.Visibility = social ? Visibility.Collapsed : Visibility.Visible;
        CompressEstimatePanel.Visibility = social ? Visibility.Collapsed : Visibility.Visible;
        CompressSocialSummary.Visibility = social ? Visibility.Visible : Visibility.Collapsed;
        CompressStart.Content = social ? "Save copy" : _compressCut ? "Save" : "Compress";
        if (social)
        {
            CompressNote.Text = _compressCut ? "Saves only the kept footage. The original stays." : "Saves a separate copy. The original stays.";
            return;
        }
        CompressNote.Text = _compressCut
            ? "Saves only the kept parts, compressed, as one new file named \"(edited)\". The original stays."
            : _settings.ReplaceOriginal
                ? "Replaces the original. The old file goes to the Recycle Bin."
                : "Saves a new file named \"(edited)\". The original stays.";
        if (_compressCut && _settings.ReplaceOriginal)
            CompressNote.Text = "Saves only the kept parts, compressed, and replaces the original. The old file goes to the Recycle Bin.";
        ShowEstimate();
    }

    /// <summary>Measuring starts when the pointer reaches the Compress button, so the first number is often ready as the panel opens.</summary>
    private void PrefetchEstimate()
    {
        if (_path == null || _saving || _mini || _isAudio || _info == null || _tools == null) return;
        _ = EnsureEstimatorAsync();
    }

    private async Task StartEstimateAsync()
    {
        await EnsureEstimatorAsync();
        if (_compressOpen) ShowEstimate();
    }

    /// <summary>One estimator per open video. It measures real encodes at three quality levels once (the first at the slider's level).</summary>
    private async Task<SizeEstimator> EnsureEstimatorAsync()
    {
        if (_path == null || _info == null || _tools == null || _info.Duration <= 0) return null;
        if (_sizeEstimator != null) return _sizeEstimator;
        string path = _path;
        var info = _info;
        int generation = _openGeneration;
        await (_hardwareTask ??= DetectHardwareAsync());
        if (_closing || generation != _openGeneration || _path != path) return null;
        if (_sizeEstimator != null) return _sizeEstimator;
        var estimator = new SizeEstimator(_tools, path, info, _hardware);
        estimator.Updated += () => DispatcherQueue.TryEnqueue(() =>
        {
            if (ReferenceEquals(estimator, _sizeEstimator) && _compressOpen) ShowEstimate();
        });
        _sizeEstimator = estimator;
        estimator.Start(MediaTools.QualityToCq(_settings.CompressQuality));
        return estimator;
    }

    /// <summary>
    /// Shows the size for the slider's position from the measured curve, with no wait. The numbers never blank: until the
    /// first measurement arrives the card says it is working, and while the other two levels are still being measured a
    /// small ring turns beside the figure.
    /// </summary>
    private void ShowEstimate()
    {
        if (!_compressOpen || SocialMode) return;
        var estimator = _sizeEstimator;
        bool animate = !_panelOpening && !_compressModeAnimating;
        long? bytes = estimator != null && _info != null ? estimator.Estimate((int)QualitySlider.Value, KeptSeconds()) : null;
        if (bytes == null || _path == null)
        {
            bool failed = estimator is { Failed: true };
            EstimateMain.Text = failed ? "Could not work out the size" : "Working out the size";
            EstimateSaved.Text = ""; EstimateSub.Text = "";
            EstimateRing.IsActive = !failed;
            SetEstimateBar(0, animate);
            return;
        }
        long source;
        try { source = new FileInfo(_path).Length; } catch { source = _info.SizeBytes; }
        if (source <= 0) source = Math.Max(1, _info.SizeBytes);
        double saved = 1 - bytes.Value / (double)source;
        // Fade in the first result only. Subsequent slider values must track the pointer.
        if (animate && EstimateMain.Text == "Working out the size")
            RiseIn(EstimateNumbers, 3, 125);
        EstimateMain.Text = "About " + MediaFolder.FormatSize(bytes.Value);
        EstimateSaved.Text = saved > 0.01 ? $"{saved:P0} smaller" : "Not smaller";
        string how = _hardware ? "HEVC on your graphics card." : "HEVC on the processor, which is slower.";
        // With a cut, the size is for the kept parts only, compared with the whole file as it is now
        string from = _compressCut
            ? $"Keeps {MediaFolder.FormatTime(KeptSeconds())} of {MediaFolder.FormatTime(_info.Duration)}, from {MediaFolder.FormatSize(source)}."
            : $"From {MediaFolder.FormatSize(source)}.";
        EstimateSub.Text = saved > 0.01 ? $"{from} {how}" : $"{from} This setting would not make the file smaller. {how}";
        EstimateRing.IsActive = !estimator.Complete;
        SetEstimateBar(bytes.Value / (double)source, animate);
    }

    // Scale the fill on the compositor. The full track stays measured once, even while dragging.
    private void SetEstimateBar(double fraction, bool animate)
    {
        if (animate && Animate)
            EstimateBar.ScaleTransition ??= new Vector3Transition { Duration = TimeSpan.FromMilliseconds(125) };
        else EstimateBar.ScaleTransition = null;
        float fill = fraction <= 0 ? 0 : (float)Math.Clamp(fraction, 0.02, 1);
        EstimateBar.Scale = new System.Numerics.Vector3(fill, 1, 1);
    }

    // ---------- saving ----------

    private async Task StartSaveAsync(SaveKind kind, bool social = false)
    {
        if (_saving || _path == null || _tools == null || _info == null || _mp == null) return;
        bool cut = kind is SaveKind.Cut or SaveKind.CutAndCompress;
        if (cut && (_plan == null || _plan.IsUnchanged || !_keysReady)) return;
        if (kind != SaveKind.Cut)
        {
            if (kind == SaveKind.Compress && _plan != null && !_plan.IsUnchanged) kind = SaveKind.CutAndCompress;
            if (kind == SaveKind.CutAndCompress && !_keysReady) return;
            int generation = _openGeneration;
            await (_hardwareTask ??= DetectHardwareAsync());
            if (_closing || _saving || generation != _openGeneration) return;
        }

        // Saving a copy is the default. Replace asks first when the Recycle Bin cannot take the original.
        var mode = SaveMode.Copy;
        if (!social && _settings.ReplaceOriginal)
        {
            int generation = _openGeneration;
            string checking = _path;
            var bin = await Task.Run(() => FileSwap.CheckRecycleBin(checking));
            if (_closing || _saving || generation != _openGeneration) return;
            if (bin == BinCheck.Ok) mode = SaveMode.Replace;
            else
            {
                var choice = await AskNoRecycleBinAsync(bin);
                if (choice == null || _closing || _saving || generation != _openGeneration) return;
                mode = choice.Value;
            }
        }

        var request = new SaveRequest(_path, kind,
            kind != SaveKind.Compress ? _plan.KeptRanges() : null, _settings.CompressQuality, _hardware, mode, Social: social);
        var keys = _keys;
        string original = _path;
        // Reopen where you were, unless you were in the last couple of seconds
        _resumeMs = _currentSec > _info.Duration - 2 ? 0 : (long)(_currentSec * 1000);
        _closedForSwap = false;

        App.Context("Saving " + kind);
        App.Event("save.start", $"kind={kind}; mode={mode}; ranges={request.Keep?.Count ?? 0}; quality={request.Quality}; hardware={request.Hardware}");
        _saving = true;
        _mp.SetPause(true);
        HideToast();
        string compressing = _hardware ? "Compressing video" : "Compressing on the processor (slower)";
        SaveTitle.Text = kind == SaveKind.Compress ? compressing : "Cutting video";
        SaveBar.IsIndeterminate = false;
        SaveBar.Value = 0;
        SaveDetail.Text = "Starting...";
        SaveCancel.IsEnabled = true;
        ShowSaveCard(true);
        _saveCts = new CancellationTokenSource();
        var watch = Stopwatch.StartNew();

        var progress = new Progress<SaveProgress>(p =>
        {
            switch (p.Stage)
            {
                case SaveStage.Working:
                    // Cut and compress is one bar; the title says which half is running
                    if (kind == SaveKind.CutAndCompress)
                        SaveTitle.Text = p.Message == "Cutting" ? "Cutting video (1 of 2)" : compressing + " (2 of 2)";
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
                case SaveStage.Saving:
                    SaveBar.IsIndeterminate = true;
                    SaveDetail.Text = "Saving the copy...";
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
            App.Event("save.complete", $"mode={swap.Mode}; elapsedMs={watch.ElapsedMilliseconds}; oldBytes={swap.OldSize}; newBytes={swap.NewSize}");
            _lastSwap = swap.CanUndo ? swap : null;
            // The file changed, so an old resume spot no longer matches it
            if (swap.Mode != SaveMode.Copy) _settings.RememberPosition(original, 0);
            _settings.RememberPosition(swap.NewPath, 0);
            string sizes = $"{MediaFolder.FormatSize(swap.OldSize)} to {MediaFolder.FormatSize(swap.NewSize)}";
            FinishSave();
            DiscardEditState();
            if (swap.Mode == SaveMode.Copy)
            {
                if (!social) _settings.RememberCopy(swap.NewPath, original);
                SaveSettingsSoon();
                // The notice below is this copy's "delete the original" offer, so opening it must not show a second one
                _copyOffered.Add(swap.NewPath);
                OpenFile(swap.NewPath, kind == SaveKind.Compress ? _resumeMs : 0);
                if (social) ShowToast($"Social copy saved. {MediaFolder.FormatSize(swap.NewSize)}.");
                else ShowToast($"Saved a copy. {sizes}",
                    "Delete original", () => DeleteOriginalAsync(swap.NewPath, original), seconds: 15, glyph: "");
            }
            else if (!swap.CanUndo)
            {
                OpenFile(swap.NewPath, kind == SaveKind.Compress ? _resumeMs : 0);
                ShowToast($"Saved. {sizes}. Original deleted.", seconds: 10, glyph: "");
            }
            else
            {
                OpenFile(swap.NewPath, kind == SaveKind.Compress ? _resumeMs : 0);
                ShowToast($"Saved. {sizes}", "Undo", UndoSaveAsync, seconds: 12, glyph: "");
            }
        }
        catch (OperationCanceledException)
        {
            FinishSave();
            if (_closedForSwap) _ = StartPlaybackAsync(original, _resumeMs, false, _openGeneration, _openCts.Token);
            ShowToast("Cancelled. Your original was not changed.");
        }
        catch (Exception ex)
        {
            App.Log("save", ex);
            FinishSave();
            if (_closedForSwap) _ = StartPlaybackAsync(original, _resumeMs, false, _openGeneration, _openCts.Token);
            ShowToast(ex.Message, seconds: 8);
        }
    }

    private int _saveCardMotion;

    /// <summary>
    /// The progress card fades in rising 8 px and fades out (150 ms) instead of popping, while the player controls dim
    /// behind it. SaveCard already has a 150 ms OpacityTransition (ApplyMotionSettings), so this uses that and a
    /// TranslationTransition: a RenderTransform or storyboard on it throws while the OpacityTransition is set.
    /// </summary>
    private void ShowSaveCard(bool show)
    {
        int motion = ++_saveCardMotion;
        ControlsOverlay.IsHitTestVisible = !show;
        ControlsOverlay.Opacity = show ? 0.5 : 1;
        if (!Animate)
        {
            SaveCard.TranslationTransition = null;
            SaveCard.Translation = System.Numerics.Vector3.Zero;
            SaveCard.Opacity = 1;
            SaveCard.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        SaveCard.TranslationTransition ??= new Vector3Transition { Duration = TimeSpan.FromMilliseconds(150) };
        if (show)
        {
            if (SaveCard.Visibility != Visibility.Visible)
            {
                // Start values, then the end values a frame later so the transitions run from them
                var opacity = SaveCard.OpacityTransition;
                var move = SaveCard.TranslationTransition;
                SaveCard.OpacityTransition = null;
                SaveCard.TranslationTransition = null;
                SaveCard.Opacity = 0;
                SaveCard.Translation = new System.Numerics.Vector3(0, 8, 0);
                SaveCard.Visibility = Visibility.Visible;
                SaveCard.OpacityTransition = opacity;
                SaveCard.TranslationTransition = move;
            }
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (motion != _saveCardMotion) return;
                SaveCard.Opacity = 1;
                SaveCard.Translation = System.Numerics.Vector3.Zero;
            });
        }
        else if (SaveCard.Visibility == Visibility.Visible)
        {
            SaveCard.Translation = new System.Numerics.Vector3(0, 6, 0);
            SaveCard.Opacity = 0;
            var wait = DispatcherQueue.CreateTimer();
            wait.Interval = TimeSpan.FromMilliseconds(170);
            wait.IsRepeating = false;
            wait.Tick += (_, _) =>
            {
                if (motion != _saveCardMotion) return;
                SaveCard.Visibility = Visibility.Collapsed;
                SaveCard.Opacity = 1;
            };
            wait.Start();
        }
    }

    private void FinishSave()
    {
        _saving = false;
        ShowSaveCard(false);
        _saveCts?.Dispose();
        _saveCts = null;
        RestartIdle();
        // The window was closed during the save and the person chose to stop it: close now that its files are cleaned up
        if (_closeAfterSave) { _closeAfterSave = false; DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Close); }
    }

    private bool _closeAfterSave, _askingToClose;

    /// <summary>
    /// Closing in the middle of a save used to quit at once, which could leave the hidden unfinished file
    /// (".name.screenbox-trim.mp4") in the video's folder, or stop a replace half way (2026-12-09). Now it asks;
    /// "Keep saving" is the default. Stopping cancels the save, lets it clean up, then closes.
    /// </summary>
    private async void OnWindowClosing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        if (!_saving) return;
        args.Cancel = true;
        if (_askingToClose || _closeAfterSave) return;
        _askingToClose = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                Title = "A save is still running",
                Content = "Stop it and close Trimbox? Your original stays as it is.",
                PrimaryButtonText = "Keep saving",
                SecondaryButtonText = "Stop and close",
                DefaultButton = ContentDialogButton.Primary,
                RequestedTheme = ElementTheme.Dark,
            };
            App.Event("save.close_asked", "window closed during a save");
            // Test only (SCREENBOXTRIM_TEST_CLOSESAVE=1): answers "Stop and close" without showing the question
            var result = Environment.GetEnvironmentVariable("SCREENBOXTRIM_TEST_CLOSESAVE") == "1" && Environment.GetEnvironmentVariable("SCREENBOXTRIM_HOME") != null
                ? ContentDialogResult.Secondary
                : await ShowLitDialogAsync(dialog);
            if (result != ContentDialogResult.Secondary) return;
            if (!_saving) { Close(); return; }
            _closeAfterSave = true;
            App.Event("save.close_requested", "stopping the save to close");
            // While the original is being replaced the save cannot stop; it finishes and then the window closes
            if (SaveCancel.IsEnabled) { SaveDetail.Text = "Stopping..."; _saveCts?.Cancel(); }
        }
        catch (Exception ex) { App.Log("close during save", ex); }
        finally { _askingToClose = false; }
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
            if (swap.Mode == SaveMode.Copy)
            {
                _settings.Copies.Remove(swap.NewPath);
                SaveSettingsSoon();
            }
            OpenFile(swap.OriginalPath, _resumeMs);
            ShowToast(swap.Mode == SaveMode.Copy ? "Removed the copy." : "Restored the original.", glyph: "");
        }
        catch (Exception ex)
        {
            App.Log("undo", ex);
            ShowToast(swap.Mode == SaveMode.Copy
                ? "Could not remove the copy: " + ex.Message
                : "Could not restore the original: " + ex.Message + " It is in the Recycle Bin.", seconds: 10);
        }
    }

    // ---------- copies and the Recycle Bin ----------

    /// <summary>Copies whose "delete the original" notice already showed in this run, so it does not nag on every open.</summary>
    private readonly HashSet<string> _copyOffered = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Opening a copy this app saved, while its original is still there, offers once per run to delete the original.</summary>
    private void OfferDeleteOriginal(string path)
    {
        if (_settings.Copies == null || !_settings.Copies.TryGetValue(path, out var original)) return;
        if (!File.Exists(original)) { _settings.Copies.Remove(path); SaveSettingsSoon(); return; }
        if (!_copyOffered.Add(path)) return;
        ShowToast("The original is still in this folder.",
            "Delete original", () => DeleteOriginalAsync(path, original), seconds: 10);
    }

    /// <summary>Deletes the original of a checked copy: to the Recycle Bin when it can, otherwise only after asking.</summary>
    private async Task DeleteOriginalAsync(string copy, string original)
    {
        if (!File.Exists(original)) { ShowToast("The original is already gone."); return; }
        if (!File.Exists(copy)) { ShowToast("The copy is missing, so the original was kept.", seconds: 6); return; }
        // Undoing the save would remove the copy, which is now the only version
        var bin = await Task.Run(() => FileSwap.CheckRecycleBin(original));
        bool permanent = bin != BinCheck.Ok;
        if (permanent && !await ConfirmPermanentDeleteAsync(original, bin)) return;
        if (_lastSwap != null && string.Equals(_lastSwap.NewPath, copy, StringComparison.OrdinalIgnoreCase)) _lastSwap = null;
        if (await RecycleAsync(original, permanent, "Original"))
        {
            _settings.Copies.Remove(copy);
            SaveSettingsSoon();
        }
    }

    /// <summary>
    /// Replace is on but the Recycle Bin cannot take this file. Returns what to do instead, or null to cancel.
    /// Saving a copy is the default button, so pressing Enter never deletes anything.
    /// </summary>
    private async Task<SaveMode?> AskNoRecycleBinAsync(BinCheck reason)
    {
        App.Event("save.no_recycle_bin", reason.ToString());
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = "Replace the original?",
            Content = (reason == BinCheck.TooBig ? "This video is too big for the Recycle Bin" : "This drive has no Recycle Bin") + ", so the original will be deleted permanently.",
            PrimaryButtonText = "Save a copy",
            SecondaryButtonText = "Replace anyway",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = ElementTheme.Dark,
        };
        var result = await ShowLitDialogAsync(dialog);
        App.Event("save.no_recycle_bin.choice", result.ToString());
        return result switch
        {
            ContentDialogResult.Primary => SaveMode.Copy,
            ContentDialogResult.Secondary => SaveMode.ReplacePermanently,
            _ => null,
        };
    }

    /// <summary>A delete that would be permanent (USB stick, network drive, file too big for the Bin) asks first.</summary>
    private async Task<bool> ConfirmPermanentDeleteAsync(string path, BinCheck reason)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = "Delete permanently?",
            Content = (reason == BinCheck.TooBig
                ? $"{Path.GetFileName(path)} is too big for the Recycle Bin, so it can't be restored."
                : $"This drive has no Recycle Bin, so {Path.GetFileName(path)} can't be restored."),
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ElementTheme.Dark,
        };
        return await ShowLitDialogAsync(dialog) == ContentDialogResult.Primary;
    }
}
