using zip.Models;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace zip.Controls;

// The ruler, the video with its cuts, and the effects under it. The pictures and the waveform are drawn in TimelineControl.Media.cs.
public sealed partial class TimelineControl : UserControl
{
    private static readonly double[] RulerSteps = [0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800, 3600];
    private const double RulerH = 24, Gap = 7, Below = 14, EdgeHit = 9, BarEdge = 8, SnapPx = 7;

    private enum Grip { None, Seek, SegmentStart, SegmentEnd, Bar, BarStart, BarEnd, Scroll }

    private readonly Dictionary<Effect, EffectBar> _bars = [];
    private Edit _edit = new();
    private double _duration = 1, _fps = 25, _position, _zoom = 1, _off, _barsOff;
    private double[] _keyframes = [], _points = [];
    private bool _showKeyframes, _simple, _narrow;
    private CutSegment? _selected;
    private Effect? _picked, _ghost;
    private Grip _grip;
    private bool _moved;
    private Point _pressed;
    private double _grabbed, _from, _to;

    public event Action<double>? SeekRequested;
    // The user picked a segment or an effect, or neither.
    public event Action<CutSegment>? SegmentPicked;
    public event Action<Effect?>? EffectPicked;
    // An effect was clicked, and not dragged.
    public event Action<Effect>? EffectClicked;
    // Something is being changed, and then that it's done.
    public event Action? Edited, EditDone;
    public event Action<double>? Zoomed;

    public TimelineControl()
    {
        InitializeComponent();
        IsTabStop = false;
    }

    public Edit Edit { get => _edit; set { _edit = value; _ghost = null; Refresh(); } }
    public double Duration { get => _duration; set { _duration = Math.Max(0.001, value); Refresh(); } }
    public double Fps { get => _fps; set => _fps = value > 0 ? value : 25; }
    public double[] Keyframes { get => _keyframes; set { _keyframes = value; Backdrop.Invalidate(); } }
    public bool ShowKeyframes { get => _showKeyframes; set { _showKeyframes = value; Backdrop.Invalidate(); } }
    public double[] Points { get => _points; set { if (_points.SequenceEqual(value)) return; _points = value; Backdrop.Invalidate(); } }
    public bool SnapToKeyframes { get; set; }
    // Shows only the selected segment, and no effects.
    public bool Simple { get => _simple; set { if (_simple == value) return; _simple = value; Refresh(); } }
    public bool Narrow { get => _narrow; set { if (_narrow == value) return; _narrow = value; Refresh(); } }
    public CutSegment? Selected { get => _selected; set { if (_selected == value) return; _selected = value; Refresh(); } }
    public Effect? Picked { get => _picked; set { if (_picked == value) return; _picked = value; Refresh(); ShowPicked(); } }
    public bool Dragging => _grip != Grip.None && _grip != Grip.Seek;

    public double Zoom
    {
        get => _zoom;
        set
        {
            double at = _position, x = X(at);
            bool seen = x >= Pad && x <= Pad + ViewW;
            _zoom = Math.Clamp(value, 1, 200);
            // Zooming goes to where the playhead is.
            _off = at * Pps - (seen ? x - Pad : ViewW / 2);
            Refresh();
        }
    }

    public double Position
    {
        get => _position;
        set
        {
            _position = value;
            if (_zoom > 1 && _grip == Grip.None && (X(value) < Pad - 1 || X(value) > Pad + ViewW - 20)) { _off = value * Pps - ViewW * 0.2; Refresh(); }
            else PlaceHead();
        }
    }

    public double PixelsPerSecond => Pps;

