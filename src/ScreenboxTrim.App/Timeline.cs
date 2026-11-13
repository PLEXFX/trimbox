using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using ScreenboxTrim.Engine;
using Windows.UI;

namespace ScreenboxTrim;

/// <summary>
/// The seek bar. In normal use it is a plain slider-style bar. In edit mode it draws the cut pieces,
/// lets you click to move the playhead and drag a cut point to adjust it.
/// </summary>
public sealed class Timeline : UserControl
{
    private const double LabelLane = 24;     // room above the bar for the hover time
    private const double NormalBar = 20;     // height of the hit area in normal mode
    private const double EditBar = 56;       // height of the piece strip in edit mode
    private const double CutGrab = 7;        // pixels either side of a cut point that grab it

    private readonly Canvas _canvas = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly Border _hoverBox = new() { Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 2, 6, 3) };
    private readonly TextBlock _hoverText = new() { FontSize = 12 };

    private double _length;        // seconds
    private double _time;          // seconds
    private CutPlan _plan;
    private bool _editing;
    private bool _hover;
    private bool _scrubbing;
    private int _dragCut = -1;
    private double _scrubTime;
    private int _lastPieceIndex = -1;
    private DateTime _lastSeekSent = DateTime.MinValue;

    // shapes that move with the playhead
    private Rectangle _played;
    private Ellipse _thumb;
    private Rectangle _playhead;

    /// <summary>Asks the window to seek. The second value is true on release.</summary>
    public event Action<double, bool> SeekRequested;

    public Timeline()
    {
        _hoverBox.Child = _hoverText;
        _hoverBox.Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x2B, 0x2B, 0x2B));
        _hoverText.Foreground = new SolidColorBrush(Colors.White);
        Typography.SetNumeralAlignment(_hoverText, FontNumeralAlignment.Tabular);
        Content = _canvas;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Height = LabelLane + NormalBar;

        _canvas.SizeChanged += (_, _) => Rebuild();
        _canvas.PointerPressed += OnPressed;
        _canvas.PointerMoved += OnMoved;
        _canvas.PointerReleased += OnReleased;
        _canvas.PointerCanceled += (_, _) => EndDrag(false);
        _canvas.PointerCaptureLost += (_, _) => EndDrag(false);
        _canvas.PointerEntered += (_, _) => { _hover = true; UpdateCursorShapes(); };
        _canvas.PointerExited += (_, _) => { if (!_scrubbing && _dragCut < 0) { _hover = false; _hoverBox.Visibility = Visibility.Collapsed; UpdateCursorShapes(); } };
    }

    public double Length
    {
        get => _length;
        set { _length = Math.Max(0, value); Rebuild(); }
    }

    public double Time
    {
        get => _time;
        set
        {
            if (_scrubbing) return;
            _time = Math.Clamp(value, 0, Math.Max(_length, 0));
            if (_editing && _plan != null && _plan.IndexAt(_time) != _lastPieceIndex) Rebuild();
            else UpdateCursorShapes();
        }
    }

    public bool IsEditing
    {
        get => _editing;
        set
        {
            _editing = value;
            Height = LabelLane + (value ? EditBar : NormalBar);
            Rebuild();
        }
    }

    public CutPlan Plan
    {
        get => _plan;
        set
        {
            if (_plan != null) _plan.Changed -= OnPlanChanged;
            _plan = value;
            if (_plan != null) _plan.Changed += OnPlanChanged;
            Rebuild();
        }
    }

    private void OnPlanChanged() => DispatcherQueue.TryEnqueue(Rebuild);

    private static Color Accent =>
        Application.Current.Resources.TryGetValue("SystemAccentColor", out var c) && c is Color col ? col : Color.FromArgb(255, 0, 120, 212);

    private double BarTop => LabelLane;
    private double BarHeight => _editing ? EditBar : NormalBar;
    private double Width_ => Math.Max(1, _canvas.ActualWidth);
    private double XOf(double seconds) => _length <= 0 ? 0 : Math.Clamp(seconds / _length, 0, 1) * Width_;
    private double TimeAt(double x) => _length <= 0 ? 0 : Math.Clamp(x / Width_, 0, 1) * _length;

    // ---------- drawing ----------

    private void Rebuild()
    {
        _canvas.Children.Clear();
        _played = null; _thumb = null; _playhead = null;
        if (_canvas.ActualWidth < 2) return;

        if (_editing && _plan != null && _length > 0) BuildEdit(); else BuildNormal();
        _canvas.Children.Add(_hoverBox);
        UpdateCursorShapes();
    }

    private void BuildNormal()
    {
        double mid = BarTop + BarHeight / 2;
        var track = new Rectangle
        {
            Width = Width_, Height = 4, RadiusX = 2, RadiusY = 2,
            Fill = new SolidColorBrush(Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF))
        };
        Canvas.SetTop(track, mid - 2);
        _canvas.Children.Add(track);

        _played = new Rectangle { Height = 4, RadiusX = 2, RadiusY = 2, Fill = new SolidColorBrush(Accent) };
        Canvas.SetTop(_played, mid - 2);
        _canvas.Children.Add(_played);

        _thumb = new Ellipse { Width = 14, Height = 14, Fill = new SolidColorBrush(Accent), Stroke = new SolidColorBrush(Colors.White), StrokeThickness = 2 };
        Canvas.SetTop(_thumb, mid - 7);
        _canvas.Children.Add(_thumb);
    }

    private void BuildEdit()
    {
        var accent = Accent;
        var pieces = _plan.Pieces;
        _lastPieceIndex = _plan.IndexAt(_time);
        const double gap = 2;
        double top = BarTop + 6, h = BarHeight - 12;

        for (int i = 0; i < pieces.Count; i++)
        {
            var p = pieces[i];
            double x0 = XOf(p.Start) + (i == 0 ? 0 : gap / 2);
            double x1 = XOf(p.End) - (i == pieces.Count - 1 ? 0 : gap / 2);
            double w = Math.Max(2, x1 - x0);
            bool current = i == _lastPieceIndex;

            var box = new Border
            {
                Width = w, Height = h, CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(p.Keep ? accent : Color.FromArgb(0xFF, 0x4A, 0x4A, 0x4A)),
                BorderBrush = current ? new SolidColorBrush(Colors.White) : null,
                BorderThickness = new Thickness(current ? 2 : 0),
            };
            if (w > 46)
            {
                box.Child = new TextBlock
                {
                    Text = p.Keep ? MediaFolder.FormatTime(p.Length) : "Removed " + MediaFolder.FormatTime(p.Length),
                    FontSize = 12,
                    Foreground = new SolidColorBrush(p.Keep ? Colors.White : Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    IsHitTestVisible = false,
                    FontWeight = p.Keep ? FontWeights.SemiBold : FontWeights.Normal,
                };
            }
            if (!p.Keep && w > 46)
            {
                // A line through removed pieces so state never depends on color alone
                (box.Child as TextBlock).TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
            }
            Canvas.SetLeft(box, x0);
            Canvas.SetTop(box, top);
            _canvas.Children.Add(box);
        }

        // cut handles
        foreach (var cut in _plan.Cuts)
        {
            var grip = new Rectangle { Width = 4, Height = h + 8, RadiusX = 2, RadiusY = 2, Fill = new SolidColorBrush(Colors.White), IsHitTestVisible = false };
            Canvas.SetLeft(grip, XOf(cut) - 2);
            Canvas.SetTop(grip, top - 4);
            _canvas.Children.Add(grip);
        }

        _playhead = new Rectangle { Width = 2, Height = BarHeight + 4, Fill = new SolidColorBrush(Colors.White), IsHitTestVisible = false };
        Canvas.SetTop(_playhead, BarTop - 2);
        _canvas.Children.Add(_playhead);
    }

    private void UpdateCursorShapes()
    {
        double x = XOf(_scrubbing ? _scrubTime : _time);
        if (_played != null) _played.Width = Math.Max(0, x);
        if (_thumb != null)
        {
            Canvas.SetLeft(_thumb, x - 7);
            _thumb.Opacity = _hover || _scrubbing ? 1 : 0;
        }
        if (_playhead != null) Canvas.SetLeft(_playhead, x - 1);
    }

    // ---------- pointer ----------

    private int CutAt(double x)
    {
        if (!_editing || _plan == null) return -1;
        for (int i = 0; i < _plan.Cuts.Count; i++)
            if (Math.Abs(XOf(_plan.Cuts[i]) - x) <= CutGrab) return i;
        return -1;
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_length <= 0) return;
        var pt = e.GetCurrentPoint(_canvas);
        if (!pt.Properties.IsLeftButtonPressed) return;
        _canvas.CapturePointer(e.Pointer);
        double x = pt.Position.X;

        int cut = CutAt(x);
        if (cut >= 0)
        {
            _dragCut = cut;
            _plan.BeginGesture();
        }
        else
        {
            _scrubbing = true;
            _scrubTime = TimeAt(x);
            Send(_scrubTime, false, force: true);
            UpdateCursorShapes();
        }
        e.Handled = true;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_length <= 0) return;
        double x = e.GetCurrentPoint(_canvas).Position.X;
        _hover = true;
        ShowHover(x);

        if (_dragCut >= 0)
        {
            var moved = _plan.MoveCutLive(_dragCut, TimeAt(x));
            if (moved != null) ShowHover(XOf(moved.Value), moved.Value);
        }
        else if (_scrubbing)
        {
            _scrubTime = TimeAt(x);
            Send(_scrubTime, false);
            UpdateCursorShapes();
        }
        else
        {
            ProtectedCursor = CutAt(x) >= 0 ? InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast) : null;
        }
        UpdateCursorShapes();
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        _canvas.ReleasePointerCapture(e.Pointer);
        EndDrag(true);
    }

    private void EndDrag(bool commit)
    {
        if (_dragCut >= 0)
        {
            _plan.EndGesture();
            _dragCut = -1;
            // keep the playhead on a valid spot after a drag
            Rebuild();
        }
        if (_scrubbing)
        {
            _scrubbing = false;
            _time = _scrubTime;
            if (commit) SeekRequested?.Invoke(_scrubTime, true);
            if (_editing) Rebuild(); else UpdateCursorShapes();
        }
        _hoverBox.Visibility = Visibility.Collapsed;
        ProtectedCursor = null;
    }

    private void Send(double seconds, bool final, bool force = false)
    {
        var now = DateTime.UtcNow;
        if (!force && !final && (now - _lastSeekSent).TotalMilliseconds < 60) return;
        _lastSeekSent = now;
        SeekRequested?.Invoke(seconds, final);
    }

    private void ShowHover(double x, double? seconds = null)
    {
        double t = seconds ?? TimeAt(x);
        _hoverText.Text = MediaFolder.FormatTime(t);
        _hoverBox.Visibility = Visibility.Visible;
        _hoverBox.Measure(new Windows.Foundation.Size(200, 40));
        double w = _hoverBox.DesiredSize.Width;
        Canvas.SetLeft(_hoverBox, Math.Clamp(x - w / 2, 0, Math.Max(0, Width_ - w)));
        Canvas.SetTop(_hoverBox, 0);
    }
}
