using zip.Models;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace zip.Controls;

// Something on the video that can be dragged around: a box, or text.
public abstract partial class Mark(Effect effect, Canvas layer, Action pressed, Action changed, Action done) : Grid
{
    protected readonly Effect Effect = effect;
    protected readonly Canvas Layer = layer;
    protected readonly Action Pressed = pressed, Changed = changed, Done = done;

    public abstract bool Held { get; }
    public abstract void Place(Rect area, bool picked);
}

public sealed partial class RegionBox : Mark
{
    private const double MinSize = 0.04, Reach = 18;

    private readonly Region _region;
    private readonly Func<double> _time;
    private readonly Border _body = new() { BorderThickness = new Thickness(1), Background = new SolidColorBrush(Colors.Transparent) };
    private readonly Grid[] _handles = new Grid[4];

    private int _drag = -1;
    private bool _moved;
    private Point _start;
    private (double x, double y, double w, double h) _origin;
    private (double x, double y) _held;
    private double? _recorded;

    // Width divided by height, both as fractions of the frame. 0 lets the box take any shape.
    public double Shape { get; set; }
    public override bool Held => _drag >= 0;

    public RegionBox(Effect effect, Canvas layer, Func<double> time, Action pressed, Action changed, Action done) : base(effect, layer, pressed, changed, done)
    {
        (_region, _time) = (effect.Area!, time);
        Wire(_body, 0);
        Children.Add(_body);
        for (int i = 0; i < 4; i++)
        {
            var h = _handles[i] = new Grid
            {
                Width = Reach, Height = Reach, Background = new SolidColorBrush(Colors.Transparent), Margin = new Thickness(-Reach / 2),
                HorizontalAlignment = i % 2 == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                VerticalAlignment = i < 2 ? VerticalAlignment.Top : VerticalAlignment.Bottom,
                Children = { new Rectangle { Width = 7, Height = 7, Fill = Kit.Brush("Accent") } },
            };
            Wire(h, i + 1);
            Children.Add(h);
        }
    }

    private void Wire(UIElement e, int part)
    {
        e.PointerPressed += (_, a) => Begin(part, a);
        e.PointerMoved += Move;
        e.PointerReleased += End;
        e.PointerCanceled += End;
        e.PointerCaptureLost += End;
    }

    public override void Place(Rect area, bool picked)
    {
        _body.BorderBrush = picked ? Kit.Brush("Accent") : null;
        foreach (var h in _handles) h.Visibility = picked ? Visibility.Visible : Visibility.Collapsed;
        if (!(Layer.Width > 0 && Layer.Height > 0)) return;
        var (x, y) = _drag >= 0 ? _held : _region.At(_time());
        Width = Math.Max(8, _region.W * Layer.Width); Height = Math.Max(8, _region.H * Layer.Height);
        Canvas.SetLeft(this, x * Layer.Width); Canvas.SetTop(this, y * Layer.Height);
    }

    // While the box is held and the video plays, every moment gets a point, so the box can be steered along with something.
    public void Record()
    {
        if (_drag != 0 || !_region.Moves) return;
        double t = _time();
        _recorded = _region.RecordKey(_recorded ?? t, t, _held.x, _held.y, 0.1);
        _moved = true;
        Changed();
    }

    private void Put(double x, double y, double tolerance)
    {
        _held = (x, y);
        if (_recorded != null) return;
        if (_region.Moves) _region.SetKey(_time(), x, y, tolerance);
        else (_region.X, _region.Y) = (x, y);
    }

    public static void Fit(Region r, double shape)
    {
        if (shape <= 0) return;
        double w = r.W, h = w / shape;
        if (h > 1) { h = 1; w = shape; }
        if (w > 1) { w = 1; h = 1 / shape; }
        r.X = Math.Clamp(r.X + (r.W - w) / 2, 0, 1 - w); r.Y = Math.Clamp(r.Y + (r.H - h) / 2, 0, 1 - h);
        r.W = w; r.H = h;
    }

    private void Begin(int part, PointerRoutedEventArgs e)
    {
        var target = (UIElement)(part == 0 ? _body : _handles[part - 1]);
        var p = e.GetCurrentPoint(Layer);
        if (!p.Properties.IsLeftButtonPressed || !target.CapturePointer(e.Pointer)) return;
        e.Handled = true;
        Grab(part, p.Position);
    }

    private void Grab(int part, Point p)
    {
        Pressed();
        _drag = part;
        _recorded = null;
        _moved = false;
        _start = p;
        _held = _region.At(_time());
        _origin = (_held.x, _held.y, _region.W, _region.H);
    }

    private void Move(object sender, PointerRoutedEventArgs e)
    {
        if (_drag < 0 || !(Layer.Width > 0 && Layer.Height > 0)) return;
        e.Handled = true;
        DragTo(e.GetCurrentPoint(Layer).Position);
    }