    private double Pad => _narrow ? 12 : 18;
    private double FilmH => _narrow ? 40 : 50;
    private double WaveH => _narrow ? 22 : 30;
    private double RowH => _narrow ? 22 : 25;
    private double TrackHeight => FilmH + WaveH;
    private double BarsTop => RulerH + TrackHeight + Gap;
    private double ViewW => Math.Max(50, Surface.ActualWidth - 2 * Pad);
    private double Pps => ViewW * _zoom / _duration;
    private double X(double t) => Pad + t * Pps - _off;
    private double TimeAtX(double x) => (x - Pad + _off) / Pps;
    private IEnumerable<CutSegment> Shown => _simple ? _selected is { } s ? [s] : [] : _edit.Segments;
    private IEnumerable<Effect> ShownEffects => _simple ? [] : _ghost != null ? _edit.Effects.Append(_ghost) : _edit.Effects;
    private int Rows => Math.Max(1, ShownEffects.Select(e => e.Lane + 1).DefaultIfEmpty(0).Max());
    private double BarsHeight => _simple ? 0 : Math.Min(Rows, _narrow ? 3.5 : 4.5) * RowH;

    private void Surface_SizeChanged(object sender, SizeChangedEventArgs e) => Refresh();

    public void Refresh()
    {
        Height = _simple ? RulerH + TrackHeight + Below : BarsTop + BarsHeight + Below;
        if (Surface.ActualWidth <= 0) return;
        _off = Math.Clamp(_off, 0, Math.Max(0, ViewW * (_zoom - 1)));
        _barsOff = Math.Clamp(_barsOff, 0, Math.Max(0, Rows * RowH - BarsHeight));
        PlaceLabels();
        PlaceBars();
        PlaceHead();
        Backdrop.Invalidate();
    }

    private double LabelStep => RulerSteps.FirstOrDefault(s => s * Pps >= 62, RulerSteps[^1]);

    private void PlaceLabels()
    {
        double step = LabelStep;
        int n = 0;
        for (double i = Math.Max(0, Math.Ceiling(_off / Pps / step - 0.3)); i * step <= _duration + 1e-6 && X(i * step) < Pad + ViewW - 34; i++, n++)
        {
            if (n == Labels.Children.Count) Labels.Children.Add(new TextBlock { FontSize = 11, FontFamily = Kit.Font("PoppinsLight"), Foreground = Kit.Brush("Dim") });
            var label = (TextBlock)Labels.Children[n];
            label.Text = Fmt.Short(i * step + 1e-6, step < 1 ? 1 : 0);
            Canvas.SetLeft(label, X(i * step) + 5); Canvas.SetTop(label, 4);
            label.Visibility = X(i * step) >= Pad - 1 ? Visibility.Visible : Visibility.Collapsed;
        }
        for (; n < Labels.Children.Count; n++) Labels.Children[n].Visibility = Visibility.Collapsed;
    }

    private void PlaceBars()
    {
        Bars.Visibility = _simple ? Visibility.Collapsed : Visibility.Visible;
        Bars.Margin = new Thickness(Pad, BarsTop, Pad, 0);
        Bars.Height = BarsHeight;
        Bars.Clip = new RectangleGeometry { Rect = new Rect(0, 0, ViewW, BarsHeight) };
        NoEffects.Visibility = !_simple && !ShownEffects.Any() ? Visibility.Visible : Visibility.Collapsed;
        NoEffects.Margin = new Thickness(Pad, BarsTop, Pad, 0);
        DropFrame.Margin = new Thickness(Pad - 4, BarsTop - 4, Pad - 4, 0);
        DropFrame.Height = BarsHeight + 4;

        var now = ShownEffects.ToHashSet();
        foreach (var (e, bar) in _bars.Where(b => !now.Contains(b.Key)).ToList()) { Bars.Children.Remove(bar); _bars.Remove(e); }
        foreach (var e in now)
        {
            if (!_bars.TryGetValue(e, out var bar)) { _bars[e] = bar = new EffectBar(e); Bars.Children.Add(bar); }
            double x0 = X(e.Start) - Pad, x1 = X(e.End) - Pad;
            // The name stays in sight when its start is scrolled away.
            bar.Show(Math.Max(3, x1 - x0), RowH - 4, Math.Max(0, -x0), e == _picked, e == _ghost, _edit.Gaps(e).Select(g => ((g.start - e.Start) * Pps, (g.end - g.start) * Pps)));
            Canvas.SetLeft(bar, x0); Canvas.SetTop(bar, e.Lane * RowH - _barsOff);
            Canvas.SetZIndex(bar, e == _picked ? 1 : 0);
        }
    }

