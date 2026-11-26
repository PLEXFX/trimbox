using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ScreenboxTrim;

// Home, Videos and Music polish (Thomas's batch 4 picks, 2026-11-18): the Home button row, lit edges on the page
// buttons, opening a clip grows it out of the card you clicked, the folder chip fill slides, folder groups fold,
// the playing song is marked, and play bar buttons slide into place when a narrower window drops some.
public sealed partial class MainWindow
{
    private void WirePages()
    {
        HomeVideosButton.Click += (_, _) => SelectNav("videos", animate: true);
        HomeMusicButton.Click += (_, _) => SelectNav("music", animate: true);
        // The bottom card's lit edge on the page buttons (Open files and the folder buttons, Thomas 2026-11-18; the
        // other Home buttons sit in the same row, so they match)
        AddButtonEdge(OpenFilesButton, HomePage);
        AddButtonEdge(OpenFolderButton, HomePage);
        AddButtonEdge(HomeVideosButton, HomePage);
        AddButtonEdge(HomeMusicButton, HomePage);
        AddButtonEdge(HomeWelcomeOpenButton, HomePage);
        AddButtonEdge(VideosFolderButton, VideosPage);
        AddButtonEdge(VideosAddFolderButton, VideosPage);
        AddButtonEdge(MusicFolderButton, MusicPage);
        AddButtonEdge(MusicAddFolderButton, MusicPage);
        FolderChips.SizeChanged += (_, _) => PlaceChipHighlight(false);
        WireSearch();
        StartPagesTest();
    }

    private void AddButtonEdge(FrameworkElement button, FrameworkElement page)
    {
        try { AddEdge(new RevealEdge(button, 4f, 100f, 0x66, () => PagesShowing() && page.Visibility == Visibility.Visible)); }
        catch (Exception ex) { App.Log("reveal button", ex); }
    }

    // ---------- opening from a card ----------

    /// <summary>Where the clicked card's picture is, for ExpandToPlayer; only set while <c>open</c> runs.</summary>
    private Windows.Foundation.Rect? _openFrom;

    /// <summary>
    /// Opens a clip so its video grows out of the card's picture, the same motion as from the bottom card. Before
    /// this only the bottom card animated; a clip opened from a page just faded in (Thomas, 2026-11-18).
    /// </summary>
    private void OpenFrom(FrameworkElement picture, Action open)
    {
        try
        {
            if (_uiSettings.AnimationsEnabled && PagesShowing() && picture.ActualWidth > 0 && picture.XamlRoot != null)
            {
                var r = picture.TransformToVisual(Root).TransformBounds(new Windows.Foundation.Rect(0, 0, picture.ActualWidth, picture.ActualHeight));
                // Only a picture that is really on screen (a card list parks unused cards far outside the window)
                bool onScreen = r.Right > 0 && r.Bottom > 0 && r.Left < Root.ActualWidth && r.Top < Root.ActualHeight;
                _openFrom = onScreen ? r : null;
            }
        }
        catch (Exception ex) { App.Log("open from card", ex); _openFrom = null; }
        try { open(); }
        finally { _openFrom = null; }
    }

    // ---------- Videos: the folder chips ----------

    private int _chipMotion;

    /// <summary>The accent fill sits behind the picked folder chip and slides to a newly picked one (167 ms).</summary>
    private void PlaceChipHighlight(bool animate)
    {
        var chip = FolderChips.Children.OfType<Button>().FirstOrDefault(IsPickedChip);
        if (chip == null || chip.ActualWidth <= 0) { ChipHighlight.Opacity = 0; return; }
        var shift = (TranslateTransform)ChipHighlight.RenderTransform;
        double x = chip.TransformToVisual(FolderChips).TransformPoint(new Windows.Foundation.Point(0, 0)).X;
        double w = chip.ActualWidth;
        ChipHighlight.Height = chip.ActualHeight;
        int id = ++_chipMotion;
        if (!animate || ChipHighlight.Opacity == 0 || double.IsNaN(ChipHighlight.Width) || !_uiSettings.AnimationsEnabled)
        {
            shift.X = x; ChipHighlight.Width = w; ChipHighlight.Opacity = 1;
            return;
        }
        double fromX = shift.X, fromW = ChipHighlight.Width;
        Motion.Drive(167, p => { shift.X = fromX + (x - fromX) * p; ChipHighlight.Width = fromW + (w - fromW) * p; }, stillWanted: () => id == _chipMotion);
    }

    // ---------- Videos: folding a folder's group ----------

