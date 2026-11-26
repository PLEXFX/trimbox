using System.Numerics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace ScreenboxTrim;

// Lit outlines (RevealEdge.cs), after Screenbox's mini player. Thomas asked for the look on the bottom player
// first (2026-11-18), then on video cards, the Continue card, Settings cards, menus, the Compress panel and
// notices (same day). It is a project-only exception to his no-glow rule.
//
// The bottom card also gets Screenbox's drop shadow and a slightly brighter base outline (#3D3D3D).
// Off in high contrast and for touch. One pointer handler moves every light; menus and panels, which open in
// their own popup layer, pass their own pointer moves to the same handler while they are open.
public sealed partial class MainWindow
{
    private readonly Windows.UI.ViewManagement.AccessibilitySettings _accessibility = new();
    /// <summary>Every outline on screen now (cards add theirs when they load and drop it when they unload).</summary>
    private readonly List<RevealEdge> _edges = new();

    private void WireReveal()
    {
        try
        {
            // First guesses for the bottom card, to compare with Screenbox side by side: reach 140, centre #8C
            AddEdge(new RevealEdge(MiniBar, 8f, 140f, 0x8C, () => _mini));
            // Screenbox's card shadow: ThemeShadow lifted 32 px (PlayerPage.xaml MiniPlayer state). It sits on
            // MiniBarShadow, a click-through layer behind the card: lifting MiniBar itself broke every click on it.
            MiniBarShadow.Shadow = new ThemeShadow();
            MiniBarShadow.Translation = new Vector3(0, 0, 32);
            MiniBarShadow.RenderTransform = new TranslateTransform();
            MiniBar.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => MiniBarShadow.Visibility = MiniBar.Visibility);
            MiniBar.RegisterPropertyChangedCallback(FrameworkElement.MarginProperty, (_, _) => MiniBarShadow.Margin = MiniBar.Margin);
            // The Continue card's picture, every Settings card and notices
            AddEdge(new RevealEdge(ContinueThumbButton, 8f, 140f, 0x66, PagesShowing));
            foreach (var item in MenuItems().OfType<NavigationViewItem>())
                AddEdge(new RevealEdge(item, 4f, 120f, 0x66, PagesShowing));
            var cardStyle = (Style)Root.Resources["SettingCard"];
            foreach (var card in SettingsContent.Children.OfType<Grid>().Where(g => g.Style == cardStyle))
                AddEdge(new RevealEdge(card, 4f, 120f, 0x66, PagesShowing));
            AddEdge(new RevealEdge(Toast, 8f, 140f, 0x8C));
            LightPopup(CompressFlyout);
            // Handled moves too: sliders and buttons keep their pointer events
            Root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnRevealPointer), true);
            Root.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler(OnRevealPointerExited), true);
        }
        catch (Exception ex) { App.Log("reveal", ex); }
    }

    private void AddEdge(RevealEdge edge) { if (!_edges.Contains(edge)) _edges.Add(edge); }

    /// <summary>The pages (Home, Videos, Settings) are on screen, not covered by the full player.</summary>
    private bool PagesShowing() => Shell.Visibility == Visibility.Visible;

    /// <summary>A video card's outline: made once per card, active only while the card is on screen.</summary>
    private void AddCardEdge(FrameworkElement card, float corner = 6f)
    {
        RevealEdge edge = null;
        try { edge = new RevealEdge(card, corner, 100f, 0x66, PagesShowing); }
        catch (Exception ex) { App.Log("reveal card", ex); return; }
        card.Loaded += (_, _) => AddEdge(edge);
        card.Unloaded += (_, _) => { edge.Light(false, false); _edges.Remove(edge); };
        if (card.IsLoaded) AddEdge(edge);
    }

    /// <summary>Menus and panels: their outline is added when they open and removed when they close.</summary>
    private void LightPopup(FlyoutBase flyout)
    {
        var added = new List<RevealEdge>();
        var handler = new PointerEventHandler(OnRevealPointer);
        flyout.Opened += (_, _) =>
        {
            try
            {
                if (Root.XamlRoot == null) return;
                foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot))
                {
                    var presenter = FindPresenter(popup.Child);
                    if (presenter == null || _edges.Any(e => e.Element == presenter)) continue;
                    var edge = new RevealEdge(presenter, (float)presenter.CornerRadius.TopLeft, 140f, 0x8C);
                    presenter.AddHandler(UIElement.PointerMovedEvent, handler, true);
                    added.Add(edge);
                    AddEdge(edge);
                }
            }
            catch (Exception ex) { App.Log("reveal menu", ex); }
        };
        flyout.Closed += (_, _) =>
        {
            foreach (var edge in added)
            {
                _edges.Remove(edge);
                edge.Element.RemoveHandler(UIElement.PointerMovedEvent, handler);
                edge.Remove();
            }
            added.Clear();
        };
    }

    private static Control FindPresenter(UIElement root)
    {
        if (root == null) return null;
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var item = queue.Dequeue();
            if (item is MenuFlyoutPresenter or FlyoutPresenter) return (Control)item;
            int count = VisualTreeHelper.GetChildrenCount(item);
            for (int i = 0; i < count; i++) queue.Enqueue(VisualTreeHelper.GetChild(item, i));
        }
        return null;
    }

    private void OnRevealPointer(object sender, PointerRoutedEventArgs e)
    {
        // Nothing while a handle or the playhead is dragged: every move then goes to the drag alone
        if (_edges.Count == 0 || SeekBar.IsDragging || _scrubActive) return;
        bool mouse = e.Pointer.PointerDeviceType is PointerDeviceType.Mouse or PointerDeviceType.Pen;
        bool animate = _uiSettings.AnimationsEnabled;
        bool off = !mouse || _accessibility.HighContrast;
        foreach (var edge in _edges.ToArray())
        {
            // Hidden pages cost nothing: only outlines that can be seen work out where the mouse is
            if (off || !edge.IsAllowed) { edge.Light(false, animate); continue; }
            edge.PointAt(e.GetCurrentPoint(edge.Element).Position, animate);
        }
    }

    /// <summary>Exits bubble up from every child, so only leaving the window itself turns the lights off.</summary>
    private void OnRevealPointerExited(object sender, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(Root).Position;
        if (p.X > 0 && p.Y > 0 && p.X < Root.ActualWidth && p.Y < Root.ActualHeight) return;
        foreach (var edge in _edges) edge.Light(false, _uiSettings.AnimationsEnabled);
    }
}