    private void DragTo(Point p)
    {
        if (!_moved && Math.Abs(p.X - _start.X) + Math.Abs(p.Y - _start.Y) < 3) return;
        _moved = true;
        double dx = (p.X - _start.X) / Layer.Width, dy = (p.Y - _start.Y) / Layer.Height;
        var (x, y, w, h) = _origin;
        if (_drag == 0) Put(Math.Clamp(x + dx, 0, 1 - w), Math.Clamp(y + dy, 0, 1 - h), 0.02);
        else
        {
            bool left = _drag is 1 or 3, top = _drag is 1 or 2;
            double x0 = x, y0 = y, x1 = x + w, y1 = y + h;
            if (left) x0 = Math.Clamp(x + dx, 0, x1 - MinSize); else x1 = Math.Clamp(x + w + dx, x0 + MinSize, 1);
            if (top) y0 = Math.Clamp(y + dy, 0, y1 - MinSize); else y1 = Math.Clamp(y + h + dy, y0 + MinSize, 1);
            if (Shape > 0)
            {
                // Follow the pointer's width, limited by the room there is in both directions from the fixed corner.
                double roomX = left ? x1 : 1 - x0, roomY = top ? y1 : 1 - y0, most = Math.Min(roomX, roomY * Shape);
                double nw = Math.Clamp(Math.Max(x1 - x0, (y1 - y0) * Shape), Math.Min(most, Math.Max(MinSize, MinSize * Shape)), most), nh = nw / Shape;
                if (left) x0 = x1 - nw; else x1 = x0 + nw;
                if (top) y0 = y1 - nh; else y1 = y0 + nh;
            }
            _region.W = x1 - x0; _region.H = y1 - y0;
            foreach (var k in _region.Keys) { k.X = Math.Min(k.X, 1 - _region.W); k.Y = Math.Min(k.Y, 1 - _region.H); }
            Put(x0, y0, 0.02);
        }
        Changed();
    }

    private void End(object sender, PointerRoutedEventArgs e)
    {
        if (_drag < 0) return;
        e.Handled = true;
        LetGo();
        ((UIElement)sender).ReleasePointerCapture(e.Pointer);
    }

    private void LetGo()
    {
        if (_recorded != null) Record();
        _drag = -1;
        if (_moved) Done();
    }
}

public sealed partial class TextMark : Mark
{
    private readonly Border _box = new() { BorderThickness = new Thickness(1) };
    private readonly TextBlock _text = new() { FontFamily = new FontFamily("Segoe UI"), FontWeight = Microsoft.UI.Text.FontWeights.Normal, IsHitTestVisible = false };
    private Point _start, _origin;
    private Rect _area;
    private bool _held, _moved;
    private string _color = "";

    public override bool Held => _held;

    public TextMark(Effect effect, Canvas layer, Action pressed, Action changed, Action done) : base(effect, layer, pressed, changed, done)
    {
        _box.Child = _text;
        Children.Add(_box);
        PointerPressed += Begin;
        PointerMoved += Move;
        PointerReleased += End;
        PointerCanceled += End;
        PointerCaptureLost += End;
        SizeChanged += (_, _) => Put();
    }

    public override void Place(Rect area, bool picked)
    {
        _area = area;
        double size = Math.Max(4, area.Height * Effect.Size / 100);
        _text.Text = Effect.Text ?? "";
        _text.FontSize = size;
        if (_color != Effect.Color) _text.Foreground = new SolidColorBrush(Parse(_color = Effect.Color));
        _box.Padding = new Thickness(Effect.Box ? size / 3 : 0);
        _box.Background = new SolidColorBrush(Effect.Box ? Windows.UI.Color.FromArgb(0x80, 0, 0, 0) : Colors.Transparent);
        _box.BorderBrush = picked ? Kit.Brush("Accent") : null;
        Put();
    }

    public static Windows.UI.Color Parse(string hex) => Windows.UI.Color.FromArgb(255, Convert.ToByte(hex[0..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16));

    private void Put()
    {
        Canvas.SetLeft(this, _area.X + Math.Clamp(Effect.X * _area.Width - ActualWidth / 2, 0, Math.Max(0, _area.Width - ActualWidth)));
        Canvas.SetTop(this, _area.Y + Math.Clamp(Effect.Y * _area.Height - ActualHeight / 2, 0, Math.Max(0, _area.Height - ActualHeight)));
    }

    private void Begin(object sender, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(Layer);
        if (!p.Properties.IsLeftButtonPressed || !CapturePointer(e.Pointer)) return;
        e.Handled = true;
        Pressed();
        (_held, _moved, _start) = (true, false, p.Position);
        // From where it's shown, which isn't where it's set when it's pushed in from an edge.
        _origin = new(Canvas.GetLeft(this) + ActualWidth / 2, Canvas.GetTop(this) + ActualHeight / 2);
    }

    private void Move(object sender, PointerRoutedEventArgs e)
    {
        if (!_held || !(_area.Width > 0 && _area.Height > 0)) return;
        e.Handled = true;
        var p = e.GetCurrentPoint(Layer).Position;
        if (!_moved && Math.Abs(p.X - _start.X) + Math.Abs(p.Y - _start.Y) < 3) return;
        _moved = true;
        Effect.X = Math.Clamp((_origin.X + p.X - _start.X - _area.X) / _area.Width, 0, 1);
        Effect.Y = Math.Clamp((_origin.Y + p.Y - _start.Y - _area.Y) / _area.Height, 0, 1);
        Changed();
    }

    private void End(object sender, PointerRoutedEventArgs e)
    {
        if (!_held) return;
        _held = false;
        ReleasePointerCapture(e.Pointer);
        e.Handled = true;
        if (_moved) Done();
    }
}