    /// <summary>Folders folded on the Videos page; kept while the app runs, so a refresh keeps them folded.</summary>
    private readonly HashSet<string> _foldedFolders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The heading's arrow turns and the group's cards slide closed or open (167 ms cubic ease-out) with a fade.
    /// The height comes from the card grid's own sizes, so no card has to be built just to measure it.
    /// </summary>
    private void ToggleFold(string key, Grid host, ItemsRepeater grid, RotateTransform turn)
    {
        bool fold = !_foldedFolders.Contains(key);
        if (fold) _foldedFolders.Add(key); else _foldedFolders.Remove(key);
        App.Event("videos.fold", "folded=" + fold);
        double toAngle = fold ? -90 : 0;
        if (!_uiSettings.AnimationsEnabled)
        {
            host.Visibility = fold ? Visibility.Collapsed : Visibility.Visible;
            host.Height = double.NaN;
            turn.Angle = toAngle;
            return;
        }
        double full = GridHeight(grid, host);
        double from = !double.IsNaN(host.Height) ? host.Height : fold ? full : 0;
        double to = fold ? 0 : full;
        double fromAngle = turn.Angle;
        double fromOpacity = grid.Opacity;
        int token = (host.Tag is int t ? t : 0) + 1;
        host.Tag = token;
        host.Visibility = Visibility.Visible;
        // The cards keep their full height and are clipped by the shrinking host, so nothing is laid out again
        grid.Height = full;
        host.Height = from;
        Motion.Drive(167, p =>
        {
            host.Height = Math.Max(0, from + (to - from) * p);
            turn.Angle = fromAngle + (toAngle - fromAngle) * p;
            grid.Opacity = fromOpacity + ((fold ? 0 : 1) - fromOpacity) * p;
        }, () =>
        {
            host.Height = double.NaN;
            grid.Height = double.NaN;
            grid.Opacity = 1;
            host.Visibility = fold ? Visibility.Collapsed : Visibility.Visible;
        }, () => host.Tag is int now && now == token);
    }

    /// <summary>How tall a group's card grid is at this width: rows of fixed-size cards, 8 px apart.</summary>
    private double GridHeight(ItemsRepeater grid, FrameworkElement host)
    {
        int count = (grid.ItemsSource as System.Collections.ICollection)?.Count ?? 0;
        if (count == 0) return 0;
        double width = Math.Max(host.ActualWidth, VideoGroups.ActualWidth - VideoGroups.Padding.Left - VideoGroups.Padding.Right) + 8;
        int columns = Math.Max(1, (int)Math.Floor((width + 8) / (CardWidth + 8)));
        int rows = (count + columns - 1) / columns;
        return rows * CardHeight + (rows - 1) * 8;
    }

    // ---------- Music: the song that is open ----------

    /// <summary>Song rows on screen; each one re-checks whether it is the open song.</summary>
    private readonly HashSet<Action> _songRows = new();

    private void RefreshPlayingSong()
    {
        foreach (var show in _songRows.ToArray()) show();
    }

    // ---------- the play bar in a narrower window ----------

    /// <summary>
    /// Runs a change that hides or shows play bar or Trim bar parts (the volume slider, button words, Redo). The
    /// buttons that move because of it slide from where they were (167 ms), and parts that come back fade in
    /// (150 ms), like Screenbox's play bar rearranging. Moves only; nothing is hidden or shown here.
    /// </summary>
    private void SlideRearranged(Action change)
    {
        var watched = new UIElement[] { VolumeSlider, RedoButton, SplitLabel, RemoveLabelHost, SnapLabel, EditSummary };
        bool showing = _path != null && !_mini && ControlsOverlay.Visibility == Visibility.Visible && _uiSettings.AnimationsEnabled && Root.XamlRoot != null;
        var before = watched.Select(e => e.Visibility).ToArray();
        var moving = PlayBarRight.Children.Concat(EditTools.Children).OfType<FrameworkElement>().Where(e => e.Visibility == Visibility.Visible && e.ActualWidth > 0).ToList();
        var oldX = new Dictionary<FrameworkElement, double>();
        if (showing) foreach (var e in moving) oldX[e] = XIn(e);
        change();
        if (!showing || watched.Select(e => e.Visibility).SequenceEqual(before)) return;
        try
        {
            Root.UpdateLayout();
            var slid = new List<FrameworkElement>();
            foreach (var e in moving)
            {
                if (e.Visibility != Visibility.Visible) continue;
                double dx = oldX[e] - XIn(e);
                if (Math.Abs(dx) < 0.5) continue;
                // Translation (not a RenderTransform): these buttons already use Scale for their press dip
                e.TranslationTransition = null;
                e.Translation = new Vector3((float)dx, 0, 0);
                slid.Add(e);
            }
            var fades = new List<Motion.Tween>();
            for (int i = 0; i < watched.Length; i++)
                if (before[i] == Visibility.Collapsed && watched[i].Visibility == Visibility.Visible) fades.Add(new(watched[i], "Opacity", 0, 1, 150, Motion.Curve.Linear));
            if (fades.Count > 0) _ = Motion.Run(null, fades.ToArray());
            if (slid.Count == 0) return;
            App.Event("motion.rearrange", "moved=" + slid.Count);
            // Two frames later the offset is on screen; then glide back to zero
            int frames = 0;
            EventHandler<object> tick = null;
            tick = (_, _) =>
            {
                if (++frames < 2) return;
                CompositionTarget.Rendering -= tick;
                foreach (var e in slid)
                {
                    e.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(167) };
                    e.Translation = Vector3.Zero;
                }
            };
            CompositionTarget.Rendering += tick;
        }
        catch (Exception ex) { App.Log("rearrange", ex); }
    }

    private double XIn(FrameworkElement e) => e.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0)).X - e.Translation.X;
}
