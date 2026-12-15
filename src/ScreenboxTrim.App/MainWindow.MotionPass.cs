using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ScreenboxTrim;

// Motion for the places that still changed without any (Thomas, 2026-12-09): empty pages, the player's and the bottom
// card's title when the video changes, the update card's status, and the "nothing found" line in search. Small and
// quick, ease out, nothing bouncy; all of it is off when Windows animations are off.
public sealed partial class MainWindow
{
    private readonly Dictionary<TextBlock, (int Token, string Value)> _textSwaps = new();
    private readonly Dictionary<UIElement, int> _rises = new();
    private int _riseToken;

    /// <summary>Changes a line of text with a short crossfade (out 90 ms, in 160 ms) instead of a jump.</summary>
    private void SwapText(TextBlock text, string value)
    {
        _textSwaps.TryGetValue(text, out var prior);
        if (prior.Token != 0 && prior.Value == value) return;
        int token = prior.Token + 1;
        _textSwaps[text] = (token, value);
        // A quick A -> B -> A must cancel B even while A is still fading out.
        if (text.Text == value)
        {
            double current = text.Opacity;
            if (Animate && current < 1)
                Motion.Drive(110, p => text.Opacity = current + (1 - current) * p, null, () => _textSwaps[text].Token == token);
            else text.Opacity = 1;
            return;
        }
        if (!Animate || text.ActualWidth <= 0 || string.IsNullOrEmpty(text.Text))
        {
            text.Text = value;
            text.Opacity = 1;
            return;
        }
        double from = text.Opacity;
        Motion.Drive(90, p => text.Opacity = from * (1 - p), () =>
        {
            text.Text = value;
            Motion.Drive(160, p => text.Opacity = p, () => text.Opacity = 1, () => _textSwaps[text].Token == token);
        }, () => _textSwaps[text].Token == token, Motion.Curve.Linear);
    }

    /// <summary>Shows or hides an empty-page message; showing, it rises 10 px as it fades in.</summary>
    private void ShowEmpty(UIElement empty, bool show)
    {
        bool was = empty.Visibility == Visibility.Visible;
        empty.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show && !was) RiseIn(empty, 10, 300);
    }

    /// <summary>One element rises <paramref name="fromY"/> px while it fades in, on the compositor.</summary>
    private void RiseIn(UIElement element, float fromY, int ms)
    {
        _rises.Remove(element);
        if (!Animate || _accessibility.HighContrast) { element.Opacity = 1; element.Translation = Vector3.Zero; return; }
        int token = _rises[element] = ++_riseToken;
        try
        {
            var compositor = CompositionTarget.GetCompositorForCurrentThread();
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.33f, 1f), new Vector2(0.68f, 1f));
            element.Opacity = 0;
            element.Translation = new Vector3(0, fromY, 0);
            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.Target = "Opacity";
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(1f, 1f, ease);
            fade.Duration = TimeSpan.FromMilliseconds(ms);
            var slide = compositor.CreateVector3KeyFrameAnimation();
            slide.Target = "Translation";
            slide.InsertKeyFrame(0f, new Vector3(0, fromY, 0));
            slide.InsertKeyFrame(1f, Vector3.Zero, ease);
            slide.Duration = TimeSpan.FromMilliseconds(ms);
            var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
            element.StartAnimation(fade);
            element.StartAnimation(slide);
            batch.End();
            batch.Completed += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (_rises.GetValueOrDefault(element) != token) return;
                _rises.Remove(element);
                try { element.StopAnimation(fade); element.StopAnimation(slide); } catch { }
                element.Opacity = 1;
                element.Translation = Vector3.Zero;
            });
        }
        catch (Exception ex)
        {
            _rises.Remove(element);
            App.Log("rise in", ex);
            element.Opacity = 1;
            element.Translation = Vector3.Zero;
        }
    }
}
