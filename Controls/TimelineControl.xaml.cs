using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using zip.Models;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace zip.Controls;

public sealed partial class TimelineControl : UserControl
{
    private static readonly UISettings Ui = new();
    private static readonly SolidColorBrush White = new(Colors.White), HandleStroke = new(Color.FromArgb(120, 0, 0, 0)),
        KeyFill = new(Color.FromArgb(150, 255, 185, 0)), PlayheadFill = new(Color.FromArgb(255, 255, 90, 90));
    private static readonly double[] RulerSteps = [0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800, 3600];
    private const double RulerH = 22, TrackTop = 28, TrackH = 40, HandleW = 10, HitPx = 10;

    private double _duration = 1, _fps = 25, _position, _zoom = 1;
    private double[] _keyframes = [];
    private bool _showKeyframes, _compact, _seeking;
    private CutSegment? _selected;
    private ObservableCollection<CutSegment> _segments = new();
    private Rectangle? _playhead;
    private (CutSegment seg, bool isStart)? _drag;

    public event Action<double>? SeekRequested;
    public event Action<CutSegment?>? SelectionChanged;
    public event Action? SegmentEdited;

    public TimelineControl()
    {
        InitializeComponent();
        ActualThemeChanged += (_, _) => Redraw();
        Scroller.ViewChanged += (_, _) => { if (_showKeyframes && !_compact && _keyframes.Length > 0) Redraw(); };
    }

    public ObservableCollection<CutSegment> Segments
    {
        get => _segments;
        set
        {
            _segments.CollectionChanged -= OnSegmentsChanged;
            _segments = value;
            _segments.CollectionChanged += OnSegmentsChanged;
            Redraw();
        }
    }

    private void OnSegmentsChanged(object? s, NotifyCollectionChangedEventArgs e)
    {
        foreach (CutSegment c in e.NewItems ?? Array.Empty<CutSegment>()) c.PropertyChanged += OnSegProp;
        foreach (CutSegment c in e.OldItems ?? Array.Empty<CutSegment>()) c.PropertyChanged -= OnSegProp;
        Redraw();
    }
    private void OnSegProp(object? s, PropertyChangedEventArgs e) { if (e.PropertyName is "Start" or "End") Redraw(); }

    public double Duration { get => _duration; set { _duration = Math.Max(0.001, value); Redraw(); } }
    public double Fps { get => _fps; set => _fps = value > 0 ? value : 25; }
    public double[] Keyframes { get => _keyframes; set { _keyframes = value; Redraw(); } }
    public bool ShowKeyframes { get => _showKeyframes; set { _showKeyframes = value; Redraw(); } }
    public bool SnapToKeyframes { get; set; }

    public bool Compact { get => _compact; set { _compact = value; Surface.Height = value ? 56 : 88; Redraw(); } }
    public double Zoom { get => _zoom; set { _zoom = Math.Clamp(value, 1, 200); Redraw(); } }
    public double Position { get => _position; set { _position = value; UpdatePlayhead(true); } }

    public CutSegment? Selected
    {
        get => _selected;
        set { if (_selected != value) { _selected = value; Redraw(); SelectionChanged?.Invoke(value); } }
    }

    private double ViewW => Math.Max(100, Scroller.ViewportWidth > 0 ? Scroller.ViewportWidth : ActualWidth);
    private double Pps => ViewW * _zoom / _duration;
    private double X(double t) => t * Pps;
    private double Top => _compact ? 8 : TrackTop;
    private double TrackHeight => _compact ? 40 : TrackH;

    private static Brush Res(string key, Color fallback) =>
        Application.Current.Resources.TryGetValue(key, out var v) && v is Brush b ? b : new SolidColorBrush(fallback);

    private void Scroller_SizeChanged(object sender, SizeChangedEventArgs e) => Redraw();

    private T Add<T>(T el, double left, double top) where T : UIElement
    {
        Canvas.SetLeft(el, left); Canvas.SetTop(el, top);
        Surface.Children.Add(el);
        return el;
    }

    public void Redraw()
    {
        if (!IsLoaded && ActualWidth == 0) return;
        Surface.Children.Clear();
        _playhead = null;
        double w = ViewW * _zoom, top = Top, h = TrackHeight;
        Surface.Width = w;
        var accent = Ui.GetColorValue(UIColorType.Accent);

        if (!_compact)
        {
            double step = RulerSteps.FirstOrDefault(s => s * Pps >= 70, RulerSteps[^1]);
            var tick = Res("TextFillColorTertiaryBrush", Colors.Gray); var text = Res("TextFillColorSecondaryBrush", Colors.Gray);
            for (double t = 0; t <= _duration + 1e-6; t += step)
            {
                Add(new Rectangle { Width = 1, Height = 6, Fill = tick }, X(t), RulerH - 6);
                Add(new TextBlock { Text = Fmt.Time(t, step < 1), FontSize = 11, Foreground = text }, X(t) + 4, 0);
            }
        }

        Add(new Rectangle
        {
            Width = w, Height = h, RadiusX = 6, RadiusY = 6,
            Fill = Res("ControlFillColorDefaultBrush", Color.FromArgb(40, 128, 128, 128)),
            Stroke = Res("ControlStrokeColorDefaultBrush", Color.FromArgb(60, 128, 128, 128)), StrokeThickness = 1
        }, 0, top);

        if (_showKeyframes && !_compact && _keyframes.Length > 0)
        {
            double from = Scroller.HorizontalOffset - 20, to = from + Math.Max(Scroller.ViewportWidth, ActualWidth) + 40, last = -100;
            for (int i = LowerBound(from / Pps); i < _keyframes.Length && X(_keyframes[i]) <= to; i++)
            {
                double x = X(_keyframes[i]);
                if (x - last < 3) continue;
                last = x;
                Add(new Rectangle { Width = 1.5, Height = 10, Fill = KeyFill }, x, top + h + 4);
            }
        }

        int n = 0;
        foreach (var s in _segments)
        {
            n++;
            bool sel = s == _selected || _segments.Count == 1;
            var body = Add(new Rectangle
            {
                Width = Math.Max(2, X(s.End) - X(s.Start)), Height = h, RadiusX = 6, RadiusY = 6,
                Fill = new SolidColorBrush(Color.FromArgb(sel ? (byte)200 : (byte)110, accent.R, accent.G, accent.B)),
                Stroke = sel ? White : null, StrokeThickness = sel ? 1.5 : 0
            }, X(s.Start), top);
            if (!_compact && body.Width > 28)
                Add(new TextBlock { Text = $"#{n}", FontSize = 12, Foreground = White, IsHitTestVisible = false }, X(s.Start) + 14, top + 11);
            foreach (var edge in new[] { s.Start, s.End })
                Add(new Rectangle
                {
                    Width = HandleW, Height = h + 8, RadiusX = 3, RadiusY = 3, Fill = White, Opacity = sel ? 1 : 0.7, Stroke = HandleStroke, StrokeThickness = 1
                }, X(edge) - (edge == s.Start ? 0 : HandleW), top - 4);
        }
        UpdatePlayhead(false);
    }

