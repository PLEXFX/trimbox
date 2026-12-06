using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ScreenboxTrim;

// How far the Left and Right arrows skip (Thomas, 2026-12-05, 0.2.1). Off (the default): 5 seconds, as before.
// On: a number of frames, 1 to 60. The setting is in Settings > Playback (a switch, a slider and a number box)
// and in the player's More menu (Arrow key step: 5 seconds, 1, 3, 5 frames or Custom); both read and write the
// same two values in Settings, so changing one changes the other. Shift (1 second) and Ctrl (30 seconds) keep
// their own jumps.
public sealed partial class MainWindow
{
    private const int ArrowFramesMax = 60;

    private void WireArrowStep()
    {
        ArrowFramesToggle.Toggled += (_, _) =>
        {
            if (_loadingSettings) return;
            SetArrowStep(ArrowFramesToggle.IsOn, _settings.ArrowFrames);
        };
        // Moving the slider or typing a number means frames are wanted, so it also turns the switch on
        ArrowFramesSlider.ValueChanged += (_, e) =>
        {
            if (_loadingSettings) return;
            SetArrowStep(true, (int)Math.Round(e.NewValue));
        };
        ArrowFramesBox.ValueChanged += (_, e) =>
        {
            if (_loadingSettings) return;
            if (double.IsNaN(e.NewValue)) { ShowArrowStepValues(); return; }
            SetArrowStep(true, (int)Math.Round(e.NewValue));
        };
    }

    /// <summary>Puts the saved step into the Settings controls. The caller holds _loadingSettings.</summary>
    private void ShowArrowStepValues()
    {
        int n = Math.Clamp(_settings.ArrowFrames, 1, ArrowFramesMax);
        ArrowFramesToggle.IsOn = _settings.ArrowStepFrames;
        ArrowFramesSlider.Value = n;
        ArrowFramesBox.Value = n;
    }

    /// <summary>The one place the step changes: saves it and brings the Settings controls in line.</summary>
    private void SetArrowStep(bool frames, int count)
    {
        count = Math.Clamp(count, 1, ArrowFramesMax);
        _settings.ArrowStepFrames = frames;
        _settings.ArrowFrames = count;
        App.Event("settings.arrow_step", frames ? $"{count} frames" : "5 seconds");
        bool was = _loadingSettings;
        _loadingSettings = true;
        try { ShowArrowStepValues(); }
        finally { _loadingSettings = was; }
        SaveSettingsSoon();
    }

    /// <summary>"Arrow key step" in the More menu: a side list of the usual choices and a custom one.</summary>
    private MenuFlyoutSubItem BuildArrowStepMenu()
    {
        var sub = new MenuFlyoutSubItem { Text = "Arrow key step", Icon = new FontIcon { Glyph = "" } };
        bool frames = _settings.ArrowStepFrames;
        int n = Math.Clamp(_settings.ArrowFrames, 1, ArrowFramesMax);

        var seconds = new RadioMenuFlyoutItem { Text = "5 seconds", GroupName = "arrowstep", IsChecked = !frames };
        seconds.Click += (_, _) => SetArrowStep(false, n);
        sub.Items.Add(seconds);
        foreach (int preset in new[] { 1, 3, 5 })
        {
            int count = preset;
            var item = new RadioMenuFlyoutItem
            {
                Text = count == 1 ? "1 frame" : count + " frames",
                GroupName = "arrowstep",
                IsChecked = frames && n == count,
            };
            item.Click += (_, _) => SetArrowStep(true, count);
            sub.Items.Add(item);
        }
        bool custom = frames && n is not (1 or 3 or 5);
        var other = new RadioMenuFlyoutItem
        {
            Text = custom ? $"Custom ({n} frames)…" : "Custom…",
            GroupName = "arrowstep",
            IsChecked = custom,
        };
        other.Click += async (_, _) => await ShowArrowStepDialogAsync();
        sub.Items.Add(other);
        return sub;
    }

    /// <summary>"Custom…": a slider and a number box that stay in step with each other.</summary>
    private async Task ShowArrowStepDialogAsync()
    {
        int start = Math.Clamp(_settings.ArrowFrames, 1, ArrowFramesMax);
        var slider = new Slider { Minimum = 1, Maximum = ArrowFramesMax, StepFrequency = 1, SmallChange = 1, LargeChange = 5, Value = start, Width = 260 };
        var box = new NumberBox
        {
            Minimum = 1, Maximum = ArrowFramesMax, SmallChange = 1, LargeChange = 5, Value = start, Width = 110,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            ValidationMode = NumberBoxValidationMode.InvalidInputOverwritten,
        };
        bool syncing = false;
        slider.ValueChanged += (_, e) => { if (syncing) return; syncing = true; box.Value = Math.Round(e.NewValue); syncing = false; };
        box.ValueChanged += (_, e) =>
        {
            if (syncing) return;
            syncing = true;
            if (double.IsNaN(e.NewValue)) box.Value = slider.Value;
            else slider.Value = Math.Clamp(Math.Round(e.NewValue), 1, ArrowFramesMax);
            syncing = false;
        };
        var panel = new StackPanel { Spacing = 14 };
        panel.Children.Add(new TextBlock { Text = "How many frames the Left and Right arrows step each press.", TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        row.Children.Add(slider);
        row.Children.Add(box);
        panel.Children.Add(row);
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = "Arrow key step",
            Content = panel,
            PrimaryButtonText = "Set",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = ElementTheme.Dark,
        };
        if (await ShowLitDialogAsync(dialog) != ContentDialogResult.Primary) return;
        int value = double.IsNaN(box.Value) ? (int)Math.Round(slider.Value) : (int)Math.Round(box.Value);
        SetArrowStep(true, value);
    }

    /// <summary>The video's frame rate (25 when it is not known).</summary>
    private double Fps() => _info is { FrameRate: > 1 and < 1000 } ? _info.FrameRate : 25;

    /// <summary>A Left or Right press: Ctrl 30 s, Shift 1 s, else the saved step (5 s or frames).</summary>
    private void ArrowSeek(int direction, bool ctrl, bool shift)
    {
        if (ctrl) SeekBy(30 * direction);
        else if (shift) SeekBy(1 * direction);
        else if (_settings.ArrowStepFrames) StepFrames(direction * Math.Clamp(_settings.ArrowFrames, 1, ArrowFramesMax));
        else SeekBy(5 * direction);
    }

    /// <summary>
    /// Moves a whole number of frames and holds the video still (like the . and , keys). One frame forward uses the
    /// player's own step; the rest jump to the middle of the target frame so the picture shown is that frame.
    /// </summary>
    private void StepFrames(int frames)
    {
        if (_mp == null || _path == null || _scrubActive || frames == 0) return;
        ShowOsd((frames > 0 ? "+" : "-") + Math.Abs(frames) + (Math.Abs(frames) == 1 ? " frame" : " frames"));
        if (frames == 1) { FrameStep(1); return; }
        if (_mp.IsPlaying) PauseForJump();
        double fps = Fps();
        SeekToSeconds((Math.Floor(_currentSec * fps + 0.0001) + frames + 0.5) / fps);
    }
}
