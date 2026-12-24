using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using ScreenboxTrim.Engine;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace ScreenboxTrim;

/// <summary>A seek bar that becomes the section editor. Playback never changes the selection.</summary>
public sealed partial class Timeline : UserControl
{
    private const double LabelLane = 24, NormalBar = 20, EditBar = 44, HandleWidth = 20, StripTop = 8, StripHeight = 28, PieceGap = 2;
    private const double SettleMs = 120, FrameMs = 167, StripeStep = 8, GlideMs = 120, LabelFadeMs = 100;
    // The playhead: a 2 px line with a small grip on top. It is picked up from a much wider invisible area.
    private const double GripWidth = 12, GripHeight = 10, GripTop = 6, GripReach = 12, LineReach = 6, ThumbReach = 11, StateMs = 167;
    private const double MarkHeight = StripHeight + 8, MarkBaseOpacity = 0.45, GhostBaseOpacity = 0.4;
    private const int MaxMarks = 4;

    private readonly Canvas _pieceLayer = new() { IsHitTestVisible = false };
    // Section labels sit in their own layer, so they are never squashed while the strip grows
    private readonly Canvas _labelLayer = new() { IsHitTestVisible = false };
    private Rectangle _normalTrack;
    private readonly Canvas _chapterTicks = new() { IsHitTestVisible = false, Opacity = 0.88 };
    private IReadOnlyList<MediaChapter> _chapters = Array.Empty<MediaChapter>();
    private bool _refreshing, _refreshQueued;
    private readonly Canvas _canvas = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly Border _hoverBox = new() { Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 2, 6, 3), IsHitTestVisible = false };
    private readonly TextBlock _hoverText = new() { FontSize = 12 };
    private readonly List<Border> _boxes = new();
    private readonly List<TextBlock> _labels = new();
    private readonly List<Grid> _labelHosts = new();
    // Per label: the start of a fade-in (a timestamp), 0 when settled, -1 before it has any text; and which wording it shows
    private readonly List<long> _labelFade = new();
    private readonly List<int> _labelLevel = new();
    private bool _labelsFading;
    private readonly List<Microsoft.UI.Xaml.Shapes.Path> _stripes = new();
    private readonly List<double> _stripesBuiltFor = new();
    private readonly Border _selectionFrame = new() { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(4), Height = StripHeight, IsHitTestVisible = false };
    private readonly Rectangle _notchTick = new() { Width = 2, Height = StripHeight + 8, IsHitTestVisible = false, Opacity = 0 };

    private readonly SolidColorBrush _accent = new(Colors.DodgerBlue);
    private readonly SolidColorBrush _white = new(Color.FromArgb(255, 245, 245, 245));
    private readonly SolidColorBrush _headBrush = new(Color.FromArgb(255, 245, 245, 245));
    private readonly SolidColorBrush _kept = new(Color.FromArgb(255, 56, 56, 56));
    private readonly SolidColorBrush _selectedFill = new(Color.FromArgb(255, 71, 71, 71));
    private readonly SolidColorBrush _removed = new(Color.FromArgb(255, 12, 12, 12));
    private readonly SolidColorBrush _removedEdge = new(Color.FromArgb(255, 44, 44, 44));
    private readonly SolidColorBrush _stripe = new(Color.FromArgb(255, 46, 46, 46));
    private readonly SolidColorBrush _track = new(Color.FromArgb(255, 62, 62, 62));
    private readonly SolidColorBrush _removedText = new(Color.FromArgb(255, 140, 140, 140));
    // Over the picture strip: kept sections are a light veil (the selected one lighter still), removed ones nearly solid
    private readonly SolidColorBrush _keptOver = new(Color.FromArgb(0x70, 0, 0, 0));
    private readonly SolidColorBrush _selectedOver = new(Color.FromArgb(0x14, 0, 0, 0));
    private readonly SolidColorBrush _removedOver = new(Color.FromArgb(0xE6, 12, 12, 12));
    private readonly SolidColorBrush _pillOver = new(Color.FromArgb(0xB0, 0, 0, 0));
    private readonly SolidColorBrush _clear = new(Colors.Transparent);
    private readonly SolidColorBrush _gapBrush = new(Colors.Black);

    private readonly Button _startHandle = EdgeHandle("Adjust section start"), _endHandle = EdgeHandle("Adjust section end");
    private readonly ScaleTransform _startBarScale = new() { CenterX = 5, CenterY = 18 }, _endBarScale = new() { CenterX = 5, CenterY = 18 };
    private Rectangle _played, _playLine, _playGrip;
    private readonly Canvas _playhead = new() { IsHitTestVisible = false };
    private readonly ScaleTransform _gripScale = new() { CenterX = GripWidth / 2, CenterY = GripHeight };
    private readonly ScaleTransform _lineScale = new() { CenterX = 1 };
    private readonly ScaleTransform _thumbScale = new() { CenterX = 7, CenterY = 7 };
    private Ellipse _thumb;
    private double _length, _time, _scrubTime, _scrubOrigin, _scrubSent, _shownX = double.NaN;
    private CutPlan _plan;
    private bool _editing, _hover, _scrubbing, _overPlayhead;
    private int _selected, _dragPiece = -1, _builtCount = -1, _hoverEdge = -1;
    private bool _dragStart;

    // How far the look of the playhead and of each handle is between resting (0), pointer over it (1) and being dragged (2)
    private sealed class StateAnim { public double Value, From, To; public long Start; public bool Animating; }
    private readonly StateAnim _headState = new(), _startState = new(), _endState = new();
    /// <summary>The seek bar's round dot: 0 hidden, 1 shown while the mouse is over the bar (it grows in from 60%).</summary>
    private readonly StateAnim _dotState = new();
    private int _dragMoves;
    private double _dragWorkMs, _dragMaxWorkMs, _dragMaxGapMs;
    private long _dragLastMove;

    private static readonly InputCursor GrabCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);
    private static readonly InputCursor EdgeCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
    private readonly Border _preview = new() { Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), IsHitTestVisible = false };
    private readonly Image _previewImage = new() { Stretch = Stretch.UniformToFill };
    private PreviewFrames _previews;

    // A dragged edge is drawn where the notch puts it (_dragVisX) while the cut itself sits on a keyframe (_dragSnap).
    private double _dragSnap = double.NaN, _dragVisX, _grabOffset;
    private bool _inNotch;
    // After release the edge settles from where it was drawn onto its keyframe
    private bool _settling;
    private double _settleFromX;
    private long _settleStart;
    // While a section edge is dragged or settling, the playhead rides on the handle (it used to step one keyframe at a
    // time behind it). Getting on and off the handle glides (HeadCatchMs) instead of jumping.
    private bool _headRiding, _headCatch;
    private double _headFromX;
    private long _headStart;
    private const double HeadCatchMs = 120;
    // The selection outline slides to a newly selected piece
    private int _frameIndex = -1;
    private bool _frameAnimating;
    private double _frameX, _frameW, _frameFromX, _frameFromW;
    private long _frameStart;
    private bool _rendering;
    // The handles glide with the selection outline when an edit moves them (I, O, undo, a split), not only on a drag
    private double _frameTargetX = double.NaN, _frameTargetW = double.NaN, _frameLayoutWidth, _hsShown = double.NaN, _heShown = double.NaN, _hsFrom, _heFrom;
    private bool _suppressGlide;

    // ---------- zoom (Thomas, 2026-12-09): the editing strip shows _viewStart.._viewStart+_viewSpan of the video ----------
    // The shown view eases toward the asked-for one every frame, so zooming and panning glide instead of jumping.
    private double _viewStart, _viewSpan = 1, _viewStartTo, _viewSpanTo = 1;
    private bool _viewAnimating, _autoPan, _overviewDragging, _overviewHover;
    private long _viewLast, _viewTouched, _autoPanLast;
    private double _pointerX, _overviewGrab, _overviewShown, _overviewFrom, _overviewTo;
    private long _overviewStart;
    private bool _overviewFading;
    private const double ViewEaseMs = 55, OverviewFadeMs = 160;
    /// <summary>The zoom Thomas asked for changed (1 = the whole video).</summary>
    public event Action<double> ZoomChanged;
    // The overview under the strip: the whole video, with the part on screen as a thumb that can be dragged
    private readonly Canvas _overview = new() { IsHitTestVisible = false, Opacity = 0 };
    private readonly Rectangle _overviewTrack = new() { Height = 4, RadiusX = 2, RadiusY = 2, IsHitTestVisible = false };
    private readonly Rectangle _overviewThumb = new() { Height = 4, RadiusX = 2, RadiusY = 2, IsHitTestVisible = false };
    private readonly Rectangle _overviewHead = new() { Width = 2, Height = 8, RadiusX = 1, RadiusY = 1, IsHitTestVisible = false };
    private readonly ScaleTransform _overviewThumbScale = new() { CenterY = 2 };
    private const double OverviewTop = LabelLane + StripTop + StripHeight + 3;

    // ---------- the picture strip: small frames along the editing strip, under the sections ----------
    private readonly Canvas _film = new() { IsHitTestVisible = false };
    private readonly Canvas _gapLayer = new() { IsHitTestVisible = false };
    private readonly List<Image> _tiles = new();
    private readonly List<Rectangle> _gaps = new();
    private readonly List<Border> _pills = new();
    private Microsoft.UI.Dispatching.DispatcherQueueTimer _filmTimer;
    private bool _filmHasFrames;
    private double _filmClipWidth = -1;
    private bool _hoverShown, _previewShown;

    // Snapping: while a handle is dragged, a ghost of where it started and ticks for the other places it can snap to.
    private readonly Canvas _snapLayer = new() { IsHitTestVisible = false };
    private readonly Border _ghost = new() { Width = 10, Height = 36, CornerRadius = new CornerRadius(3), Opacity = 0, IsHitTestVisible = false };
    private readonly List<Rectangle> _markPool = new();
    private readonly List<double> _targetX = new(), _targetTime = new();
    private readonly List<SnapKind> _targetKind = new();
    private readonly List<UIElement> _targetMark = new();
    private int _snapIndex = -1;
    // The handle glides when it takes hold of a target or lets go of one, instead of jumping
    private bool _gliding;
    private double _glideFrom, _dragDesiredX;
    private long _glideStart;

    /// <summary>Off when Windows animations are off: the notch still works, nothing slides.</summary>
    public bool AnimationsEnabled
    {
        get => _animations;
        set
        {
            _animations = value;
            _notchTick.OpacityTransition = Fade();
            _ghost.OpacityTransition = Fade();
            foreach (var mark in _markPool) mark.OpacityTransition = Fade();
            foreach (var tile in _tiles) tile.OpacityTransition = TileFade();
            foreach (var box in _boxes) box.BackgroundTransition = BoxFade();
        }
    }
    private bool _animations = true;

    private ScalarTransition Fade() => _animations ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(100) } : null;
    private ScalarTransition TileFade() => _animations ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(220) } : null;
    private BrushTransition BoxFade() => _animations ? new BrushTransition { Duration = TimeSpan.FromMilliseconds(167) } : null;

    /// <summary>Snapping on: the handle holds on its starting spot, the playhead, the video's ends and keyframes. Off: it follows the pointer freely.</summary>
    public bool SnapEnabled { get; set; } = true;

    /// <summary>Where the track line sits, measured from the top of the bar. The editing strip grows out of it.</summary>
    public double PlaybackHeight => LabelLane + NormalBar;
    public double PlaybackCenter => LabelLane + NormalBar / 2;
    public double TrackCenter => _editing ? LabelLane + StripTop + StripHeight / 2 : PlaybackCenter;

    /// <summary>Still frames shown above the bar while hovering or dragging.</summary>
    public PreviewFrames Previews
    {
        get => _previews;
        set
        {
            _previews = value;
            if (value == null) _previewRetry?.Stop();
            if (value == null) { _preview.Visibility = Visibility.Collapsed; _previewShown = false; }
            QueueRefresh();
        }
    }

    /// <summary>A drag began: the playhead or a section edge. The window pauses the video until it ends.</summary>
    public event Action DragStarted;
    /// <summary>The drag is now at this time. True asks for the exact frame (a click); false leaves it to the window.</summary>
    public event Action<double, bool> DragMoved;
    /// <summary>The drag ended (or was cancelled) and the video belongs at this time.</summary>
    public event Action<double> DragEnded;
    public event Action EdgeCommitted;
    public event Action SelectionChanged;

    public Timeline()
    {
        if (Application.Current.Resources.TryGetValue("SystemAccentColor", out var c) && c is Color color) _accent.Color = color;
        _hoverText.Foreground = _white;
        _hoverText.MaxWidth = 260;
        _hoverText.TextTrimming = TextTrimming.CharacterEllipsis;

        _hoverBox.Background = new SolidColorBrush(Color.FromArgb(255, 45, 45, 45));
        _hoverBox.Child = _hoverText;
        _preview.Child = _previewImage;
        _preview.Background = new SolidColorBrush(Color.FromArgb(255, 32, 32, 32));
        _preview.BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 255, 255, 255));
        _pieceLayer.RenderTransform = new ScaleTransform { CenterY = LabelLane + StripTop + StripHeight / 2 };
        _selectionFrame.BorderBrush = _accent;
        _notchTick.Fill = _white;
        // The ghost of a handle: the same bar, in the accent colour, faint
        _ghost.Background = _accent;
        _snapLayer.Children.Add(_ghost);
        for (int i = 0; i < MaxMarks; i++)
        {
            var mark = new Rectangle { Width = 2, Height = MarkHeight, RadiusX = 1, RadiusY = 1, Fill = _white, Opacity = 0, IsHitTestVisible = false };
            Canvas.SetTop(mark, LabelLane + StripTop - 4);
            _markPool.Add(mark);
            _snapLayer.Children.Add(mark);
        }
        Canvas.SetTop(_ghost, LabelLane + 4);
        _overviewTrack.Fill = _track;
        _overviewThumb.Fill = new SolidColorBrush(Color.FromArgb(0xC8, 245, 245, 245));
        _overviewThumb.RenderTransform = _overviewThumbScale;
        _overviewHead.Fill = _accent;
        _overview.Children.Add(_overviewTrack); _overview.Children.Add(_overviewThumb); _overview.Children.Add(_overviewHead);
        Canvas.SetTop(_overviewTrack, OverviewTop); Canvas.SetTop(_overviewThumb, OverviewTop); Canvas.SetTop(_overviewHead, OverviewTop - 2);
        _hoverBox.RenderTransform = new TranslateTransform();
        _preview.RenderTransform = new TranslateTransform();
        AnimationsEnabled = true;
        Typography.SetNumeralAlignment(_hoverText, FontNumeralAlignment.Tabular);
        foreach (var handle in new[] { _startHandle, _endHandle })
        {
            var bar = (Border)handle.Content;
            bar.Background = _accent;
            bar.RenderTransform = ReferenceEquals(handle, _startHandle) ? _startBarScale : _endBarScale;
        }
        // Controls remain attached throughout a gesture. Only the non-interactive piece layer changes.
        _normalTrack = new Rectangle { Height = 4, RadiusX = 2, RadiusY = 2, Fill = _track };
        _played = new Rectangle { Height = 4, RadiusX = 2, RadiusY = 2, Fill = _accent };
        _thumb = new Ellipse { Width = 14, Height = 14, Fill = _accent, Stroke = _white, StrokeThickness = 2, RenderTransform = _thumbScale, Opacity = 0 };
        // The playhead is one group placed at its time: the line, and a grip on top that sits just above the strip
        _playLine = new Rectangle { Width = 2, Height = EditBar, RadiusX = 1, RadiusY = 1, Fill = _headBrush, RenderTransform = _lineScale };
        _playGrip = new Rectangle { Width = GripWidth, Height = GripHeight, RadiusX = 3, RadiusY = 3, Fill = _headBrush, RenderTransform = _gripScale };
        Canvas.SetLeft(_playLine, -1); Canvas.SetTop(_playLine, LabelLane);
        Canvas.SetLeft(_playGrip, -GripWidth / 2); Canvas.SetTop(_playGrip, LabelLane + StripTop - GripHeight - 1);
        _playhead.Children.Add(_playLine); _playhead.Children.Add(_playGrip);
        foreach (var element in new UIElement[] { _normalTrack, _played, _chapterTicks, _thumb, _pieceLayer, _labelLayer, _snapLayer, _notchTick, _startHandle, _endHandle, _playhead, _overview, _hoverBox, _preview }) _canvas.Children.Add(element);
        Content = _canvas;
        IsTabStop = true;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Height = LabelLane + NormalBar;
        AutomationProperties.SetName(this, "Video timeline");
        _canvas.SizeChanged += (_, _) => { Refresh(); DrawChapterTicks(); };
        _canvas.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnPressed), true);
        _canvas.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnMoved), true);
        _canvas.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnReleased), true);
        _canvas.PointerCanceled += (_, _) => EndDrag(false);
        _canvas.PointerWheelChanged += OnWheel;
        _canvas.PointerCaptureLost += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, _canvas)) return;
            if (IsDragging) App.Event("edit.capture_lost", "Canvas capture lost; rolling back gesture");
            EndDrag(false);
        };
        _canvas.PointerEntered += (_, _) => { _hover = true; UpdateCursorShapes(); };
        _canvas.PointerExited += (_, _) =>
        {
            if (IsDragging) return;
            _hover = false;
            _overPlayhead = false;
            _hoverEdge = -1;
            SetPlayheadState();
            SetHandleStates();
            HideHover();
            SetOverviewHover(false);
            ProtectedCursor = null;
            UpdateCursorShapes();
        };
    }

    private static ControlTemplate _handleTemplate;

    /// <summary>A slim accent bar with a grip line, inside a wider invisible hit area. Focusable, so Left and Right move it.</summary>
    private static Button EdgeHandle(string name)
    {
        _handleTemplate ??= (ControlTemplate)XamlReader.Load(
            "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'>" +
            "<Grid Background='Transparent'><ContentPresenter Content='{TemplateBinding Content}' HorizontalAlignment='Center' VerticalAlignment='Center' /></Grid>" +
            "</ControlTemplate>");
        var bar = new Border
        {
            Width = 10, Height = 36, CornerRadius = new CornerRadius(3), IsHitTestVisible = false,
            Child = new Rectangle { Width = 2, Height = 14, RadiusX = 1, RadiusY = 1, Fill = new SolidColorBrush(Color.FromArgb(230, 245, 245, 245)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var button = new Button { Template = _handleTemplate, Width = HandleWidth, Height = 36, MinWidth = 0, Padding = new Thickness(0), Content = bar, UseSystemFocusVisuals = true };
        button.IsEnabledChanged += (_, _) => bar.Opacity = button.IsEnabled ? 1 : 0.4;
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetHelpText(button, "Use the Left and Right arrow keys to move this handle.");
        return button;
    }

    public bool IsDragging => _scrubbing || _dragPiece >= 0;
    public double Length { get => _length; set { double length = Math.Max(0, value); if (_length == length) return; _length = length; ResetView(); Refresh(); DrawChapterTicks(); } }
    public double Time { get => _time; set { if (_scrubbing) return; _time = Math.Clamp(value, 0, _length); KeepPlayheadInView(); UpdateCursorShapes(); } }
    public bool IsEditing
    {
        get => _editing;
        set
        {
            if (_editing == value) return;
            EndDrag(false);
            StopMotion();
            _hoverBox.Visibility = Visibility.Collapsed;
            _editing = value;
            ResetView();
            Height = LabelLane + (value ? EditBar : NormalBar);
            Refresh();
            DrawChapterTicks();
        }
    }
    public CutPlan Plan
    {
        get => _plan;
        set
        {
            EndDrag(false);
            StopMotion();
            if (_plan != null) _plan.Changed -= OnPlanChanged;
            _plan = value;
            _selected = 0;
            if (_plan != null) _plan.Changed += OnPlanChanged;
            Refresh();
        }
    }
    public int SelectedIndex
    {
        get => Math.Clamp(_selected, 0, Math.Max(0, (_plan?.PieceCount ?? 1) - 1));
        set
        {
            int selected = Math.Clamp(value, 0, Math.Max(0, (_plan?.PieceCount ?? 1) - 1));
            if (_selected == selected) return;
            _selected = selected;
            Refresh();
            SelectionChanged?.Invoke();
        }
    }

    private void OnPlanChanged() => QueueRefresh();

    private void QueueRefresh()
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        DispatcherQueue.TryEnqueue(() => { _refreshQueued = false; Refresh(); });
    }

    private double Width_ => Math.Max(1, _canvas.ActualWidth);
    // Leave room for both outer handles inside the window.
    private double Inset => _editing ? HandleWidth / 2 : 7;
    private double TrackWidth => Math.Max(1, Width_ - Inset * 2);
    /// <summary>Where a time is drawn. Zoomed, a time outside the view lands outside the track (callers clamp what they draw).</summary>
    private double XOf(double seconds)
    {
        if (_length <= 0) return Inset;
        if (!Zoomed) return Inset + Math.Clamp(seconds / _length, 0, 1) * TrackWidth;
        return Inset + (seconds - _viewStart) / Math.Max(1e-9, _viewSpan) * TrackWidth;
    }
    private double TimeAt(double x)
    {
        if (_length <= 0) return 0;
        if (!Zoomed) return Math.Clamp((x - Inset) / TrackWidth, 0, 1) * _length;
        return Math.Clamp(_viewStart + Math.Clamp((x - Inset) / TrackWidth, 0, 1) * _viewSpan, 0, _length);
    }
    private double ClampX(double x) => Math.Clamp(x, Inset, Inset + TrackWidth);
    private bool InTrack(double x) => x >= Inset - 0.5 && x <= Inset + TrackWidth + 0.5;
    /// <summary>Zoomed in, or still gliding back out: the strip shows only part of the video.</summary>
    private bool Zoomed => _editing && _length > 0 && (_viewSpan < _length - 1e-6 || _viewSpanTo < _length - 1e-6 || _viewStart > 1e-6);
    /// <summary>Where an edge is drawn: the dragged (or settling) edge follows the notch, every other edge its time.</summary>
    private double XDraw(double seconds) => !double.IsNaN(_dragSnap) && Math.Abs(seconds - _dragSnap) < 1e-6 ? _dragVisX : XOf(seconds);

    public IReadOnlyList<MediaChapter> Chapters
    {
        get => _chapters;
        set
        {
            _chapters = value;
            _hoverBox.Visibility = Visibility.Collapsed; _hoverShown = false;
            DrawChapterTicks();
        }
    }

    private int _tickFade;

    private void DrawChapterTicks()
    {
        bool hadTicks = _chapterTicks.Children.Count > 0;
        _chapterTicks.Children.Clear();
        if (_editing || _length <= 0 || _canvas.ActualWidth <= Inset * 2 || _chapters.Count == 0) return;
        // Chapter marks arriving with a clip's details fade in (200 ms) instead of popping onto the bar
        if (!hadTicks && AnimationsEnabled)
        {
            int token = ++_tickFade;
            _chapterTicks.Opacity = 0;
            Motion.Drive(200, p => _chapterTicks.Opacity = 0.88 * p, () => _chapterTicks.Opacity = 0.88, () => token == _tickFade);
        }
        // Canvas placement keeps the ticks aligned with the thumb without adding pointer targets.
        foreach (var chapter in _chapters)
        {
            if (chapter.Start >= _length) continue;
            double x = XOf(chapter.Start);
            var tick = new Rectangle { Width = 2, Height = 8, RadiusX = 1, RadiusY = 1, Fill = _white };
            Canvas.SetLeft(tick, x - 1);
            Canvas.SetTop(tick, TrackCenter - 4);
            _chapterTicks.Children.Add(tick);
        }

    }

    internal void CheckChapterTicks(int expected)
    {
        if (!_editing && _canvas.ActualWidth <= Inset * 2)
            throw new InvalidOperationException("Timeline has not been laid out.");
        if (_chapterTicks.Children.Count != expected || _chapterTicks.IsHitTestVisible)
            throw new InvalidOperationException("Wrong count or hit testing for chapter ticks.");
        if (expected == 0) return;
        var chapter = _chapters[expected - 1];
        var tick = _chapterTicks.Children[expected - 1];
        double x = XOf(chapter.Start);
        if (Math.Abs(Canvas.GetLeft(tick) + 1 - x) > 0.01 || ChapterAtPointer(x) != chapter.Title)
            throw new InvalidOperationException("Chapter position or hover title did not match.");
        if (ChapterAtPointer(-100) != null)
            throw new InvalidOperationException("Timeline incorrectly reported a title away from a mark.");
        ShowHover(x, chapter.Start, preview: false, chapter: ChapterAtPointer(x));
        if (_hoverText.Text != chapter.Title) throw new InvalidOperationException("Hover text did not show the chapter title.");
        ShowHover(x, chapter.Start, preview: false);
        if (_hoverText.Text != MediaFolder.FormatTime(chapter.Start))
            throw new InvalidOperationException("Scrubbing tooltip did not use the normal time.");
        _hoverBox.Visibility = Visibility.Collapsed; _hoverShown = false;
    }

    private string ChapterAtPointer(double x)
    {
        if (_editing) return null;
        string title = null;
        double closest = 5;
        foreach (var chapter in _chapters)
        {
            if (chapter.Start >= _length) continue;
            double distance = Math.Abs(XOf(chapter.Start) - x);
            if (distance > closest) continue;
            closest = distance;
            title = chapter.Title;
        }
        return title;
    }

    private void Refresh()
    {
        if (_refreshing) { QueueRefresh(); return; }
        _refreshing = true;
        try { RefreshCore(); }
        finally { _refreshing = false; }
    }

    private void RefreshCore()
    {
        if (_canvas.ActualWidth < 2) return;
        long now = Stopwatch.GetTimestamp();
        if (_settling)
        {
            double p = Stopwatch.GetElapsedTime(_settleStart, now).TotalMilliseconds / SettleMs;
            if (p >= 1 || double.IsNaN(_dragSnap)) { _settling = false; _dragSnap = double.NaN; }
            else _dragVisX = _settleFromX + (XOf(_dragSnap) - _settleFromX) * Motion.EaseOut(p);
        }
        // Snapshot count and pieces together, before XAML changes can raise another input/layout event.
        var plan = _plan;
        var pieces = plan?.Pieces;
        bool edit = _editing && plan != null && _length > 0;
        int count = edit ? pieces.Count : 0;
        int selectedIndex = Math.Clamp(_selected, 0, Math.Max(0, count - 1));
        _selected = selectedIndex;
        if (_builtCount != count)
        {
            _pieceLayer.Children.Clear(); _labelLayer.Children.Clear();
            _boxes.Clear(); _labels.Clear(); _labelHosts.Clear(); _labelFade.Clear(); _labelLevel.Clear(); _stripes.Clear(); _stripesBuiltFor.Clear();
            _builtCount = count;
            _pills.Clear(); _gaps.Clear(); _gapLayer.Children.Clear();
            // The picture strip sits under the sections, and the gaps between sections are drawn over it
            _pieceLayer.Children.Add(_film);
            _pieceLayer.Children.Add(_gapLayer);
            for (int i = 0; i < count; i++)
            {
                var label = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                Typography.SetNumeralAlignment(label, FontNumeralAlignment.Tabular);
                // Over pictures the label sits on a small dark pill so it stays readable
                var pill = new Border { CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 0, 5, 1), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = label, IsHitTestVisible = false };
                var stripes = new Microsoft.UI.Xaml.Shapes.Path { Stroke = _stripe, StrokeThickness = 1, IsHitTestVisible = false };
                var content = new Grid { IsHitTestVisible = false }; content.Children.Add(stripes);
                var box = new Border { Height = StripHeight, CornerRadius = new CornerRadius(4), Child = content, IsHitTestVisible = false, BackgroundTransition = BoxFade() };
                var host = new Grid { Height = StripHeight, IsHitTestVisible = false }; host.Children.Add(pill);
                _boxes.Add(box); _labels.Add(label); _pills.Add(pill); _labelHosts.Add(host); _labelFade.Add(-1); _labelLevel.Add(-1);
                _stripes.Add(stripes); _stripesBuiltFor.Add(-1);
                _pieceLayer.Children.Add(box); _labelLayer.Children.Add(host);
                if (i < count - 1)
                {
                    var gap = new Rectangle { Width = PieceGap, Height = StripHeight, Fill = _gapBrush, IsHitTestVisible = false };
                    Canvas.SetTop(gap, LabelLane + StripTop);
                    _gaps.Add(gap); _gapLayer.Children.Add(gap);
                }
            }
            if (count > 0) _pieceLayer.Children.Add(_selectionFrame);
        }
        foreach (var element in new UIElement[] { _normalTrack, _played }) element.Visibility = edit && !_holdNormal ? Visibility.Collapsed : Visibility.Visible;
        _thumb.Visibility = edit ? Visibility.Collapsed : Visibility.Visible;
        foreach (var element in new UIElement[] { _pieceLayer, _labelLayer, _snapLayer, _playhead, _startHandle, _endHandle, _overview }) element.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
        _normalTrack.Width = ThinWidth;
        // On the track line of whichever bar is showing, so the thin bar can cross-fade with the strip while Trim opens or closes
        Canvas.SetLeft(_normalTrack, ThinInset); Canvas.SetTop(_normalTrack, TrackCenter - 2);
        Canvas.SetLeft(_played, ThinInset); Canvas.SetTop(_played, TrackCenter - 2);
        Canvas.SetTop(_thumb, LabelLane + 3);
        Canvas.SetTop(_notchTick, LabelLane + StripTop - 4);
        if (edit)
        {
            bool film = UpdateFilm();
            double selectedX = 0, selectedW = 0;
            for (int i = 0; i < count; i++)
            {
                var piece = pieces[i]; var box = _boxes[i];
                // Zoomed, a section can be partly or wholly outside the view: draw only the part on the track
                double rawX = XDraw(piece.Start), rawEnd = XDraw(piece.End) - (i == count - 1 ? 0 : PieceGap);
                double x = ClampX(rawX), w = Math.Max(0, ClampX(rawEnd) - x);
                var shown = w >= 0.5 ? Visibility.Visible : Visibility.Collapsed;
                box.Visibility = _labelHosts[i].Visibility = shown;
                w = Math.Max(1, w);
                box.Width = w;
                box.Background = !piece.Keep ? (film ? _removedOver : _removed) : i == selectedIndex ? (film ? _selectedOver : _selectedFill) : (film ? _keptOver : _kept);
                box.BorderBrush = piece.Keep ? null : _removedEdge;
                box.BorderThickness = new Thickness(piece.Keep ? 0 : 1);
                // Inside a section the rounded corners only belong at its real ends, not where the view cuts it
                double leftR = rawX >= Inset - 0.5 ? 4 : 0, rightR = rawEnd <= Inset + TrackWidth + 0.5 ? 4 : 0;
                box.CornerRadius = new CornerRadius(leftR, rightR, rightR, leftR);
                Canvas.SetLeft(box, x); Canvas.SetTop(box, LabelLane + StripTop);
                var host = _labelHosts[i];
                host.Width = w;
                Canvas.SetLeft(host, x); Canvas.SetTop(host, LabelLane + StripTop);
                _pills[i].MaxWidth = Math.Max(0, w - 8);
                _pills[i].Background = film && _labels[i].Text.Length > 0 ? _pillOver : _clear;
                if (i == selectedIndex) { selectedX = x; selectedW = w; }
                if (i < _gaps.Count)
                {
                    double gx = XDraw(piece.End) - PieceGap;
                    _gaps[i].Visibility = gx >= Inset && gx + PieceGap <= Inset + TrackWidth ? Visibility.Visible : Visibility.Collapsed;
                    Canvas.SetLeft(_gaps[i], gx);
                }

                var stripes = _stripes[i];
                if (piece.Keep) stripes.Visibility = Visibility.Collapsed;
                else
                {
                    // Diagonal stripes drawn once for the full width, cut to the piece by a clip
                    if (_stripesBuiltFor[i] != Width_) { stripes.Data = StripeGeometry(Width_, StripHeight); _stripesBuiltFor[i] = Width_; }
                    stripes.Clip = new RectangleGeometry { Rect = new Rect(0, 0, w, StripHeight) };
                    stripes.Visibility = Visibility.Visible;
                }
                SetLabel(i, piece.Keep, w, piece.Length, now);
                _labels[i].Foreground = piece.Keep ? _white : _removedText;
            }
            double eased = PlaceSelectionFrame(selectedIndex, selectedX, selectedW, now);

            var selected = pieces[selectedIndex];
            _startHandle.IsEnabled = _endHandle.IsEnabled = true;
            // The handles glide with the selection outline after an edit made by a key or a button
            double sTarget = XDraw(selected.Start), eTarget = XDraw(selected.End);
            double sx = _frameAnimating && !double.IsNaN(_hsShown) ? _hsFrom + (sTarget - _hsFrom) * eased : sTarget;
            double ex = _frameAnimating && !double.IsNaN(_heShown) ? _heFrom + (eTarget - _heFrom) * eased : eTarget;
            _hsShown = sx; _heShown = ex;
            _startHandle.Visibility = InTrack(sx) ? Visibility.Visible : Visibility.Collapsed;
            _endHandle.Visibility = InTrack(ex) ? Visibility.Visible : Visibility.Collapsed;
            Canvas.SetLeft(_startHandle, sx - HandleWidth / 2);
            Canvas.SetLeft(_endHandle, ex - HandleWidth / 2);
            Canvas.SetTop(_startHandle, LabelLane + 4); Canvas.SetTop(_endHandle, LabelLane + 4);
            PlaceOverview();
        }
        else { _frameIndex = -1; _hsShown = _heShown = double.NaN; }
        UpdateCursorShapes();
    }

    // ---------- the picture strip ----------

    /// <summary>
    /// Lays the picture strip along the track: one small frame per tile, taken from the seek bar's preview frames at the
    /// time under the tile's centre (so zooming in shows the frames for the part on screen). Tiles fade in as their frames
    /// are written. True once any tile has a picture; until then the sections keep their plain look.
    /// </summary>
    private bool UpdateFilm()
    {
        var previews = _previews;
        double aspect = Math.Clamp(previews?.Aspect ?? 16.0 / 9, 1, 2.4);
        double tileW = Math.Round(StripHeight * aspect);
        int n = previews == null ? 0 : (int)Math.Ceiling(TrackWidth / tileW);
        while (_tiles.Count < n)
        {
            var tile = new Image { Stretch = Stretch.UniformToFill, Height = StripHeight, Opacity = 0, IsHitTestVisible = false, OpacityTransition = TileFade() };
            Canvas.SetTop(tile, LabelLane + StripTop);
            _tiles.Add(tile); _film.Children.Add(tile);
        }
        while (_tiles.Count > n) { _film.Children.Remove(_tiles[^1]); _tiles.RemoveAt(_tiles.Count - 1); }
        if (Math.Abs(_filmClipWidth - TrackWidth) > 0.5)
        {
            _filmClipWidth = TrackWidth;
            _film.Clip = new RectangleGeometry { Rect = new Rect(Inset, LabelLane + StripTop, TrackWidth, StripHeight) };
        }
        bool any = false, missing = false;
        for (int i = 0; i < _tiles.Count; i++)
        {
            var tile = _tiles[i];
            tile.Width = tileW;
            Canvas.SetLeft(tile, Inset + i * tileW);
            var frame = previews.FrameAt(TimeAt(Inset + (i + 0.5) * tileW));
            if (!ReferenceEquals(tile.Source, frame)) tile.Source = frame;
            tile.Opacity = frame != null ? 1 : 0;
            if (frame != null) any = true; else missing = true;
        }
        _filmHasFrames = any;
        // Frames are still being written: look again shortly, until every tile has one
        if (missing && _editing)
        {
            if (_filmTimer == null)
            {
                _filmTimer = DispatcherQueue.CreateTimer();
                _filmTimer.Interval = TimeSpan.FromMilliseconds(300);
                _filmTimer.Tick += (_, _) => { if (_editing && _previews != null) QueueRefresh(); else _filmTimer.Stop(); };
            }
            if (!_filmTimer.IsRunning) _filmTimer.Start();
        }
        else _filmTimer?.Stop();
        return any;
    }

    // ---------- zoom ----------

    /// <summary>Test only: the view, the picture strip and the overview, for the log.</summary>
    internal string Describe() =>
        $"zoom={Zoom:0.00}; view={_viewStart:0.00}+{_viewSpan:0.00}; target={_viewStartTo:0.00}+{_viewSpanTo:0.00}; tiles={_tiles.Count}; " +
        $"filled={_tiles.Count(t => t.Source != null)}; film={_filmHasFrames}; overview={_overview.Opacity:0.00}; head={(_playhead.Visibility == Visibility.Visible ? "shown" : "hidden")}; " +
        $"start={(_startHandle.Visibility == Visibility.Visible ? Canvas.GetLeft(_startHandle).ToString("0") : "hidden")}; end={(_endHandle.Visibility == Visibility.Visible ? Canvas.GetLeft(_endHandle).ToString("0") : "hidden")}; width={Width_:0}";

    /// <summary>How far in Thomas has zoomed (1 = the whole video on the strip).</summary>
    public double Zoom => _length <= 0 ? 1 : _length / Math.Max(1e-9, _viewSpanTo);

    /// <summary>The deepest zoom: about two seconds across the strip, never more than 400 times.</summary>
    public double MaxZoom => _length <= 0 ? 1 : Math.Clamp(_length / 2, 1, 400);

    private void ResetView()
    {
        _viewStart = _viewStartTo = 0;
        _viewSpan = _viewSpanTo = Math.Max(_length, 1e-6);
        _viewAnimating = false;
        _autoPan = false;
        _overviewDragging = false;
        _overviewShown = _overviewTo = 0;
        _overviewFading = false;
        _overview.Opacity = 0;
        ZoomChanged?.Invoke(1);
    }

    /// <summary>Asks for a new view; it glides there (or jumps without Windows animations).</summary>
    private void SetView(double start, double span, bool animate, bool byThomas)
    {
        if (!_editing || _length <= 0) return;
        span = Math.Clamp(span, _length / MaxZoom, _length);
        start = Math.Clamp(start, 0, Math.Max(0, _length - span));
        bool changed = Math.Abs(start - _viewStartTo) > 1e-9 || Math.Abs(span - _viewSpanTo) > 1e-9;
        _viewStartTo = start; _viewSpanTo = span;
        if (byThomas) _viewTouched = Stopwatch.GetTimestamp();
        if (!animate || !AnimationsEnabled)
        {
            _viewStart = start; _viewSpan = span; _viewAnimating = false;
            ViewMoved();
        }
        else if (changed && !_viewAnimating)
        {
            _viewAnimating = true; _viewLast = Stopwatch.GetTimestamp();
            StartRendering();
        }
        FadeOverview(span < _length - 1e-6);
        if (changed) ZoomChanged?.Invoke(Zoom);
    }

    /// <summary>Zooms by a factor around a spot on the strip (the pointer), or around the playhead when it is on screen.</summary>
    public void ZoomBy(double factor, double? anchorX = null)
    {
        if (!_editing || _length <= 0 || factor <= 0) return;
        double headFrac = (_time - _viewStartTo) / _viewSpanTo;
        double frac = anchorX.HasValue ? Math.Clamp((anchorX.Value - Inset) / TrackWidth, 0, 1)
            : headFrac >= 0 && headFrac <= 1 ? headFrac : 0.5;
        double anchorTime = _viewStartTo + frac * _viewSpanTo;
        double span = Math.Clamp(_viewSpanTo / factor, _length / MaxZoom, _length);
        SetView(anchorTime - frac * span, span, animate: true, byThomas: true);
    }

    /// <summary>The zoom slider: a zoom level, kept around the playhead.</summary>
    public void SetZoom(double zoom) => ZoomBy(Math.Clamp(zoom, 1, MaxZoom) / Zoom);

    /// <summary>Back to the whole video.</summary>
    public void ZoomToFit() => SetView(0, _length, animate: true, byThomas: true);

    /// <summary>
    /// While playing (or after a jump by key), a zoomed strip keeps the playhead in view: when it reaches the right edge the
    /// view pages on so the playhead sits near the left. Not while Thomas is dragging or has just moved the view himself.
    /// </summary>
    private void KeepPlayheadInView()
    {
        if (!_editing || _viewSpanTo >= _length - 1e-6 || IsDragging || _overviewDragging) return;
        if (Stopwatch.GetElapsedTime(_viewTouched).TotalMilliseconds < 1500) return;
        double end = _viewStartTo + _viewSpanTo;
        if (_time >= _viewStartTo && _time <= end - _viewSpanTo * 0.02) return;
        SetView(_time - _viewSpanTo * 0.1, _viewSpanTo, animate: true, byThomas: false);
    }

    /// <summary>The view changed: everything on the strip moves with it, snap marks included.</summary>
    private void ViewMoved()
    {
        for (int i = 0; i < _targetX.Count; i++)
        {
            double x = XOf(_targetTime[i]);
            _targetX[i] = x;
            var mark = _targetMark[i];
            if (ReferenceEquals(mark, _ghost)) Canvas.SetLeft(_ghost, x - _ghost.Width / 2); else Canvas.SetLeft(mark, x - 1);
            mark.Visibility = InTrack(x) ? Visibility.Visible : Visibility.Collapsed;
        }
        _suppressGlide = true;
        try { Refresh(); }
        finally { _suppressGlide = false; }
    }

    private void StepView(long now)
    {
        if (!_viewAnimating) return;
        double dt = Math.Clamp(Stopwatch.GetElapsedTime(_viewLast, now).TotalMilliseconds, 0, 100);
        _viewLast = now;
        double k = 1 - Math.Exp(-dt / ViewEaseMs);
        _viewStart += (_viewStartTo - _viewStart) * k;
        _viewSpan += (_viewSpanTo - _viewSpan) * k;
        // Done once nothing would move by more than a tenth of a pixel
        double px = TrackWidth / Math.Max(1e-9, _viewSpanTo);
        if (Math.Abs(_viewStart - _viewStartTo) * px < 0.1 && Math.Abs(_viewSpan - _viewSpanTo) * px < 0.1)
        {
            _viewStart = _viewStartTo; _viewSpan = _viewSpanTo; _viewAnimating = false;
        }
        ViewMoved();
    }

    /// <summary>While a drag goes past either end of a zoomed strip, the view slides that way (faster the further out).</summary>
    private void StepAutoPan(long now)
    {
        if (!_autoPan) return;
        double dt = Math.Clamp(Stopwatch.GetElapsedTime(_autoPanLast, now).TotalMilliseconds, 0, 50);
        _autoPanLast = now;
        double over = _pointerX < Inset ? _pointerX - Inset : _pointerX > Inset + TrackWidth ? _pointerX - (Inset + TrackWidth) : 0;
        if (!IsDragging || !Zoomed || over == 0) { _autoPan = false; return; }
        double pxPerSecond = Math.Sign(over) * Math.Clamp(Math.Abs(over), 6, 90) * 10;
        double start = Math.Clamp(_viewStart + pxPerSecond * dt / 1000 / TrackWidth * _viewSpan, 0, Math.Max(0, _length - _viewSpan));
        if (Math.Abs(start - _viewStart) < 1e-9) return;
        _viewStart = _viewStartTo = start; _viewAnimating = false; _viewTouched = Stopwatch.GetTimestamp();
        ViewMoved();
        if (_dragPiece >= 0) MoveEdge(_pointerX); else if (_scrubbing) ScrubToPointer(_pointerX);
        ZoomChanged?.Invoke(Zoom);
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        if (!_editing || _length <= 0 || IsDragging) return;
        var point = e.GetCurrentPoint(_canvas);
        int delta = point.Properties.MouseWheelDelta;
        bool sideways = point.Properties.IsHorizontalMouseWheel;
        bool ctrl = (e.KeyModifiers & VirtualKeyModifiers.Control) != 0;
        if (ctrl && !sideways) ZoomBy(Math.Pow(1.25, delta / 120.0), point.Position.X);
        else if (_viewSpanTo < _length - 1e-6)
            SetView(_viewStartTo + _viewSpanTo * 0.12 * (delta / 120.0) * (sideways ? 1 : -1), _viewSpanTo, animate: true, byThomas: true);
        else return;
        e.Handled = true;
    }

    // ---------- the overview under a zoomed strip ----------

    private double OverviewX(double seconds) => Inset + (_length <= 0 ? 0 : Math.Clamp(seconds / _length, 0, 1)) * TrackWidth;

    private void PlaceOverview()
    {
        if (_length <= 0) return;
        _overviewTrack.Width = TrackWidth;
        Canvas.SetLeft(_overviewTrack, Inset);
        double left = OverviewX(_viewStart), width = Math.Max(10, _viewSpan / _length * TrackWidth);
        left = Math.Clamp(left, Inset, Math.Max(Inset, Inset + TrackWidth - width));
        _overviewThumb.Width = width;
        Canvas.SetLeft(_overviewThumb, left);
        Canvas.SetLeft(_overviewHead, OverviewX(_time) - 1);
    }

    private void FadeOverview(bool show)
    {
        double to = show ? 1 : 0;
        if (to == _overviewTo) return;
        _overviewTo = to;
        if (!AnimationsEnabled) { _overviewShown = to; _overview.Opacity = to; _overviewFading = false; return; }
        _overviewFrom = _overviewShown; _overviewStart = Stopwatch.GetTimestamp(); _overviewFading = true;
        StartRendering();
    }

    private void StepOverviewFade(long now)
    {
        if (!_overviewFading) return;
        double p = Stopwatch.GetElapsedTime(_overviewStart, now).TotalMilliseconds / OverviewFadeMs;
        if (p >= 1) { _overviewShown = _overviewTo; _overviewFading = false; }
        else _overviewShown = _overviewFrom + (_overviewTo - _overviewFrom) * Motion.CubicOutAt(p);
        _overview.Opacity = _overviewShown;
    }

    private bool OverOverview(double y) => _editing && _viewSpanTo < _length - 1e-6 && y >= OverviewTop - 4;

    private void SetOverviewHover(bool on)
    {
        if (_overviewHover == on) return;
        _overviewHover = on;
        // The thumb thickens under the pointer, like a scroll bar does
        if (!AnimationsEnabled) { _overviewThumbScale.ScaleY = on ? 1.75 : 1; return; }
        double from = _overviewThumbScale.ScaleY, to = on ? 1.75 : 1;
        Motion.Drive(120, p => _overviewThumbScale.ScaleY = from + (to - from) * p, null, () => _overviewHover == on);
    }

    /// <summary>A press on the overview: on the thumb it is picked up; elsewhere the view glides to put that spot in the middle.</summary>
    private void BeginOverviewDrag(double x)
    {
        double left = Canvas.GetLeft(_overviewThumb), width = _overviewThumb.Width;
        _overviewGrab = x >= left - 2 && x <= left + width + 2 ? x - left : width / 2;
        _overviewDragging = true;
        SetOverviewHover(true);
        MoveOverview(x);
    }

    private void MoveOverview(double x)
    {
        double start = (x - _overviewGrab - Inset) / TrackWidth * _length;
        SetView(start, _viewSpanTo, animate: true, byThomas: true);
    }

    /// <summary>
    /// What a section's label says depends on how wide it is. A kept section shows its length; a removed one shows
    /// "Removed", then "Removed" with its length. A section keeps its wording a little longer than it took to appear,
    /// and a change of wording fades in instead of popping.
    /// </summary>
    private void SetLabel(int i, bool keep, double width, double length, long now)
    {
        var label = _labels[i];
        double[] steps = keep ? KeepSteps : RemovedSteps;
        int level = 0;
        for (int k = 0; k < steps.Length; k++)
            if (width >= steps[k] - (_labelLevel[i] > k ? 8 : 0)) level = k + 1;
        string time = MediaFolder.FormatTime(length);
        string text = keep ? (level >= 1 ? time : "") : level >= 2 ? "Removed " + time : level == 1 ? "Removed" : "";
        if (label.Text != text) label.Text = text;
        bool first = _labelFade[i] == -1;
        if (!first && level == _labelLevel[i]) return;
        _labelLevel[i] = level;
        var pill = _pills[i];
        if (first || !AnimationsEnabled || text.Length == 0) { _labelFade[i] = 0; pill.Opacity = 1; return; }
        _labelFade[i] = now; pill.Opacity = 0; _labelsFading = true;
        StartRendering();
    }

    private static readonly double[] KeepSteps = { 48 }, RemovedSteps = { 68, 112 };

    private static Geometry StripeGeometry(double width, double height)
    {
        var group = new GeometryGroup();
        for (double x = -height; x < width; x += StripeStep)
            group.Children.Add(new LineGeometry { StartPoint = new Point(x, height), EndPoint = new Point(x + height, 0) });
        return group;
    }

    /// <summary>
    /// The accent outline sits on the selected piece and slides when another piece is picked or an edit moves its edges
    /// (I, O, undo, a split; 167 ms ease-out). Not for drags (the handle already follows the pointer), zooming, panning
    /// or a window resize. Returns the eased progress (1 when not sliding), which the handles share.
    /// </summary>
    private double PlaceSelectionFrame(int index, double x, double w, long now)
    {
        bool moved = _frameIndex >= 0 && (index != _frameIndex || Math.Abs(x - _frameTargetX) > 1 || Math.Abs(w - _frameTargetW) > 1);
        bool layout = _suppressGlide || _viewAnimating || _autoPan || Math.Abs(Width_ - _frameLayoutWidth) > 0.5;
        if (moved && !layout && AnimationsEnabled && !IsDragging && !_settling && _frameW > 0)
        {
            _frameFromX = _frameX; _frameFromW = _frameW; _frameStart = now; _frameAnimating = true;
            _hsFrom = double.IsNaN(_hsShown) ? x : _hsShown; _heFrom = double.IsNaN(_heShown) ? x + w : _heShown;
            StartRendering();
        }
        else if (layout) _frameAnimating = false;
        _frameIndex = index; _frameTargetX = x; _frameTargetW = w; _frameLayoutWidth = Width_;
        double e = 1;
        if (_frameAnimating)
        {
            double p = Stopwatch.GetElapsedTime(_frameStart, now).TotalMilliseconds / FrameMs;
            if (p >= 1 || IsDragging) _frameAnimating = false;
            else { e = Motion.EaseOut(p); x = _frameFromX + (x - _frameFromX) * e; w = _frameFromW + (w - _frameFromW) * e; }
        }
        _frameX = x; _frameW = w;
        _selectionFrame.Width = Math.Max(4, w);
        _selectionFrame.Visibility = w >= 1 ? Visibility.Visible : Visibility.Collapsed;
        Canvas.SetLeft(_selectionFrame, x); Canvas.SetTop(_selectionFrame, LabelLane + StripTop);
        return e;
    }

    private void StartRendering()
    {
        if (_rendering) return;
        _rendering = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private void OnRendering(object sender, object e)
    {
        long now = Stopwatch.GetTimestamp();
        bool glided = _gliding;
        if (glided) _dragVisX = GlideX(now);
        bool viewMoving = _viewAnimating;
        StepView(now);
        StepAutoPan(now);
        StepOverviewFade(now);
        if (!viewMoving && (_settling || _frameAnimating || glided)) Refresh();
        else if (_headCatch) UpdateCursorShapes();
        StepStates(now);
        StepLabelFades(now);
        StepHoverFade(now);
        if (_settling || _frameAnimating || _gliding || _headCatch || _labelsFading || _headState.Animating || _startState.Animating || _endState.Animating
            || _viewAnimating || _autoPan || _overviewFading || _hoverFading) return;
        CompositionTarget.Rendering -= OnRendering;
        _rendering = false;
    }

    private void StepLabelFades(long now)
    {
        if (!_labelsFading) return;
        bool any = false;
        for (int i = 0; i < _labelFade.Count; i++)
        {
            long start = _labelFade[i];
            if (start <= 0) continue;
            double p = Stopwatch.GetElapsedTime(start, now).TotalMilliseconds / LabelFadeMs;
            if (p >= 1) { _labelFade[i] = 0; _pills[i].Opacity = 1; }
            else { _pills[i].Opacity = p; any = true; }
        }
        _labelsFading = any;
    }

    // ---------- how the playhead and the handles look: resting, pointer over, held ----------

    /// <summary>
    /// The playhead shows that it can be picked up: the grip grows a little under the pointer and a little more
    /// (with a thicker line, turning accent) while it is held. The handles do the same. 167 ms ease-out, picked up from
    /// wherever the last change left it, instant without Windows animations. A position is never animated: the playhead
    /// stays under the pointer.
    /// </summary>
    private void SetPlayheadState() => SetState(_headState, _scrubbing ? 2 : _overPlayhead ? 1 : 0);

    private void SetHandleStates()
    {
        SetState(_startState, _dragPiece >= 0 && _dragStart ? 2 : _hoverEdge == 0 && !_overPlayhead && _dragPiece < 0 ? 1 : 0);
        SetState(_endState, _dragPiece >= 0 && !_dragStart ? 2 : _hoverEdge == 1 && !_overPlayhead && _dragPiece < 0 ? 1 : 0);
    }

    private void SetState(StateAnim s, double target)
    {
        if (s.To == target) return;
        s.To = target;
        if (!AnimationsEnabled) { s.Value = target; s.Animating = false; ApplyStates(); return; }
        s.From = s.Value; s.Start = Stopwatch.GetTimestamp(); s.Animating = true;
        StartRendering();
    }

    private void StepStates(long now)
    {
        bool any = false;
        foreach (var s in new[] { _headState, _startState, _endState, _dotState })
        {
            if (!s.Animating) continue;
            double p = Stopwatch.GetElapsedTime(s.Start, now).TotalMilliseconds / StateMs;
            if (p >= 1) { s.Value = s.To; s.Animating = false; }
            else s.Value = s.From + (s.To - s.From) * Motion.EaseOut(p);
            any = true;
        }
        if (any) ApplyStates();
    }

    private void ApplyStates()
    {
        double over = Math.Min(_headState.Value, 1), held = Math.Max(_headState.Value - 1, 0);
        _gripScale.ScaleX = _gripScale.ScaleY = 1 + 0.2 * over + 0.1 * held;
        _lineScale.ScaleX = 1 + 0.5 * held;
        double dot = Math.Clamp(_dotState.Value, 0, 1);
        _thumbScale.ScaleX = _thumbScale.ScaleY = (0.6 + 0.4 * dot) * (1 + 0.15 * held);
        if (_thumb != null) _thumb.Opacity = dot;
        // The playhead turns to the accent colour while it is held
        var from = Color.FromArgb(255, 245, 245, 245); var to = _accent.Color;
        _headBrush.Color = Color.FromArgb(255, Mix(from.R, to.R, held), Mix(from.G, to.G, held), Mix(from.B, to.B, held));
        _startBarScale.ScaleX = 1 + 0.2 * Math.Min(_startState.Value, 1) + 0.1 * Math.Max(_startState.Value - 1, 0);
        _endBarScale.ScaleX = 1 + 0.2 * Math.Min(_endState.Value, 1) + 0.1 * Math.Max(_endState.Value - 1, 0);
    }

    private static byte Mix(byte a, byte b, double t) => (byte)Math.Round(a + (b - a) * Math.Clamp(t, 0, 1));

    private void StopMotion()
    {
        _settling = false; _frameAnimating = false; _dragSnap = double.NaN; _frameIndex = -1;
        _gliding = false;
        EndSnap();
        SetNotch(false, 0);
    }

    private void SetNotch(bool on, double x)
    {
        if (on == _inNotch && (!on || Math.Abs(Canvas.GetLeft(_notchTick) - (x - 1)) < 0.1)) return;
        _inNotch = on;
        if (on) Canvas.SetLeft(_notchTick, x - 1);
        _notchTick.Opacity = on ? 0.55 : 0;
    }

    /// <summary>Moves the played part, the thumb and the playhead to the current time. Cheap enough to call every frame.</summary>
    private void UpdateCursorShapes()
    {
        if (_played == null || _thumb == null) return;
        double x = XOf(_scrubbing ? _scrubTime : _time);
        bool riding = _editing && !_scrubbing && !double.IsNaN(_dragSnap) && (_dragPiece >= 0 || _settling);
        if (riding) x = _dragVisX;
        if (riding != _headRiding)
        {
            // Getting on or off the handle: glide from where the playhead is drawn now
            _headRiding = riding;
            if (AnimationsEnabled && !double.IsNaN(_shownX) && Math.Abs(x - _shownX) > 0.5)
            {
                _headCatch = true; _headFromX = _shownX; _headStart = Stopwatch.GetTimestamp();
                StartRendering();
            }
        }
        if (_scrubbing) _headCatch = false;
        if (_headCatch)
        {
            double p = Stopwatch.GetElapsedTime(_headStart).TotalMilliseconds / HeadCatchMs;
            if (p >= 1) _headCatch = false;
            else x = _headFromX + (x - _headFromX) * Motion.EaseOut(p);
        }
        if (double.IsNaN(_shownX) || Math.Abs(x - _shownX) >= 0.05)
        {
            _shownX = x;
            _played.Width = _editing ? ThinPlayedWidth : Math.Max(0, x - Inset);
            Canvas.SetLeft(_thumb, x - 7);
            Canvas.SetLeft(_playhead, x);
        }
        if (_editing)
        {
            // Zoomed, the playhead can be off screen; the overview's accent mark still shows where it is
            var headShown = InTrack(x) ? Visibility.Visible : Visibility.Collapsed;
            if (_playhead.Visibility != headShown && _plan != null) _playhead.Visibility = headShown;
            Canvas.SetLeft(_overviewHead, OverviewX(_scrubbing ? _scrubTime : _time) - 1);
        }
        SetState(_dotState, _hover || _scrubbing ? 1 : 0);
    }

    private int EdgeAt(double x)
    {
        if (!_editing || _plan == null) return -1;
        var p = _plan.Pieces[SelectedIndex];
        double a = Math.Abs(XOf(p.Start) - x), b = Math.Abs(XOf(p.End) - x);
        if (Math.Min(a, b) > HandleWidth / 2) return -1;
        return a <= b ? 0 : 1;
    }

    /// <summary>
    /// True where a press picks the playhead up instead of moving it. While editing, the grip above the strip
    /// always belongs to the playhead (even when it rests on a section edge); on the strip itself the line can
    /// be picked up unless a section handle is there. On the thin play bar it is the round thumb.
    /// </summary>
    private bool OverPlayhead(double x, double y)
    {
        if (_length <= 0) return false;
        double distance = Math.Abs(x - XOf(_time));
        if (!_editing || _plan == null) return y >= LabelLane && distance <= ThumbReach;
        if (y >= GripTop && y < LabelLane + StripTop) return distance <= GripReach;
        return y >= LabelLane && distance <= LineReach && EdgeAt(x) < 0;
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(_canvas);
        double x = pt.Position.X, y = pt.Position.Y;
        if (_length <= 0 || !pt.Properties.IsLeftButtonPressed || IsDragging || _overviewDragging) return;
        if (OverOverview(y))
        {
            BeginOverviewDrag(x);
            HideHover();
            _canvas.CapturePointer(e.Pointer);
            e.Handled = true;
            return;
        }
        bool grab = OverPlayhead(x, y);
        if (y < LabelLane && !grab) return;
        _settling = false; _dragSnap = double.NaN;
        _scrubOrigin = _time;
        int edge = grab ? -1 : EdgeAt(x);
        if (edge >= 0)
        {
            _dragPiece = SelectedIndex; _dragStart = edge == 0;
            var piece = _plan.Pieces[_dragPiece];
            double edgeTime = _dragStart ? piece.Start : piece.End;
            // Keep the grab point under the pointer, so the handle never jumps when the drag starts
            _grabOffset = x - XOf(edgeTime);
            _dragSnap = edgeTime; _dragVisX = _dragDesiredX = XOf(edgeTime);
            App.Event("edit.drag.start", $"section={_dragPiece}; start={_dragStart}; pieces={_plan.PieceCount}; snap={SnapEnabled}");
            _dragMoves = 0; _dragWorkMs = _dragMaxWorkMs = _dragMaxGapMs = 0; _dragLastMove = 0;
            _plan.BeginGesture();
            BeginSnap(edgeTime);
            DragStarted?.Invoke();
            // The playhead glides onto the handle now, so the picture goes there too (release lands there anyway)
            DragMoved?.Invoke(edgeTime, true);
        }
        else if (grab)
        {
            // Picked up: the playhead stays exactly where it is, and the spot that was grabbed stays under the pointer
            _grabOffset = x - XOf(_time);
            _scrubbing = true; _scrubTime = _scrubSent = _time;
            DragStarted?.Invoke();
        }
        else
        {
            // A press anywhere else on the bar moves the playhead there, and the drag carries on from that spot
            if (_editing && _plan != null) SelectedIndex = _plan.IndexAt(TimeAt(x));
            _grabOffset = 0;
            _scrubbing = true; _scrubTime = _scrubSent = TimeAt(x);
            DragStarted?.Invoke();
            DragMoved?.Invoke(_scrubTime, true);
        }
        _canvas.CapturePointer(e.Pointer);
        SetPlayheadState();
        SetHandleStates();
        UpdateCursorShapes();
        e.Handled = true;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_length <= 0) return;
        var position = e.GetCurrentPoint(_canvas).Position;
        double x = position.X;
        _hover = true;
        _pointerX = x;
        if (_overviewDragging) { MoveOverview(x); return; }
        // Dragging past either end of a zoomed strip slides the view that way (StepAutoPan)
        if (IsDragging && Zoomed && (x < Inset || x > Inset + TrackWidth) && !_autoPan)
        {
            _autoPan = true; _autoPanLast = Stopwatch.GetTimestamp();
            StartRendering();
        }
        if (!IsDragging && OverOverview(position.Y))
        {
            HideHover();
            SetOverviewHover(true);
            ProtectedCursor = GrabCursor;
            return;
        }
        SetOverviewHover(false);
        if (_dragPiece >= 0)
        {
            // Timing for the log at drag end: how long each move takes, and the longest gap between moves
            long start = Stopwatch.GetTimestamp();
            if (_dragLastMove != 0) _dragMaxGapMs = Math.Max(_dragMaxGapMs, Stopwatch.GetElapsedTime(_dragLastMove, start).TotalMilliseconds);
            MoveEdge(x);
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            _dragMoves++; _dragWorkMs += ms; _dragMaxWorkMs = Math.Max(_dragMaxWorkMs, ms);
            _dragLastMove = Stopwatch.GetTimestamp();
        }
        else if (_scrubbing) ScrubToPointer(x);
        else
        {
            double t = TimeAt(x);
            bool overRemoved = _editing && _plan != null && !_plan.Pieces[_plan.IndexAt(t)].Keep;
            ShowHover(x, t, preview: !overRemoved, chapter: position.Y >= LabelLane ? ChapterAtPointer(x) : null);
            bool over = OverPlayhead(x, position.Y);
            int edge = !over && position.Y >= LabelLane ? EdgeAt(x) : -1;
            ProtectedCursor = over ? GrabCursor : edge >= 0 ? EdgeCursor : null;
            _hoverEdge = edge;
            if (over != _overPlayhead) { _overPlayhead = over; SetPlayheadState(); }
            SetHandleStates();
        }
        UpdateCursorShapes();
    }

    /// <summary>The playhead is placed straight from the pointer, with nothing in between.</summary>
    private void ScrubToPointer(double x)
    {
        _scrubTime = TimeAt(x - _grabOffset);
        ShowHover(ClampX(XOf(_scrubTime)), _scrubTime);
        if (_scrubTime != _scrubSent) { _scrubSent = _scrubTime; DragMoved?.Invoke(_scrubTime, false); }
        UpdateCursorShapes();
    }

    // ---------- snapping ----------

    /// <summary>
    /// Works out where the handle being dragged can snap, and shows them: a ghost of the handle where it started (for an
    /// outer handle that spot is the start or the end of the video), and a tick where the playhead was. The video follows
    /// the handle while it is dragged, so the playhead's spot is taken now. A neighbouring cut is never a target: a section
    /// cannot be given no length, so the handle can only stop one keyframe short of it, which the limits already do.
    /// </summary>
    private void BeginSnap(double edgeTime)
    {
        EndSnap(clear: true);
        if (!SnapEnabled || _plan == null) return;
        var limits = _plan.EdgeLimits(_dragPiece, _dragStart);
        if (limits == null) return;
        (double lo, double hi) = limits.Value;
        const double eps = 0.05;
        AddTarget(SnapKind.Start, edgeTime);
        if (_time > lo + eps && _time < hi - eps && Math.Abs(_time - edgeTime) > eps) AddTarget(SnapKind.Playhead, _time);
        ShowMarks(-1);
    }

    private void AddTarget(SnapKind kind, double time)
    {
        UIElement mark;
        if (kind == SnapKind.Start) mark = _ghost;
        else
        {
            int used = _targetKind.Count(k => k != SnapKind.Start);
            if (used >= _markPool.Count) return;
            mark = _markPool[used];
        }
        double x = XOf(time);
        _targetX.Add(x); _targetTime.Add(time); _targetKind.Add(kind); _targetMark.Add(mark);
        if (kind == SnapKind.Start) Canvas.SetLeft(_ghost, x - _ghost.Width / 2);
        else Canvas.SetLeft(mark, x - 1);
    }

    /// <summary>Marks fade in faintly; the one the handle is holding on is shown fully.</summary>
    private void ShowMarks(int held)
    {
        for (int i = 0; i < _targetMark.Count; i++)
        {
            bool ghost = _targetKind[i] == SnapKind.Start;
            _targetMark[i].Opacity = i == held ? (ghost ? 0.9 : 1) : (ghost ? GhostBaseOpacity : MarkBaseOpacity);
        }
    }

    private void EndSnap(bool clear = false)
    {
        // Fade everything out, then forget the targets
        _ghost.Opacity = 0;
        foreach (var mark in _markPool) mark.Opacity = 0;
        _targetX.Clear(); _targetTime.Clear(); _targetKind.Clear(); _targetMark.Clear();
        _snapIndex = -1;
        if (clear) _gliding = false;
    }

    private double GlideX(long now)
    {
        double p = Stopwatch.GetElapsedTime(_glideStart, now).TotalMilliseconds / GlideMs;
        if (p >= 1) { _gliding = false; return _dragDesiredX; }
        return _glideFrom + (_dragDesiredX - _glideFrom) * Motion.EaseOut(p);
    }

    /// <summary>
    /// The cut always sits on a keyframe (lossless), but the handle glides with the pointer.
    /// With snapping on it holds on the places it can snap to (where it started, where the playhead was, the ends of the
    /// video), and near a keyframe it eases in and holds (the notch) with a short tick. Taking hold of a target or letting
    /// go of one glides instead of jumping. With snapping off it follows the pointer exactly.
    /// </summary>
    private void MoveEdge(double pointerX)
    {
        double x = pointerX - _grabOffset;
        int hold = -1;
        // Past the end of the bar means the end of the video, unless the strip is zoomed and more of the video lies that way
        double asked = pointerX <= 0 && _viewStart <= 1e-6 ? 0 : pointerX >= Width_ && _viewStart + _viewSpan >= _length - 1e-6 ? _length : TimeAt(x);
        bool atEndpoint = asked == 0 || asked == _length;
        if (!atEndpoint && SnapEnabled && _targetX.Count > 0)
        {
            hold = SnapPicker.Pick(x, _targetX, _snapIndex);
            if (hold >= 0) asked = _targetTime[hold];
        }
        var result = _plan.MovePieceEdgeLive(_dragPiece, _dragStart, asked);
        if (result == null)
        {
            // Blocked by the next cut: rest on the last keyframe that worked
            if (!double.IsNaN(_dragSnap)) { _dragVisX = _dragDesiredX = XOf(_dragSnap); _gliding = false; SetNotch(false, 0); Refresh(); }
            return;
        }
        double t = result.Value.Time, keyX = XOf(t);
        double drawX = keyX;
        bool inNotch = false;
        if (atEndpoint && (t == 0 || t == _length))
        {
            // Keep the handle on the track even when the pointer leaves the canvas.
            drawX = keyX;
        }
        else if (hold >= 0)
        {
            // Held on its target: the playhead's spot is drawn exactly, every other target sits on its keyframe
            drawX = _targetKind[hold] == SnapKind.Playhead ? _targetX[hold] : keyX;
        }
        else if (Math.Abs(_plan.SnapToKeyframe(TimeAt(x)) - t) > 1e-6)
        {
            // The pointer is past the furthest keyframe this edge may use: stay on that keyframe
            drawX = keyX;
        }
        else if (SnapEnabled && _plan.HasKeyframes)
        {
            double after = XOf(_plan.NextKeyframe(t)) - keyX, before = keyX - XOf(_plan.PreviousKeyframe(t));
            double spacing = Math.Min(after > 0.5 ? after : double.MaxValue, before > 0.5 ? before : double.MaxValue);
            if (spacing == double.MaxValue) spacing = DragNotch.MaxReach * 4;
            (drawX, inNotch) = DragNotch.Place(x, keyX, spacing);
        }
        else drawX = x;
        bool keyChanged = double.IsNaN(_dragSnap) || Math.Abs(t - _dragSnap) > 1e-9;
        _dragSnap = t;
        if (hold != _snapIndex)
        {
            _snapIndex = hold;
            ShowMarks(hold);
            if (AnimationsEnabled) { _glideFrom = _dragVisX; _glideStart = Stopwatch.GetTimestamp(); _gliding = true; StartRendering(); }
        }
        _dragDesiredX = drawX;
        _dragVisX = _gliding ? GlideX(Stopwatch.GetTimestamp()) : drawX;
        SetNotch(inNotch, keyX);
        if (result.Value.Index != _selected) { _selected = result.Value.Index; SelectionChanged?.Invoke(); }
        Refresh();
        if (keyChanged || hold < 0) DragMoved?.Invoke(hold < 0 ? TimeAt(drawX) : t, false);
        ShowHover(ClampX(_dragVisX), t);
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_overviewDragging)
        {
            _overviewDragging = false;
            _canvas.ReleasePointerCapture(e.Pointer);
            SetOverviewHover(OverOverview(e.GetCurrentPoint(_canvas).Position.Y));
            e.Handled = true;
            return;
        }
        if (!IsDragging) return;
        double x = e.GetCurrentPoint(_canvas).Position.X;
        if (_dragPiece >= 0) MoveEdge(x); else _scrubTime = TimeAt(x - _grabOffset);
        // Commit before releasing capture: capture-lost is raised by ReleasePointerCapture.
        EndDrag(true);
        _canvas.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void EndDrag(bool commit)
    {
        bool wasScrubbing = _scrubbing;
        _overviewDragging = false;
        _autoPan = false;
        if (_dragPiece >= 0)
        {
            int original = _dragPiece; _dragPiece = -1;
            App.Event("edit.drag.end", $"commit={commit}; originalSection={original}; start={_dragStart}; pieces={_plan.PieceCount}; heldTarget={_snapIndex}; moves={_dragMoves}; avgMoveMs={(_dragMoves > 0 ? _dragWorkMs / _dragMoves : 0):0.00}; maxMoveMs={_dragMaxWorkMs:0.0}; maxGapMs={_dragMaxGapMs:0.0}");
            SetNotch(false, 0);
            _gliding = false;
            EndSnap();
            // On release the handle settles onto its keyframe (120 ms ease-out); without animations it lands at once
            if (commit && AnimationsEnabled && !double.IsNaN(_dragSnap) && Math.Abs(_dragVisX - XOf(_dragSnap)) > 0.5)
            {
                _settling = true; _settleFromX = _dragVisX; _settleStart = Stopwatch.GetTimestamp();
                StartRendering();
            }
            else _dragSnap = double.NaN;
            if (commit) _plan.EndGesture(); else { _dragSnap = double.NaN; _plan.CancelGesture(); _selected = Math.Clamp(original, 0, Math.Max(0, _plan.PieceCount - 1)); }
            // Resolve any scan deferred during the drag before choosing the final picture.
            EdgeCommitted?.Invoke();
            Refresh(); SelectionChanged?.Invoke();
            var piece = _plan.Pieces[SelectedIndex];
            DragEnded?.Invoke(commit ? (_dragStart ? piece.Start : piece.End) : _scrubOrigin);
        }
        if (_scrubbing)
        {
            _scrubbing = false; _time = commit ? _scrubTime : _scrubOrigin;
            App.Event("player.seek", $"commit={commit}; seconds={_time:0.000}");
            DragEnded?.Invoke(_time);
            UpdateCursorShapes();
        }
        HideHover();
        ProtectedCursor = null;
        // After a drag the playhead is still under the pointer, so it keeps its "can be picked up" look
        _overPlayhead = wasScrubbing && commit && _hover;
        SetPlayheadState();
        SetHandleStates();
    }

    /// <summary>
    /// Test only (SCREENBOXTRIM_TEST_SNAP=1): drags the selected section's end handle through the snap places, once with
    /// snapping on and once off, without a pointer, and reports what held and where. The cut is undone afterwards.
    /// </summary>
    internal void TestScrubStart(double time)
    {
        _scrubbing = true;
        _scrubTime = time;
        DragStarted?.Invoke();
        DragMoved?.Invoke(time, false);
    }
    internal void TestScrubEnd() => EndDrag(true);

    public List<string> RunSnapTest()
    {
        var log = new List<string>();
        if (!_editing || _plan == null || _canvas.ActualWidth < 2) { log.Add("not ready"); return log; }
        ShowHover(ClampX(XOf(_time)), _time, preview: false);
        if (_hoverBox.Visibility != Visibility.Collapsed || ToolTipService.GetToolTip(this) != null
            || ToolTipService.GetToolTip(_startHandle) != null || ToolTipService.GetToolTip(_endHandle) != null)
            throw new InvalidOperationException("Trim showed a playhead or handle tooltip.");
        HideHover();
        log.Add("trim time and instruction labels hidden");
        bool wasSnap = SnapEnabled;
        var moved = DragMoved; var ended = DragEnded;
        DragMoved = null; DragEnded = null; // the video is left alone

        // One simulated drag: press on the selected section's edge, move through the steps, release, then undo the cut
        void Drag(string title, bool snap, bool start, Func<double, double, (string, double)[]> steps)
        {
            SnapEnabled = snap;
            _dragPiece = SelectedIndex; _dragStart = start;
            var piece = _plan.Pieces[_dragPiece];
            double edge = start ? piece.Start : piece.End;
            var cutsBefore = _plan.Cuts.ToArray();
            _grabOffset = 0; _dragSnap = edge; _dragVisX = _dragDesiredX = XOf(edge);
            _plan.BeginGesture();
            BeginSnap(edge);
            log.Add($"{title}: snap={snap}; edge={edge:0.0}; head={_time:0.0}; targets={string.Join(",", _targetKind)}; ghost={_ghost.Opacity}");
            foreach (var (name, x) in steps(XOf(_time), XOf(edge)))
            {
                MoveEdge(x);
                // The playhead rides on the handle (it glides on over the first 120 ms, so "head" can trail at first)
                log.Add($"  {name}: held={_snapIndex}; cut={_dragSnap:0.0}; drawn={_dragVisX:0.0}; asked={x:0.0}; riding={_headRiding}; catching={_headCatch}; head={_shownX:0.0}");
            }
            EndDrag(true);
            log.Add($"  released: settling={_settling}; ghost={_ghost.Opacity}; cuts={string.Join(",", _plan.Cuts.Select(c => c.ToString("0.#")))}");
            if (!_plan.Cuts.SequenceEqual(cutsBefore)) _plan.Undo();
            _settling = false; _dragSnap = double.NaN;
        }

        try
        {
            // The middle section's end handle, with the playhead 10 s before it
            Drag("end handle", true, false, (head, origin) => new[] { ("far left", origin - 60), ("near head, outside", head + 25), ("near head, inside", head + 9), ("on head", head), ("past head, still held", head - 12), ("past head, let go", head - 16), ("near origin", origin - 8), ("past origin", origin + 3) });
            Drag("end handle", false, false, (head, origin) => new[] { ("far left", origin - 60), ("near head, inside", head + 9), ("on head", head), ("near origin", origin - 8) });
            // The first section's start handle sits on the start of the video: dragging it in and back snaps to that spot
            SelectedIndex = 0;
            Drag("start handle", true, true, (head, origin) => new[] { ("far right", origin + 120), ("outside the reach", origin + 12), ("inside the reach", origin + 9), ("on the video start", origin) });
        }
        finally { SnapEnabled = wasSnap; DragMoved = moved; DragEnded = ended; }
        return log;
    }

    public bool HandleHandleKey(KeyRoutedEventArgs e)
    {
        if (!_editing || _plan == null || XamlRoot == null) return false;
        var focus = FocusManager.GetFocusedElement(XamlRoot);
        bool start = ReferenceEquals(focus, _startHandle);
        if (!start && !ReferenceEquals(focus, _endHandle)) return false;
        if (e.Key != VirtualKey.Left && e.Key != VirtualKey.Right) return false;
        var piece = _plan.Pieces[_selected]; double time = start ? piece.Start : piece.End;
        double next = e.Key == VirtualKey.Left ? _plan.PreviousKeyframe(time) : _plan.NextKeyframe(time);
        _plan.BeginGesture();
        var result = _plan.MovePieceEdgeLive(_selected, start, next);
        if (result != null) SelectedIndex = result.Value.Index;
        _plan.EndGesture();
        (start ? _startHandle : _endHandle).Focus(FocusState.Keyboard);
        SelectionChanged?.Invoke(); e.Handled = true; return true;
    }

    private void ShowHover(double x, double seconds, bool preview = true, string chapter = null)
    {
        if (!_editing)
        {
            _hoverText.Text = chapter ?? MediaFolder.FormatTime(seconds);
            _hoverBox.Visibility = Visibility.Visible;
            _hoverBox.Measure(new Size(Math.Min(272, Width_), 40));
            Canvas.SetLeft(_hoverBox, Math.Clamp(x - _hoverBox.DesiredSize.Width / 2, 0, Math.Max(0, Width_ - _hoverBox.DesiredSize.Width)));
            Canvas.SetTop(_hoverBox, 0);
        }
        bool wasShown = _hoverShown;
        _hoverShown = true;
        if (preview)
        {
            _previewX = x;
            _previewSeconds = seconds;
            _previewAttempts = 0;
            ShowPreview(x, seconds);
        }
        else { _previewRetry?.Stop(); _preview.Visibility = Visibility.Collapsed; _previewShown = false; }
        if (!wasShown) StartHoverFade(true);
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer _previewRetry;
    private double _previewX, _previewSeconds;
    private int _previewAttempts;

    private void ShowPreview(double x, double seconds)
    {
        var frame = _previews?.FrameAt(seconds);
        if (frame == null)
        {
            _preview.Visibility = Visibility.Collapsed;
            _previewShown = false;
            // A stationary pointer should still see the first image once it is ready.
            if (_hoverShown && _previewAttempts < 20)
            {
                if (_previewRetry == null)
                {
                    _previewRetry = DispatcherQueue.CreateTimer();
                    _previewRetry.IsRepeating = false;
                    _previewRetry.Interval = TimeSpan.FromMilliseconds(100);
                    _previewRetry.Tick += (_, _) =>
                    {
                        _previewAttempts++;
                        if (_hoverShown) ShowPreview(_previewX, _previewSeconds);
                    };
                }
                if (!_previewRetry.IsRunning) _previewRetry.Start();
            }
            return;
        }
        _previewRetry?.Stop();
        double aspect = Math.Clamp(_previews.Aspect, 0.5, 4);
        double w = aspect >= 2 ? 256 : 192, h = Math.Round(w / aspect);
        _preview.Width = w; _preview.Height = h;
        if (!ReferenceEquals(_previewImage.Source, frame)) _previewImage.Source = frame;
        Canvas.SetLeft(_preview, Math.Clamp(x - w / 2, 0, Math.Max(0, Width_ - w)));
        Canvas.SetTop(_preview, -h - 4);
        _preview.Visibility = Visibility.Visible;
        // The picture arriving while the time is already up rises in on its own
        if (!_previewShown && _hoverShown && !_hoverFading) { _previewShown = true; StartHoverFade(true, previewOnly: true); }
        _previewShown = true;
    }

    // ---------- the hover time and picture: they rise 4 px and fade in (120 ms), and fade out (90 ms) ----------

    private bool _hoverFading, _hoverIn, _hoverPreviewOnly;
    private long _hoverFadeStart;
    private double _hoverFadeFrom;

    private void StartHoverFade(bool show, bool previewOnly = false)
    {
        _hoverIn = show;
        _hoverPreviewOnly = previewOnly;
        if (!AnimationsEnabled)
        {
            SetHoverLook(show ? 1 : 0, previewOnly);
            if (!show) { _hoverBox.Visibility = Visibility.Collapsed; _preview.Visibility = Visibility.Collapsed; }
            _hoverFading = false;
            return;
        }
        _hoverFadeFrom = previewOnly ? 0 : _hoverFading ? _hoverBox.Opacity : show ? 0 : 1;
        _hoverFadeStart = Stopwatch.GetTimestamp();
        _hoverFading = true;
        SetHoverLook(_hoverFadeFrom, previewOnly);
        StartRendering();
    }

    private void SetHoverLook(double v, bool previewOnly)
    {
        if (!previewOnly)
        {
            _hoverBox.Opacity = v;
            ((TranslateTransform)_hoverBox.RenderTransform).Y = (1 - v) * 4;
        }
        _preview.Opacity = v;
        ((TranslateTransform)_preview.RenderTransform).Y = (1 - v) * 4;
    }

    private void StepHoverFade(long now)
    {
        if (!_hoverFading) return;
        double ms = _hoverIn ? 120 : 90;
        double p = Stopwatch.GetElapsedTime(_hoverFadeStart, now).TotalMilliseconds / ms;
        double to = _hoverIn ? 1 : 0;
        if (p >= 1)
        {
            _hoverFading = false;
            SetHoverLook(to, _hoverPreviewOnly);
            if (!_hoverIn) { _hoverBox.Visibility = Visibility.Collapsed; _preview.Visibility = Visibility.Collapsed; }
            return;
        }
        SetHoverLook(_hoverFadeFrom + (to - _hoverFadeFrom) * Motion.CubicOutAt(p), _hoverPreviewOnly);
    }

    private void HideHover()
    {
        _previewRetry?.Stop();
        if (!_hoverShown) { _hoverBox.Visibility = Visibility.Collapsed; _preview.Visibility = Visibility.Collapsed; return; }
        _hoverShown = false; _previewShown = false;
        StartHoverFade(false);
    }

    /// <summary>
    /// The editing strip grows out of the thin play bar (held at its start pose from the first frame). The section
    /// labels are not part of the growing shape: they stay hidden until the strip is nearly full size, then fade in.
    /// </summary>
    public Motion.Tween[] ExpandTweens(int ms, Motion.Curve curve = Motion.Curve.EaseOut)
    {
        int delay = (int)(ms * 0.55), rest = ms - delay;
        return new Motion.Tween[]
        {
            new(_pieceLayer.RenderTransform, "ScaleY", 4.0 / StripHeight, 1, ms, curve),
            new(_pieceLayer, "Opacity", 0, 1, ms, Motion.Curve.Linear),
            new(_startHandle, "Opacity", 0, 1, ms - 55, curve, 55),
            new(_endHandle, "Opacity", 0, 1, ms - 55, curve, 55),
            new(_playhead, "Opacity", 0, 1, ms - 55, curve, 55),
            new(_labelLayer, "Opacity", 0, 1, rest, DelayMs: delay),
        };
    }

    /// <summary>The reverse: the labels are gone by the half way point, and the strip flattens back into the thin play bar.</summary>
    public Microsoft.UI.Xaml.Media.Animation.Timeline[] CollapseAnimations(int ms) => new Microsoft.UI.Xaml.Media.Animation.Timeline[]
    {
        Motion.Travel(_pieceLayer.RenderTransform, "ScaleY", 1, 4.0 / StripHeight, ms),
        Motion.Linear(_pieceLayer, "Opacity", 1, 0, ms),
        Motion.Travel(_startHandle, "Opacity", 1, 0, ms - 45),
        Motion.Travel(_endHandle, "Opacity", 1, 0, ms - 45),
        Motion.Anim(_labelLayer, "Opacity", 1, 0, ms / 2),
        Motion.Travel(_playhead, "Opacity", 1, 0, ms - 45),
        Motion.Anim(_overview, "Opacity", _overview.Opacity, 0, ms / 2),
    };
}

public sealed partial class Timeline
{
    /// <summary>
    /// While Trim opens or closes, the thin bar (its grey track and orange played part) stays drawn on the strip's track
    /// line and cross-fades with the strip, instead of vanishing or popping in on one frame (Thomas, 2026-12-09).
    /// </summary>
    private bool _holdNormal;

    /// <summary>The thin bar's own geometry (7 px in from each end), kept while it is drawn over the strip, so it does not shift when Trim closes.</summary>
    private const double ThinInset = 7;
    private double ThinWidth => Math.Max(1, Width_ - ThinInset * 2);
    private double ThinPlayedWidth => _length > 0 ? ThinWidth * Math.Clamp(_time / _length, 0, 1) : 0;

    /// <summary>Keeps the thin bar drawn during the Trim motion, starting at <paramref name="opacity"/>.</summary>
    public void HoldNormalBar(double opacity)
    {
        _holdNormal = true;
        _played.Width = ThinPlayedWidth;
        _normalTrack.Opacity = _played.Opacity = opacity;
        Refresh();
    }

    /// <summary>The motion is over: the thin bar goes back to showing only outside Trim, fully opaque.</summary>
    public void ReleaseNormalBar()
    {
        _holdNormal = false;
        _normalTrack.Opacity = _played.Opacity = 1;
        Refresh();
    }

    public Motion.Tween[] NormalBarTweens(double from, double to, int ms, int delayMs = 0) => new Motion.Tween[]
    {
        new(_normalTrack, "Opacity", from, to, ms, Motion.Curve.Linear, delayMs),
        new(_played, "Opacity", from, to, ms, Motion.Curve.Linear, delayMs),
    };

    public Microsoft.UI.Xaml.Media.Animation.Timeline[] NormalBarAnimations(double from, double to, int ms, int delayMs = 0) => new Microsoft.UI.Xaml.Media.Animation.Timeline[]
    {
        Motion.Linear(_normalTrack, "Opacity", from, to, ms, delayMs),
        Motion.Linear(_played, "Opacity", from, to, ms, delayMs),
    };
}