    private void ShowPicked()
    {
        if (_picked == null || _simple) return;
        double top = _picked.Lane * RowH;
        if (top < _barsOff) _barsOff = top; else if (top + RowH > _barsOff + BarsHeight) _barsOff = top + RowH - BarsHeight;
        PlaceBars();
    }

    private void PlaceHead()
    {
        double x = X(_position);
        Head.Visibility = x >= Pad - 1 && x <= Pad + ViewW + 1 ? Visibility.Visible : Visibility.Collapsed;
        HeadLine.Height = Math.Max(0, Height - Below);
        Canvas.SetLeft(HeadLine, Math.Round(x * 2) / 2); Canvas.SetLeft(HeadTip, Math.Round(x * 2) / 2 - 4);
    }

    private int LowerBound(double t)
    {
        int i = Array.BinarySearch(_keyframes, t);
        return i < 0 ? ~i : i;
    }

    private double ToFrame(double t) => Math.Round(t * _fps) / _fps;

    private double SnapCut(double t)
    {
        if (SnapToKeyframes && _keyframes.Length > 0)
        {
            int i = LowerBound(t);
            double k = i == 0 ? _keyframes[0] : i == _keyframes.Length || t - _keyframes[i - 1] <= _keyframes[i] - t ? _keyframes[i - 1] : _keyframes[i];
            if (Math.Abs(k - t) * Pps < 14) return k;
        }
        return ToFrame(t);
    }

    // Effects stick to the playhead, the cuts and the ends of the video when they come close.
    private double SnapEffect(double t)
    {
        double near = _edit.Segments.SelectMany(s => new[] { s.Start, s.End }).Concat([_position, 0, _duration]).MinBy(s => Math.Abs(s - t));
        return Math.Abs(near - t) * Pps < SnapPx ? near : ToFrame(t);
    }

    private int LaneAt(double y) => Math.Clamp((int)Math.Floor((y - BarsTop + _barsOff) / RowH), 0, _edit.Effects.Select(e => e.Lane + 1).DefaultIfEmpty(0).Max());

    // What's under the pointer.
    private (Grip grip, CutSegment? seg, Effect? effect) Find(Point p)
    {
        double t = TimeAtX(p.X);
        if (!_simple && p.Y >= BarsTop && p.Y < BarsTop + BarsHeight)
        {
            double row = (p.Y - BarsTop + _barsOff) % RowH;
            int lane = (int)((p.Y - BarsTop + _barsOff) / RowH);
            if (row > RowH - 3 || _edit.Effects.FirstOrDefault(e => e.Lane == lane && t >= e.Start && t <= e.End) is not { } e) return (Grip.Seek, null, null);
            double edge = Math.Min(BarEdge, (e.End - e.Start) * Pps / 4);
            var part = !e.Whole && p.X < X(e.Start) + edge && !(e.Kind == FxKind.Fade && !e.Out) ? Grip.BarStart
                : !e.Whole && p.X > X(e.End) - edge && !(e.Kind == FxKind.Fade && e.Out) ? Grip.BarEnd : Grip.Bar;
            return (part, null, e);
        }
        if (_zoom > 1 && p.Y > Height - Below + 2) return (Grip.Scroll, null, null);
        if (p.Y < RulerH || p.Y > RulerH + TrackHeight + 3) return (Grip.Seek, null, null);
        var under = Shown.LastOrDefault(s => t >= s.Start && t <= s.End);
        // Where two segments meet, the edge that's grabbed is the one of the segment the pointer is over.
        foreach (var s in Shown.OrderBy(s => s == under ? 0 : 1))
        {
            double reach = Math.Min(EdgeHit, s == under ? s.Length * Pps / 3 : EdgeHit);
            if (Math.Abs(p.X - X(s.Start)) <= reach) return (Grip.SegmentStart, s, null);
            if (Math.Abs(p.X - X(s.End)) <= reach) return (Grip.SegmentEnd, s, null);
        }
        return (Grip.Seek, under, null);
    }

