using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;

namespace ScreenboxTrim;

/// <summary>Short ease-out storyboards. Local values are set to the end state first, so stopping a storyboard never leaves anything half way.</summary>
public static class Motion
{
    public const int EnterMs = 180, ExitMs = 140;
    /// <summary>Opening and closing Trim: a little softer than the other motion, still without overshoot.</summary>
    public const int TrimEnterMs = 215, TrimExitMs = 180;

    /// <summary>Strong ease-out (0.23, 1, 0.32, 1): starts fast, settles without overshoot. A delay holds the start value first.</summary>
    public static DoubleAnimationUsingKeyFrames Anim(DependencyObject target, string property, double from, double to, int ms, int delayMs = 0)
    {
        var a = new DoubleAnimationUsingKeyFrames();
        a.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = from });
        if (delayMs > 0) a.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(delayMs), Value = from });
        a.KeyFrames.Add(new SplineDoubleKeyFrame
        {
            KeyTime = TimeSpan.FromMilliseconds(delayMs + ms),
            Value = to,
            KeySpline = new KeySpline { ControlPoint1 = new Point(0.23, 1), ControlPoint2 = new Point(0.32, 1) },
        });
        Storyboard.SetTarget(a, target);
        Storyboard.SetTargetProperty(a, property);
        return a;
    }

    /// <summary>Constant speed, for fades that run alongside a movement (Screenbox fades its pages linearly).</summary>
    public static DoubleAnimation Linear(DependencyObject target, string property, double from, double to, int ms, int delayMs = 0)
    {
        var a = new DoubleAnimation { From = from, To = to, Duration = TimeSpan.FromMilliseconds(ms), BeginTime = TimeSpan.FromMilliseconds(delayMs) };
        Storyboard.SetTarget(a, target);
        Storyboard.SetTargetProperty(a, property);
        return a;
    }

    /// <summary>Constant speed after a delay, holding <paramref name="from"/> during it. <see cref="Linear"/>'s delay leaves
    /// the plain value showing, so anything that writes it in the meantime appears on screen.</summary>
    public static DoubleAnimationUsingKeyFrames LinearAfter(DependencyObject target, string property, double from, double to, int ms, int delayMs)
    {
        var a = new DoubleAnimationUsingKeyFrames();
        a.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = from });
        a.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(delayMs), Value = from });
        a.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(delayMs + ms), Value = to });
        Storyboard.SetTarget(a, target);
        Storyboard.SetTargetProperty(a, property);
        return a;
    }

    /// <summary>Cubic ease-in (0.32, 0, 0.67, 0), only for something leaving the window, as Screenbox's page does when the player opens.</summary>
    public static DoubleAnimationUsingKeyFrames EaseIn(DependencyObject target, string property, double from, double to, int ms, int delayMs = 0)
    {
        var a = new DoubleAnimationUsingKeyFrames();
        a.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = from });
        if (delayMs > 0) a.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(delayMs), Value = from });
        a.KeyFrames.Add(new SplineDoubleKeyFrame
        {
            KeyTime = TimeSpan.FromMilliseconds(delayMs + ms),
            Value = to,
            KeySpline = new KeySpline { ControlPoint1 = new Point(0.32, 0), ControlPoint2 = new Point(0.67, 0) },
        });
        Storyboard.SetTarget(a, target);
        Storyboard.SetTargetProperty(a, property);
        return a;
    }

    /// <summary>The same strong ease-out curve, cubic-bezier(0.23, 1, 0.32, 1), for motion driven frame by frame in code.</summary>
    public static double EaseOut(double p)
    {
        p = Math.Clamp(p, 0, 1);
        // x(t) is increasing, so find t for x = p by halving, then return y(t)
        double lo = 0, hi = 1, t = p;
        for (int i = 0; i < 24; i++)
        {
            t = (lo + hi) / 2;
            if (Bezier(t, 0.23, 0.32) < p) lo = t; else hi = t;
        }
        return Bezier(t, 1, 1);
    }

    private static double Bezier(double t, double a, double b) => 3 * a * (1 - t) * (1 - t) * t + 3 * b * (1 - t) * t * t + t * t * t;

    /// <summary>Plays the animations and returns when they finish. The storyboard is stopped at the end, falling back to local (final) values.</summary>
    public static Task Play(params Microsoft.UI.Xaml.Media.Animation.Timeline[] animations) => PlayThen(null, animations);

    /// <summary>Cubic ease-out (0.33, 1, 0.68, 1): the Community Toolkit's default EaseOut, which Screenbox's page and menu motion uses.</summary>
    public static DoubleAnimationUsingKeyFrames CubicOut(DependencyObject target, string property, double from, double to, int ms, int delayMs = 0)
    {
        var a = Anim(target, property, from, to, ms, delayMs);
        ((SplineDoubleKeyFrame)a.KeyFrames[^1]).KeySpline = new KeySpline { ControlPoint1 = new Point(0.33, 1), ControlPoint2 = new Point(0.68, 1) };
        return a;
    }

    public static KeySpline TravelSpline() => new() { ControlPoint1 = new Point(0.26, 0.12), ControlPoint2 = new Point(0.30, 1) };

    public static DoubleAnimationUsingKeyFrames Travel(DependencyObject target, string property, double from, double to, int ms, int delayMs = 0)
    {
        var a = Anim(target, property, from, to, ms, delayMs);
        ((SplineDoubleKeyFrame)a.KeyFrames[^1]).KeySpline = TravelSpline();
        return a;
    }

    public enum Curve { EaseOut, EaseIn, Linear, CubicOut, Travel }

    /// <summary>One value moving from one number to another.</summary>
    public sealed record Tween(DependencyObject Target, string Property, double From, double To, int Ms, Curve Curve = Curve.EaseOut, int DelayMs = 0);

    /// <summary>
    /// Plays tweens without a first-frame flash. A storyboard only takes over on the next frame, so anything
    /// that changed layout or appeared this frame would briefly show its finished pose, then jump back: the
    /// jitter. Here the start values are set before the storyboard begins and the end values are set as it
    /// ends, so every frame is either the animation or its exact start or end. <paramref name="finish"/> runs
    /// after the end values are in place, in the same frame.
    /// </summary>
    public static Task Run(Action finish, params Tween[] tweens)
    {
        foreach (var t in tweens) Set(t.Target, t.Property, t.From);
        var animations = tweens.Select(t => (Microsoft.UI.Xaml.Media.Animation.Timeline)(t.Curve switch
        {
            Curve.EaseIn => EaseIn(t.Target, t.Property, t.From, t.To, t.Ms, t.DelayMs),
            Curve.Linear => Linear(t.Target, t.Property, t.From, t.To, t.Ms, t.DelayMs),
            Curve.CubicOut => CubicOut(t.Target, t.Property, t.From, t.To, t.Ms, t.DelayMs),
            Curve.Travel => Travel(t.Target, t.Property, t.From, t.To, t.Ms, t.DelayMs),
            _ => Anim(t.Target, t.Property, t.From, t.To, t.Ms, t.DelayMs),
        })).ToArray();
        return PlayThen(() =>
        {
            foreach (var t in tweens) Set(t.Target, t.Property, t.To);
            finish?.Invoke();
        }, animations);
    }

    /// <summary>Sets the plain (non-animated) value of the properties these animations use.</summary>
    public static void Set(DependencyObject target, string property, double value)
    {
        switch (target, property)
        {
            case (UIElement e, "Opacity"): e.Opacity = value; break;
            case (Microsoft.UI.Xaml.Media.TranslateTransform t, "X"): t.X = value; break;
            case (Microsoft.UI.Xaml.Media.TranslateTransform t, "Y"): t.Y = value; break;
            case (Microsoft.UI.Xaml.Media.ScaleTransform s, "ScaleX"): s.ScaleX = value; break;
            case (Microsoft.UI.Xaml.Media.ScaleTransform s, "ScaleY"): s.ScaleY = value; break;
            default: throw new ArgumentException($"Motion.Set does not know {target?.GetType().Name}.{property}");
        }
    }

    /// <summary>
    /// Moves something frame by frame for properties a storyboard cannot animate smoothly (a width, a height, an
    /// angle). <paramref name="step"/> gets the eased progress (0 to 1) every frame; <paramref name="done"/> runs once
    /// at the end, or when <paramref name="stillWanted"/> says a newer motion took over (then step is not called again).
    /// </summary>
    public static void Drive(int ms, Action<double> step, Action done = null, Func<bool> stillWanted = null, Curve curve = Curve.CubicOut)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        step(0);
        EventHandler<object> tick = null;
        tick = (_, _) =>
        {
            if (stillWanted != null && !stillWanted()) { Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= tick; return; }
            double p = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds / ms;
            if (p >= 1)
            {
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= tick;
                try { step(1); done?.Invoke(); } catch (Exception ex) { App.Log("motion drive", ex); }
                return;
            }
            try { step(curve == Curve.Linear ? p : curve == Curve.EaseOut ? EaseOut(p) : CubicOutAt(p)); }
            catch (Exception ex) { Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= tick; App.Log("motion drive", ex); }
        };
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += tick;
    }

    /// <summary>Cubic ease-out by formula, 1 - (1 - p)^3 (the same shape as CubicOut's spline).</summary>
    public static double CubicOutAt(double p) { p = Math.Clamp(p, 0, 1); double q = 1 - p; return 1 - q * q * q; }

    /// <summary>Like Play, but runs <paramref name="finish"/> just before the storyboard stops, in the same frame,
    /// so a layout change can take over from the animation's last frame without a visible jump.</summary>
    public static Task PlayThen(Action finish, params Microsoft.UI.Xaml.Media.Animation.Timeline[] animations)
    {
        var sb = new Storyboard();
        foreach (var a in animations) sb.Children.Add(a);
        var done = new TaskCompletionSource();
        sb.Completed += (_, _) =>
        {
            try { finish?.Invoke(); }
            catch (Exception ex) { App.Log("animation finish", ex); }
            finally { sb.Stop(); done.TrySetResult(); }
        };
        sb.Begin();
        return done.Task;
    }
}
