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
public sealed class Timeline : UserControl
{
    private const double LabelLane = 24, NormalBar = 20, EditBar = 44, HandleWidth = 20, StripTop = 8, StripHeight = 28, PieceGap = 2;
    private const double SettleMs = 120, FrameMs = 167, StripeStep = 8, GlideMs = 120, LabelFadeMs = 100;
    // The playhead: a 2 px line with a small grip on top. It is picked up from a much wider invisible area.
    private const double GripWidth = 12, GripHeight = 10, GripTop = 6, GripReach = 12, LineReach = 6, ThumbReach = 11, StateMs = 167;
    private const double MarkHeight = StripHeight + 8, MarkBaseOpacity = 0.45, GhostBaseOpacity = 0.4;
    private const int MaxMarks = 4;

    private readonly Canvas _pieceLayer = new() { IsHitTestVisible = false };
    // Section times and labels sit in their own layer, so they are never squashed while the strip grows
    private readonly Canvas _labelLayer = new() { IsHitTestVisible = false };
    private Rectangle _normalTrack;
    private readonly Canvas _chapterTicks = new() { IsHitTestVisible = false, Opacity = 0.88 };
    private IReadOnlyList<MediaChapter> _chapters = Array.Empty<MediaChapter>();
    private bool _refreshing, _refreshQueued;
    private readonly Canvas _canvas = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly Border _hoverBox = new() { Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 2, 6, 3), IsHitTestVisible = false };
    private readonly TextBlock _hoverText = new() { FontSize = 12 };
    private readonly TextBlock _startTime = TimeLabel(), _endTime = TimeLabel();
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
    private readonly SolidColorBrush _muted = new(Color.FromArgb(255, 180, 180, 180));
    private readonly SolidColorBrush _removedText = new(Color.FromArgb(255, 140, 140, 140));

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
        }
    }
    private bool _animations = true;

    private ScalarTransition Fade() => _animations ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(100) } : null;

    /// <summary>Snapping on: the handle holds on its starting spot, the playhead, the video's ends and keyframes. Off: it follows the pointer freely.</summary>
    public bool SnapEnabled { get; set; } = true;

    /// <summary>Where the track line sits, measured from the top of the bar. The editing strip grows out of it.</summary>
    public double TrackCenter => LabelLane + (_editing ? StripTop + StripHeight / 2 : 10);

    /// <summary>Still frames shown above the bar while hovering or dragging.</summary>
    public PreviewFrames Previews { get => _previews; set { _previews = value; if (value == null) _preview.Visibility = Visibility.Collapsed; } }

    /// <summary>A drag began: the playhead or a section edge. The window pauses the video until it ends.</summary>
    public event Action DragStarted;
    /// <summary>The drag is now at this time. True asks for the exact frame (a click); false leaves it to the window.</summary>
    public event Action<double, bool> DragMoved;
    /// <summary>The drag ended (or was cancelled) and the video belongs at this time.</summary>
    public event Action<double> DragEnded;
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
        AnimationsEnabled = true;
        Typography.SetNumeralAlignment(_hoverText, FontNumeralAlignment.Tabular);
        _startTime.Foreground = _endTime.Foreground = _muted;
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
        foreach (var element in new UIElement[] { _normalTrack, _played, _chapterTicks, _thumb, _pieceLayer, _labelLayer, _snapLayer, _notchTick, _startHandle, _endHandle, _playhead, _startTime, _endTime, _hoverBox, _preview }) _canvas.Children.Add(element);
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
            _hoverBox.Visibility = Visibility.Collapsed;
            _preview.Visibility = Visibility.Collapsed;
            ProtectedCursor = null;
            UpdateCursorShapes();
        };
    }

    private static TextBlock TimeLabel()
    {
        var text = new TextBlock { FontSize = 12, IsHitTestVisible = false };
        Typography.SetNumeralAlignment(text, FontNumeralAlignment.Tabular);
        return text;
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
        ToolTipService.SetToolTip(button, name + " (Left / Right)");
        return button;
    }

    public bool IsDragging => _scrubbing || _dragPiece >= 0;
    public double Length { get => _length; set { double length = Math.Max(0, value); if (_length == length) return; _length = length; Refresh(); DrawChapterTicks(); } }
    public double Time { get => _time; set { if (_scrubbing) return; _time = Math.Clamp(value, 0, _length); UpdateCursorShapes(); } }
    public bool IsEditing
    {
        get => _editing;
        set { if (_editing == value) return; EndDrag(false); StopMotion(); _editing = value; Height = LabelLane + (value ? EditBar : NormalBar); Refresh(); DrawChapterTicks(); }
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
    private double XOf(double seconds) => Inset + (_length <= 0 ? 0 : Math.Clamp(seconds / _length, 0, 1)) * TrackWidth;
    private double TimeAt(double x) => _length <= 0 ? 0 : Math.Clamp((x - Inset) / TrackWidth, 0, 1) * _length;
    /// <summary>Where an edge is drawn: the dragged (or settling) edge follows the notch, every other edge its time.</summary>
    private double XDraw(double seconds) => !double.IsNaN(_dragSnap) && Math.Abs(seconds - _dragSnap) < 1e-6 ? _dragVisX : XOf(seconds);

    public IReadOnlyList<MediaChapter> Chapters
    {
        get => _chapters;
        set
        {
            _chapters = value;
            _hoverBox.Visibility = Visibility.Collapsed;
            DrawChapterTicks();
        }
    }

    private void DrawChapterTicks()
    {
        _chapterTicks.Children.Clear();
        if (_editing || _length <= 0 || _canvas.ActualWidth <= Inset * 2 || _chapters.Count == 0) return;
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
        _hoverBox.Visibility = Visibility.Collapsed;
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
            for (int i = 0; i < count; i++)
            {
                var label = new TextBlock { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 0, 6, 1) };
                Typography.SetNumeralAlignment(label, FontNumeralAlignment.Tabular);
                var stripes = new Microsoft.UI.Xaml.Shapes.Path { Stroke = _stripe, StrokeThickness = 1, IsHitTestVisible = false };
                var content = new Grid { IsHitTestVisible = false }; content.Children.Add(stripes);
                var box = new Border { Height = StripHeight, CornerRadius = new CornerRadius(4), Child = content, IsHitTestVisible = false };
                var host = new Grid { Height = StripHeight, IsHitTestVisible = false }; host.Children.Add(label);
                _boxes.Add(box); _labels.Add(label); _labelHosts.Add(host); _labelFade.Add(-1); _labelLevel.Add(-1);
                _stripes.Add(stripes); _stripesBuiltFor.Add(-1);
                _pieceLayer.Children.Add(box); _labelLayer.Children.Add(host);
            }
            if (count > 0) _pieceLayer.Children.Add(_selectionFrame);
        }
        foreach (var element in new UIElement[] { _normalTrack, _played, _thumb }) element.Visibility = edit ? Visibility.Collapsed : Visibility.Visible;
        foreach (var element in new UIElement[] { _pieceLayer, _labelLayer, _snapLayer, _playhead, _startHandle, _endHandle, _startTime, _endTime }) element.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
        _normalTrack.Width = TrackWidth;
        Canvas.SetLeft(_normalTrack, Inset); Canvas.SetTop(_normalTrack, LabelLane + 8);
        Canvas.SetLeft(_played, Inset); Canvas.SetTop(_played, LabelLane + 8);
        Canvas.SetTop(_thumb, LabelLane + 3);
        Canvas.SetTop(_notchTick, LabelLane + StripTop - 4);
        if (edit)
        {
            double selectedX = 0, selectedW = 0;
            for (int i = 0; i < count; i++)
            {
                var piece = pieces[i]; var box = _boxes[i];
                double x = XDraw(piece.Start), w = Math.Max(1, XDraw(piece.End) - x - (i == count - 1 ? 0 : PieceGap));
                box.Width = w;
                box.Background = !piece.Keep ? _removed : i == selectedIndex ? _selectedFill : _kept;
                box.BorderBrush = piece.Keep ? null : _removedEdge;
                box.BorderThickness = new Thickness(piece.Keep ? 0 : 1);
                Canvas.SetLeft(box, x); Canvas.SetTop(box, LabelLane + StripTop);
                var host = _labelHosts[i];
                host.Width = w;
                Canvas.SetLeft(host, x); Canvas.SetTop(host, LabelLane + StripTop);
                if (i == selectedIndex) { selectedX = x; selectedW = w; }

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
            PlaceSelectionFrame(selectedIndex, selectedX, selectedW, now);

            var selected = pieces[selectedIndex];
            _startHandle.IsEnabled = _endHandle.IsEnabled = plan.HasKeyframes;
            Canvas.SetLeft(_startHandle, XDraw(selected.Start) - HandleWidth / 2);
            Canvas.SetLeft(_endHandle, XDraw(selected.End) - HandleWidth / 2);
            Canvas.SetTop(_startHandle, LabelLane + 4); Canvas.SetTop(_endHandle, LabelLane + 4);
            _startTime.Text = MediaFolder.FormatTime(selected.Start); _endTime.Text = MediaFolder.FormatTime(selected.End);
            _startTime.Measure(new Size(200, 24)); _endTime.Measure(new Size(200, 24));
            double left = Math.Clamp(XDraw(selected.Start), 0, Math.Max(0, Width_ - _startTime.DesiredSize.Width));
            double right = Math.Clamp(XDraw(selected.End) - _endTime.DesiredSize.Width, 0, Math.Max(0, Width_ - _endTime.DesiredSize.Width));
            Canvas.SetLeft(_startTime, left); Canvas.SetLeft(_endTime, right);
            _endTime.Visibility = right > left + _startTime.DesiredSize.Width + 8 ? Visibility.Visible : Visibility.Collapsed;
        }
        else _frameIndex = -1;
        UpdateCursorShapes();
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
        if (first || !AnimationsEnabled || text.Length == 0) { _labelFade[i] = 0; label.Opacity = 1; return; }
        _labelFade[i] = now; label.Opacity = 0; _labelsFading = true;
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

    /// <summary>The accent outline sits on the selected piece and slides when another piece is picked (167 ms ease-out).</summary>
    private void PlaceSelectionFrame(int index, double x, double w, long now)
    {
        if (index != _frameIndex && _frameIndex >= 0 && AnimationsEnabled && !IsDragging && _frameW > 0)
        {
            _frameFromX = _frameX; _frameFromW = _frameW; _frameStart = now; _frameAnimating = true;
            StartRendering();
        }
        _frameIndex = index;
        if (_frameAnimating)
        {
            double p = Stopwatch.GetElapsedTime(_frameStart, now).TotalMilliseconds / FrameMs;
            if (p >= 1 || IsDragging) _frameAnimating = false;
            else { double e = Motion.EaseOut(p); x = _frameFromX + (x - _frameFromX) * e; w = _frameFromW + (w - _frameFromW) * e; }
        }
        _frameX = x; _frameW = w;
        _selectionFrame.Width = Math.Max(4, w);
        Canvas.SetLeft(_selectionFrame, x); Canvas.SetTop(_selectionFrame, LabelLane + StripTop);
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
        if (_settling || _frameAnimating || glided) Refresh();
        else if (_headCatch) UpdateCursorShapes();
        StepStates(now);
        StepLabelFades(now);
        if (_settling || _frameAnimating || _gliding || _headCatch || _labelsFading || _headState.Animating || _startState.Animating || _endState.Animating) return;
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
            if (p >= 1) { _labelFade[i] = 0; _labels[i].Opacity = 1; }
            else { _labels[i].Opacity = p; any = true; }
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
            _played.Width = Math.Max(0, x - Inset);
            Canvas.SetLeft(_thumb, x - 7);
            Canvas.SetLeft(_playhead, x);
        }
        SetState(_dotState, _hover || _scrubbing ? 1 : 0);
    }

    private int EdgeAt(double x)
    {
        if (!_editing || _plan == null || !_plan.HasKeyframes) return -1;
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
        if (_length <= 0 || !pt.Properties.IsLeftButtonPressed || IsDragging) return;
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
        else if (_scrubbing)
        {
            // The playhead is placed straight from the pointer, with nothing in between
            _scrubTime = TimeAt(x - _grabOffset);
            ShowHover(XOf(_scrubTime), _scrubTime);
            if (_scrubTime != _scrubSent) { _scrubSent = _scrubTime; DragMoved?.Invoke(_scrubTime, false); }
        }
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
        double asked = pointerX <= 0 ? 0 : pointerX >= Width_ ? _length : TimeAt(x);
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
        else if (SnapEnabled)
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
        if (keyChanged) DragMoved?.Invoke(t, false);
        ShowHover(_dragVisX, t);
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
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
        _hoverBox.Visibility = Visibility.Collapsed;
        _preview.Visibility = Visibility.Collapsed;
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
    public List<string> RunSnapTest()
    {
        var log = new List<string>();
        if (!_editing || _plan == null || !_plan.HasKeyframes || _canvas.ActualWidth < 2) { log.Add("not ready"); return log; }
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
        if (!_editing || _plan == null || !_plan.HasKeyframes || XamlRoot == null) return false;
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
        _hoverText.Text = chapter ?? MediaFolder.FormatTime(seconds);
        _hoverBox.Visibility = Visibility.Visible;
        _hoverBox.Measure(new Size(Math.Min(272, Width_), 40));
        Canvas.SetLeft(_hoverBox, Math.Clamp(x - _hoverBox.DesiredSize.Width / 2, 0, Math.Max(0, Width_ - _hoverBox.DesiredSize.Width)));
        Canvas.SetTop(_hoverBox, 0);
        if (preview) ShowPreview(x, seconds); else _preview.Visibility = Visibility.Collapsed;
    }

    private void ShowPreview(double x, double seconds)
    {
        var frame = _previews?.FrameAt(seconds);
        if (frame == null) { _preview.Visibility = Visibility.Collapsed; return; }
        double aspect = Math.Clamp(_previews.Aspect, 0.5, 4);
        double w = aspect >= 2 ? 256 : 192, h = Math.Round(w / aspect);
        _preview.Width = w; _preview.Height = h;
        if (!ReferenceEquals(_previewImage.Source, frame)) _previewImage.Source = frame;
        Canvas.SetLeft(_preview, Math.Clamp(x - w / 2, 0, Math.Max(0, Width_ - w)));
        Canvas.SetTop(_preview, -h - 4);
        _preview.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// The editing strip grows out of the thin play bar (held at its start pose from the first frame). The section times
    /// and labels are not part of the growing shape: they stay hidden until the strip is nearly full size, then fade in.
    /// </summary>
    public Motion.Tween[] ExpandTweens(int ms)
    {
        int delay = (int)(ms * 0.55), rest = ms - delay;
        return new Motion.Tween[]
        {
            new(_pieceLayer.RenderTransform, "ScaleY", 4.0 / StripHeight, 1, ms),
            new(_pieceLayer, "Opacity", 0.4, 1, ms),
            new(_startHandle, "Opacity", 0, 1, ms),
            new(_endHandle, "Opacity", 0, 1, ms),
            new(_playhead, "Opacity", 0, 1, ms),
            new(_labelLayer, "Opacity", 0, 1, rest, DelayMs: delay),
            new(_startTime, "Opacity", 0, 1, rest, DelayMs: delay),
            new(_endTime, "Opacity", 0, 1, rest, DelayMs: delay),
        };
    }

    /// <summary>The reverse: the labels are gone by the half way point, and the strip flattens back into the thin play bar.</summary>
    public Microsoft.UI.Xaml.Media.Animation.Timeline[] CollapseAnimations(int ms) => new Microsoft.UI.Xaml.Media.Animation.Timeline[]
    {
        Motion.Anim(_pieceLayer.RenderTransform, "ScaleY", 1, 4.0 / StripHeight, ms),
        Motion.Anim(_pieceLayer, "Opacity", 1, 0.4, ms),
        Motion.Anim(_startHandle, "Opacity", 1, 0, ms),
        Motion.Anim(_endHandle, "Opacity", 1, 0, ms),
        Motion.Anim(_labelLayer, "Opacity", 1, 0, ms / 2),
        Motion.Anim(_startTime, "Opacity", 1, 0, ms / 2),
        Motion.Anim(_endTime, "Opacity", 1, 0, ms / 2),
        Motion.Anim(_playhead, "Opacity", 1, 0, ms),
    };
}