    private void Surface_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Surface);
        if (point.Properties.IsLeftButtonPressed && Surface.CapturePointer(e.Pointer)) Press(point.Position);
    }

    private void Press(Point p)
    {
        _pressed = p;
        _moved = false;
        var (grip, seg, effect) = Find(_pressed);
        _grip = grip;
        if (grip == Grip.Scroll) { _grabbed = _off; return; }
        if (effect != null)
        {
            (_grabbed, _from, _to) = (TimeAtX(_pressed.X), effect.Start, effect.End);
            EffectPicked?.Invoke(effect);
            return;
        }
        if (_picked != null) EffectPicked?.Invoke(null);
        if (seg != null && !_simple && seg != _selected) SegmentPicked?.Invoke(seg);
        if (grip == Grip.Seek) SeekRequested?.Invoke(Math.Clamp(TimeAtX(_pressed.X), 0, _duration));
    }

    private void Surface_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(Surface).Position;
        if (_grip != Grip.None) { DragTo(p); return; }
        var over = Find(p).grip;
        ProtectedCursor = InputSystemCursor.Create(over is Grip.SegmentStart or Grip.SegmentEnd or Grip.BarStart or Grip.BarEnd ? InputSystemCursorShape.SizeWestEast : InputSystemCursorShape.Arrow);
    }

    private void DragTo(Point p)
    {
        if (!_moved && _grip != Grip.Seek && Math.Abs(p.X - _pressed.X) + Math.Abs(p.Y - _pressed.Y) < 4) return;
        _moved = true;
        double t = Math.Clamp(TimeAtX(p.X), 0, _duration);
        if (_grip == Grip.Scroll) { _off = _grabbed + (p.X - _pressed.X) * _zoom; Refresh(); return; }
        if (_grip == Grip.Seek) { SeekRequested?.Invoke(t); return; }
        if (_grip is Grip.SegmentStart or Grip.SegmentEnd)
        {
            if (_selected is not { } s) return;
            var (lo, hi) = _simple && !_edit.Segments.Contains(s) ? (0, _duration) : _edit.Room(s, _duration);
            double min = Math.Max(Edit.Shortest, 1 / _fps);
            if (_grip == Grip.SegmentStart) s.Start = Math.Clamp(SnapCut(t), lo, Math.Max(lo, s.End - min));
            else s.End = Math.Clamp(SnapCut(t), Math.Min(hi, s.Start + min), hi);
            _edit.Sync();
            Refresh();
            SeekRequested?.Invoke(_grip == Grip.SegmentStart ? s.Start : s.End);
        }
        else if (_picked is { } fx) { DragEffect(fx, TimeAtX(p.X), p.Y); Refresh(); }
        Edited?.Invoke();
    }

    private void DragEffect(Effect fx, double t, double y)
    {
        const double Least = 0.1;
        double by = t - _grabbed;
        if (_grip == Grip.BarStart)
        {
            if (fx.Kind == FxKind.Fade) { fx.Length = Math.Clamp(fx.End - ToFrame(t), Least, fx.Segment!.Length); _edit.Sync(); }
            else fx.Start = Math.Clamp(SnapEffect(_from + by), 0, fx.End - Least);
        }
        else if (_grip == Grip.BarEnd)
        {
            if (fx.Kind == FxKind.Fade) { fx.Length = Math.Clamp(ToFrame(t) - fx.Start, Least, fx.Segment!.Length); _edit.Sync(); }
            else fx.End = Math.Clamp(SnapEffect(_to + by), fx.Start + Least, _duration);
        }
        else if (fx.Bound)
        {
            var there = _edit.Make(fx.Kind, t, _duration);
            var twin = _edit.Twin(there);
            if (twin == null || twin == fx) { (fx.Segment, fx.Out) = (there.Segment, there.Out); _edit.Sync(); }
        }
        else
        {
            double length = _to - _from, a = SnapEffect(_from + by), b = SnapEffect(_to + by) - length;
            // Whichever end is closer to something wins.
            if (Math.Abs(b - _from - by) < Math.Abs(a - _from - by) && Math.Abs(a - ToFrame(_from + by)) < 1e-6) a = b;
            fx.Shift(Math.Clamp(a, 0, Math.Max(0, _duration - length)) - fx.Start);
        }
        if (_grip == Grip.Bar) fx.Lane = LaneAt(y);
        while (_edit.Blocked(fx, fx.Lane)) fx.Lane++;
    }

    private void Surface_PointerReleased(object sender, PointerRoutedEventArgs e) => LetGo();

    private void LetGo()
    {
        if (_grip == Grip.None) return;
        bool changed = _moved && _grip is not (Grip.Seek or Grip.Scroll);
        bool clicked = !_moved && _grip is (Grip.Bar or Grip.BarStart or Grip.BarEnd);
        if (changed && _picked is { } fx) _edit.Settle(fx, fx.Lane);
        _grip = Grip.None;
        Surface.ReleasePointerCaptures();
        if (clicked && _picked is { } on) EffectClicked?.Invoke(on);
        if (!changed) return;
        Refresh();
        EditDone?.Invoke();
    }

    private void Surface_PointerExited(object sender, PointerRoutedEventArgs e) { if (_grip == Grip.None) ProtectedCursor = null; }

    private void Surface_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Surface);
        int delta = point.Properties.MouseWheelDelta;
        e.Handled = true;
        if ((e.KeyModifiers & VirtualKeyModifiers.Control) != 0 && !_simple)
        {
            double t = TimeAtX(point.Position.X);
            _zoom = Math.Clamp(_zoom * (delta > 0 ? 1.25 : 0.8), 1, 200);
            _off = t * Pps - (point.Position.X - Pad);
            Refresh();
            Zoomed?.Invoke(_zoom);
        }
        else if (!_simple && point.Position.Y >= BarsTop - 3 && Rows * RowH > BarsHeight + 1) { _barsOff -= delta / 120.0 * RowH; Refresh(); }
        else if (_zoom > 1) { _off -= delta; Refresh(); }
    }

    // For effects that are dragged in from outside. The point is in this control.
    public bool Over(Point p) => !_simple && p.X >= 0 && p.X <= ActualWidth && p.Y >= -46 && p.Y <= ActualHeight + 4;

    public Effect? Preview(FxKind? kind, Point p)
    {
        _ghost = null;
        if (kind is { } k)
        {
            var e = _edit.Make(k, SnapEffect(TimeAtX(p.X)), _duration);
            if (_edit.Twin(e) == null && !(e.Bound && e.Segment == null))
            {
                e.Lane = LaneAt(p.Y);
                while (_edit.Blocked(e, e.Lane)) e.Lane++;
                _ghost = e;
            }
            else { Refresh(); return _edit.Twin(e); }
        }
        Refresh();
        return _ghost;
    }

    public bool DropHint { set => DropFrame.Visibility = value && !_simple ? Visibility.Visible : Visibility.Collapsed; }
}

