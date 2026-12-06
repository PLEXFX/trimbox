using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;

namespace ScreenboxTrim;

// Hover pop out (Thomas, 2026-11-27): video cards and folder cards rise 4 px over 200 ms while the mouse is on
// them, and drop back when it leaves. A card's own edge light moves with it. (Settings cards no longer rise: they
// fade their fill like Windows' Settings, see WireSettingsCards.)
//
// The element that listens to the mouse never moves, only what is inside it (or the card inside a host), so the
// hover area stays put: a card that moved out from under the mouse would drop, come back, and flicker.
// Video pictures also get a soft shadow that grows under them as they rise (opaque pictures only: a see-through
// card would show it through itself).
public sealed partial class MainWindow
{
    private const float RiseDistance = 4f;
    // 200 ms (was 150): a softer, smoother rise (Thomas, 2026-11-27, round 2). Settings cards rise only 2 px.
    private const int RiseMs = 200;

    /// <summary>
    /// A card button with no fill of its own in any state, so no grey box shows behind the lifted card (the old
    /// hover box stayed put while the lit outline rose out of it; Thomas, 2026-11-27).
    /// </summary>
    private static void NoHoverFill(Button button)
    {
        var clear = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var key in new[]
        {
            "ButtonBackground", "ButtonBackgroundPointerOver", "ButtonBackgroundPressed", "ButtonBackgroundDisabled",
            "ButtonBorderBrush", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed", "ButtonBorderBrushDisabled",
        })
            button.Resources[key] = clear;
        var text = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
        button.Resources["ButtonForegroundPointerOver"] = text;
        button.Resources["ButtonForegroundPressed"] = text;
    }

    /// <summary>
    /// <paramref name="hover"/> listens to the mouse and never moves; <paramref name="lifted"/> (hover itself, or something
    /// inside it) rises. <paramref name="also"/> is told when the card rises or drops.
    /// </summary>
    private void WireLift(FrameworkElement hover, FrameworkElement lifted, Action<bool> also = null, float distance = RiseDistance)
    {
        void Move(bool up)
        {
            if (Animate && !_accessibility.HighContrast)
                lifted.TranslationTransition ??= new Vector3Transition { Duration = TimeSpan.FromMilliseconds(RiseMs) };
            else lifted.TranslationTransition = null;
            lifted.Translation = up ? new Vector3(0, -distance, 0) : Vector3.Zero;
            also?.Invoke(up);
        }
        hover.PointerEntered += (_, e) =>
        {
            if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse) Move(true);
        };
        hover.PointerExited += (_, _) => Move(false);
        hover.PointerCanceled += (_, _) => Move(false);
        hover.PointerCaptureLost += (_, _) => Move(false);
        hover.Unloaded += (_, _) => { lifted.TranslationTransition = null; lifted.Translation = Vector3.Zero; also?.Invoke(false); };
    }


    /// <summary>
    /// A soft shadow behind an opaque picture: a blurred black shape a little lower than the picture that fades in as
    /// the picture rises. Drawn in Composition as a child visual of <paramref name="layer"/>, which takes no clicks
    /// and sits under the picture at the same size. The shape is kept inside the picture's outline (smaller at the
    /// bottom) so its own body never shows; only the blur reaches outside. Returns what to call when the card rises or drops.
    /// </summary>
    private Action<bool> AddRiseShadow(FrameworkElement layer, double width, double height)
    {
        try
        {
            var compositor = Microsoft.UI.Xaml.Media.CompositionTarget.GetCompositorForCurrentThread();
            var shadow = compositor.CreateDropShadow();
            shadow.BlurRadius = 18f;
            shadow.Offset = new Vector3(0, 8, 0);
            shadow.Opacity = 0f;
            shadow.Color = Windows.UI.Color.FromArgb(0xFF, 0, 0, 0);
            var body = compositor.CreateSpriteVisual();
            body.Size = new Vector2((float)width - 4, (float)height - 9);
            body.Offset = new Vector3(2, 2, 0);
            body.Brush = compositor.CreateColorBrush(Windows.UI.Color.FromArgb(0xFF, 0, 0, 0));
            body.Shadow = shadow;
            ElementCompositionPreview.SetElementChildVisual(layer, body);
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.23f, 1f), new Vector2(0.32f, 1f));
            return up =>
            {
                try
                {
                    var anim = compositor.CreateScalarKeyFrameAnimation();
                    anim.InsertKeyFrame(1f, up && Animate ? 0.55f : 0f, ease);
                    anim.Duration = TimeSpan.FromMilliseconds(RiseMs);
                    shadow.StartAnimation("Opacity", anim);
                }
                catch { }
            };
        }
        catch (Exception ex) { App.Log("rise shadow", ex); return _ => { }; }
    }
}
