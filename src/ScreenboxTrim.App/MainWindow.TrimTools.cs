using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace ScreenboxTrim;

// Trim tools added 2026-12-09 (Thomas): timeline zoom (buttons, slider, Ctrl+scroll, Ctrl and + / - / 0), I and O to set
// a section's start and end at the playhead.
public sealed partial class MainWindow
{
    private bool _settingZoom;
    private double _markWhenReady = -1;
    private bool _markStartWhenReady;

    private void WireTrimTools()
    {
        ZoomInButton.Click += (_, _) => SeekBar.ZoomBy(1.6);
        ZoomOutButton.Click += (_, _) => SeekBar.ZoomBy(1 / 1.6);
        ZoomFitButton.Click += (_, _) => SeekBar.ZoomToFit();
        ZoomSlider.ValueChanged += (_, e) =>
        {
            if (_settingZoom || !_editing) return;
            SeekBar.SetZoom(Math.Pow(SeekBar.MaxZoom, e.NewValue / 100));
        };
        SeekBar.ZoomChanged += OnZoomChanged;
        if (_uiSettings.AnimationsEnabled) ZoomFitButton.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) };
        foreach (var button in new FrameworkElement[] { ZoomInButton, ZoomOutButton, ZoomFitButton }) AddPressDip(button);
    }

    // ---------- zoom ----------

    private bool HandleZoomKey(VirtualKey key)
    {
        switch (key)
        {
            case (VirtualKey)187: // =/+
            case VirtualKey.Add: SeekBar.ZoomBy(1.6); return true;
            case (VirtualKey)189: // -
            case VirtualKey.Subtract: SeekBar.ZoomBy(1 / 1.6); return true;
            case VirtualKey.Number0:
            case VirtualKey.NumberPad0: SeekBar.ZoomToFit(); return true;
        }
        return false;
    }

    /// <summary>The strip's zoom changed (by any means): the slider, the level text, and Fit follow it.</summary>
    private void OnZoomChanged(double zoom)
    {
        double max = SeekBar.MaxZoom;
        _settingZoom = true;
        try { ZoomSlider.Value = max > 1.0001 ? Math.Clamp(Math.Log(zoom) / Math.Log(max) * 100, 0, 100) : 0; }
        finally { _settingZoom = false; }
        ZoomText.Text = zoom < 1.05 ? "1×" : zoom < 10 ? $"{zoom:0.0}×" : $"{zoom:0}×";
        ZoomOutButton.IsEnabled = zoom > 1.001;
        ZoomInButton.IsEnabled = zoom < max - 0.001;
        bool zoomed = zoom > 1.01;
        ZoomFitButton.Opacity = zoomed ? 1 : 0;
        ZoomFitButton.IsHitTestVisible = ZoomFitButton.IsTabStop = zoomed;
    }

    // ---------- I and O ----------

    /// <summary>
    /// I or O: the section under the playhead starts (I) or ends (O) here, on the nearest cut point, like dragging its
    /// handle there. Over a removed part, the kept section next to it grows to meet the playhead instead. Opens Trim first
    /// if needed; if the cut points are still loading, it happens as soon as they are ready.
    /// </summary>
    private async void MarkAtPlayhead(bool start)
    {
        if (_path == null || _saving || _isAudio || IsUrl(_path)) return;
        double seconds = _currentSec;
        if (!_editing && !await RequestEditAsync(animate: true)) return;
        if (!_keysReady) { _markWhenReady = seconds; _markStartWhenReady = start; return; }
        DoMark(start, seconds);
    }

    private void DoMark(bool start, double seconds)
    {
        if (_plan == null || !_keysReady || SeekBar.IsDragging) return;
        var pieces = _plan.Pieces;
        int idx = _plan.IndexAt(seconds);
        if (!pieces[idx].Keep)
        {
            if (start && idx + 1 < pieces.Count && pieces[idx + 1].Keep) idx++;
            else if (!start && idx > 0 && pieces[idx - 1].Keep) idx--;
        }
        _plan.BeginGesture();
        var result = _plan.MovePieceEdgeLive(idx, start, seconds);
        _plan.EndGesture();
        App.Event("edit.mark", $"start={start}; seconds={seconds:0.000}; section={idx}; placed={result?.Time.ToString("0.000") ?? "no"}");
        if (result == null)
        {
            ShowToast(start ? "Cannot start the section here. Move away from the cut next to it." : "Cannot end the section here. Move away from the cut next to it.");
            return;
        }
        SeekBar.SelectedIndex = result.Value.Index;
        ShowOsd((start ? "Start at " : "End at ") + MediaFolder.FormatTime(result.Value.Time));
    }

    /// <summary>Runs a mark that waited for the cut points (LoadKeyframesAsync).</summary>
    private void RunWaitingMark()
    {
        if (_markWhenReady < 0) return;
        double at = _markWhenReady;
        _markWhenReady = -1;
        DoMark(_markStartWhenReady, at);
    }
}