// How an effect looks on the timeline.
public sealed partial class EffectBar : Grid
{
    private static readonly SolidColorBrush Fill = new(Color.FromArgb(255, 0x1B, 0x22, 0x2D)), Edge = new(Color.FromArgb(255, 0x40, 0x53, 0x6F)), Ink = new(Color.FromArgb(255, 0xC9, 0xD8, 0xEE));
    private static readonly LinearGradientBrush Stripes = new()
    {
        MappingMode = BrushMappingMode.Absolute, SpreadMethod = GradientSpreadMethod.Repeat, StartPoint = new(0, 0), EndPoint = new(3, 3),
        GradientStops =
        {
            new() { Offset = 0, Color = Color.FromArgb(225, 0x0D, 0x0D, 0x0F) }, new() { Offset = 0.72, Color = Color.FromArgb(225, 0x0D, 0x0D, 0x0F) },
            new() { Offset = 0.72, Color = Color.FromArgb(225, 0x33, 0x3E, 0x4E) }, new() { Offset = 1, Color = Color.FromArgb(225, 0x33, 0x3E, 0x4E) },
        },
    };

    private readonly Effect _effect;
    private readonly Rectangle _body = new() { RadiusX = 2, RadiusY = 2, StrokeThickness = 1 };
    private readonly Canvas _gaps = new();
    private readonly StackPanel _label = new() { Orientation = Orientation.Horizontal, Spacing = 7, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    private readonly Path _icon;
    private readonly TextBlock _name = new() { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Polygon? _wedge;
    private readonly Rectangle? _left, _right;

    public EffectBar(Effect effect)
    {
        _effect = effect;
        _icon = Kit.Icon(Kit.IconOf(effect.Kind), 12, Ink);
        Children.Add(_body);
        if (effect.Kind == FxKind.Fade) Children.Add(_wedge = new Polygon { Opacity = 0.22 });
        Children.Add(_gaps);
        _label.Children.Add(_icon); _label.Children.Add(_name);
        Children.Add(_label);
        Rectangle Line(HorizontalAlignment side) => new() { Width = 1, Opacity = 0.6, HorizontalAlignment = side, Margin = new Thickness(3, 5, 3, 5) };
        if (!effect.Whole) { Children.Add(_left = Line(HorizontalAlignment.Left)); Children.Add(_right = Line(HorizontalAlignment.Right)); }
        IsHitTestVisible = false;
    }

    protected override Microsoft.UI.Xaml.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer(this);

    public void Show(double width, double height, double hidden, bool picked, bool ghost, IEnumerable<(double x, double w)> gaps)
    {
        (Width, Height) = (width, height);
        var ink = picked ? Kit.Brush("OnAccent") : Ink;
        _body.Fill = picked ? Kit.Brush("Accent") : Fill;
        _body.Stroke = picked || ghost ? Kit.Brush("Accent") : Edge;
        _body.StrokeDashArray = ghost ? [3, 2] : null;
        Opacity = ghost ? 0.85 : 1;
        _icon.Stroke = _name.Foreground = ink;
        _name.Text = Kit.NameOf(_effect);
        _label.Margin = new Thickness(9 + Math.Min(hidden, Math.Max(0, width - 40)), 0, 6, 0);
        _name.MaxWidth = Math.Max(0, width - 34 - Math.Min(hidden, Math.Max(0, width - 40)));
        _label.Visibility = width > 24 ? Visibility.Visible : Visibility.Collapsed;
        if (_wedge != null) { _wedge.Fill = ink; _wedge.Points = _effect.Out ? [new(0, 0), new(width, height), new(0, height)] : [new(0, height), new(width, 0), new(width, height)]; }
        if (_left != null) { _left.Fill = ink; _left.Visibility = width > 12 && !(_effect.Kind == FxKind.Fade && !_effect.Out) ? Visibility.Visible : Visibility.Collapsed; }
        if (_right != null) { _right.Fill = ink; _right.Visibility = width > 12 && !(_effect.Kind == FxKind.Fade && _effect.Out) ? Visibility.Visible : Visibility.Collapsed; }
        _gaps.Children.Clear();
        foreach (var (x, w) in gaps)
        {
            var r = new Rectangle { Width = w, Height = height, Fill = Stripes };
            Canvas.SetLeft(r, x);
            _gaps.Children.Add(r);
        }
        AutomationProperties.SetName(this, FormattableString.Invariant($"{_effect.Kind} {_effect.Start:0.00}-{_effect.End:0.00}"));
    }
}
