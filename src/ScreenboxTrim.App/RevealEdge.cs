using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace ScreenboxTrim;

/// <summary>
/// A lit outline after Screenbox's mini player (PlayerPage.xaml, MiniPlayerRevealBorderBrush: a WinUI 2
/// RevealBorderBrush; Screenbox by huynhsontung, GPL-3.0). WinUI 3 has no working Reveal, so the light is drawn in
/// Composition: a 1 px rounded outline on the element's edge, painted with a soft white circle centred on the mouse.
/// It is drawn above the element and never takes clicks. The light follows the mouse directly; only showing and
/// hiding it fades (150 ms in, 250 ms out, ease-out).
/// </summary>
internal sealed class RevealEdge
{
    public FrameworkElement Element { get; }
    private readonly ShapeVisual _visual;
    private readonly CompositionRoundedRectangleGeometry _shape;
    private readonly CompositionRadialGradientBrush _brush;
    private readonly CompositionEasingFunction _ease;
    private readonly float _radius;
    /// <summary>How far from the mouse the light reaches, in pixels.</summary>
    public float Reach => _radius;
    private readonly Func<bool> _allowed;
    private bool _lit;

    /// <param name="corner">The element's corner radius, so the outline follows its shape.</param>
    /// <param name="radius">How far from the mouse the light reaches.</param>
    /// <param name="centre">How bright the light is right under the mouse (alpha, 0 to 255).</param>
    /// <param name="allowed">Extra condition for the light, such as "the bottom player is showing".</param>
    public RevealEdge(FrameworkElement element, float corner, float radius, byte centre, Func<bool> allowed = null)
    {
        Element = element;
        _radius = radius;
        _allowed = allowed;
        // Not GetElementVisual(element): that is refused on elements that use Scale, ScaleTransition or Translation
        var compositor = Microsoft.UI.Xaml.Media.CompositionTarget.GetCompositorForCurrentThread();
        _brush = compositor.CreateRadialGradientBrush();
        _brush.MappingMode = CompositionMappingMode.Absolute;
        _brush.EllipseRadius = new Vector2(radius);
        _brush.ColorStops.Add(compositor.CreateColorGradientStop(0f, Windows.UI.Color.FromArgb(centre, 0xFF, 0xFF, 0xFF)));
        _brush.ColorStops.Add(compositor.CreateColorGradientStop(1f, Windows.UI.Color.FromArgb(0, 0xFF, 0xFF, 0xFF)));
        // The stroke is centred on the shape's edge, so the shape sits half a pixel in to land on the outer pixel
        _shape = compositor.CreateRoundedRectangleGeometry();
        _shape.CornerRadius = new Vector2(Math.Max(0f, corner - 0.5f));
        _shape.Offset = new Vector2(0.5f);
        var outline = compositor.CreateSpriteShape(_shape);
        outline.StrokeBrush = _brush;
        outline.StrokeThickness = 1f;
        _visual = compositor.CreateShapeVisual();
        _visual.Shapes.Add(outline);
        _visual.Opacity = 0f;
        _ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.23f, 1f), new Vector2(0.32f, 1f));
        ElementCompositionPreview.SetElementChildVisual(element, _visual);
        element.SizeChanged += OnSizeChanged;
        if (element.ActualWidth > 0) SetSize(new Windows.Foundation.Size(element.ActualWidth, element.ActualHeight));
    }

    private bool _removed;

    /// <summary>False while the element cannot be seen (its page is hidden), so no work is done for it.</summary>
    public bool IsAllowed => !_removed && (_allowed?.Invoke() ?? true);

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => SetSize(e.NewSize);

    private void SetSize(Windows.Foundation.Size size)
    {
        if (_removed) return;
        _visual.Size = new Vector2((float)size.Width, (float)size.Height);
        _shape.Size = new Vector2((float)Math.Max(0, size.Width - 1), (float)Math.Max(0, size.Height - 1));
    }

    /// <summary>Moves the light to the mouse (given in the element's own coordinates) and lights the edge when it is close enough to reach it.</summary>
    public void PointAt(Windows.Foundation.Point p, bool animate)
    {
        if (_removed) return;
        bool near = Element.Visibility == Visibility.Visible && Element.ActualWidth > 0 && (_allowed?.Invoke() ?? true)
            && p.X > -_radius && p.Y > -_radius && p.X < Element.ActualWidth + _radius && p.Y < Element.ActualHeight + _radius;
        if (near) _brush.EllipseCenter = new Vector2((float)p.X, (float)p.Y);
        Light(near, animate);
    }

    public void Light(bool on, bool animate)
    {
        if (_removed || on == _lit) return;
        _lit = on;
        float target = on ? 1f : 0f;
        if (!animate)
        {
            _visual.StopAnimation("Opacity");
            _visual.Opacity = target;
            return;
        }
        var fade = _visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(1f, target, _ease);
        fade.Duration = TimeSpan.FromMilliseconds(on ? 150 : 250);
        _visual.StartAnimation("Opacity", fade);
    }

    /// <summary>
    /// Removes the outline from the element (a menu that closed). The element can live on (a panel is reused each
    /// time it opens), so its size events are unhooked first: a resize reaching the closed outline crashed the app.
    /// </summary>
    public void Remove()
    {
        if (_removed) return;
        _removed = true;
        Element.SizeChanged -= OnSizeChanged;
        try { ElementCompositionPreview.SetElementChildVisual(Element, null); } catch { }
        _visual.Dispose();
    }
}