    private void UpdatePlayhead(bool follow)
    {
        if (!IsLoaded && ActualWidth == 0) return;
        _playhead ??= Add(new Rectangle { Width = 2, Height = Surface.Height, Fill = PlayheadFill, IsHitTestVisible = false }, 0, 0);
        double x = X(_position);
        Canvas.SetLeft(_playhead, x - 1);
        if (follow && !_seeking && _drag == null && _zoom > 1)
        {
            double off = Scroller.HorizontalOffset;
            if (x < off || x > off + Scroller.ViewportWidth - 20)
                Scroller.ChangeView(Math.Max(0, x - Scroller.ViewportWidth * 0.2), null, null, true);
        }
    }

    private double TimeAt(PointerRoutedEventArgs e) => Math.Clamp(e.GetCurrentPoint(Surface).Position.X / Pps, 0, _duration);

    private int LowerBound(double t)
    {
        int lo = 0, hi = _keyframes.Length;
        while (lo < hi) { int mid = (lo + hi) / 2; if (_keyframes[mid] < t) lo = mid + 1; else hi = mid; }
        return lo;
    }

    private double Snap(double t)
    {
        if (SnapToKeyframes && _keyframes.Length > 0)
        {
            int i = LowerBound(t);
            double k = i == 0 ? _keyframes[0] : i == _keyframes.Length || t - _keyframes[i - 1] <= _keyframes[i] - t ? _keyframes[i - 1] : _keyframes[i];
            if (Math.Abs(k - t) * Pps < 14) return k;
        }
        return Math.Round(t * _fps) / _fps;
    }

    private void Surface_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(Surface).Position;
        foreach (var s in _segments.OrderByDescending(s => s == _selected))
            foreach (bool isStart in new[] { true, false })
                if (Math.Abs(pt.X - X(isStart ? s.Start : s.End)) <= HitPx)
                {
                    Selected = s; _drag = (s, isStart); Surface.CapturePointer(e.Pointer);
                    return;
                }
        if (!_compact && pt.Y >= Top && pt.Y <= Top + TrackHeight && _segments.LastOrDefault(s => pt.X >= X(s.Start) && pt.X <= X(s.End)) is { } hit)
            Selected = hit;
        _seeking = true;
        Surface.CapturePointer(e.Pointer);
        SeekRequested?.Invoke(TimeAt(e));
    }

    private void Surface_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_drag is { } d)
        {
            double t = Snap(TimeAt(e)), min = 1.0 / _fps;
            if (d.isStart) d.seg.Start = Math.Min(t, d.seg.End - min);
            else d.seg.End = Math.Max(t, d.seg.Start + min);
            SeekRequested?.Invoke(d.isStart ? d.seg.Start : d.seg.End);
            SegmentEdited?.Invoke();
        }
        else if (_seeking) SeekRequested?.Invoke(TimeAt(e));
        else
        {
            double x = e.GetCurrentPoint(Surface).Position.X;
            bool near = _segments.Any(s => Math.Abs(x - X(s.Start)) <= HitPx || Math.Abs(x - X(s.End)) <= HitPx);
            ProtectedCursor = InputSystemCursor.Create(near ? InputSystemCursorShape.SizeWestEast : InputSystemCursorShape.Arrow);
        }
    }

    private void Surface_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _drag = null; _seeking = false;
        Surface.ReleasePointerCaptures();
    }

    private void Scroller_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        int delta = e.GetCurrentPoint(Scroller).Properties.MouseWheelDelta;
        if ((e.KeyModifiers & VirtualKeyModifiers.Control) != 0)
        {
            double anchorT = e.GetCurrentPoint(Surface).Position.X / Pps, viewX = e.GetCurrentPoint(Scroller).Position.X;
            Zoom = _zoom * (delta > 0 ? 1.25 : 0.8);
            Scroller.ChangeView(Math.Max(0, anchorT * Pps - viewX), null, null, true);
        }
        else Scroller.ChangeView(Scroller.HorizontalOffset - delta, null, null, true);
        e.Handled = true;
    }
}
