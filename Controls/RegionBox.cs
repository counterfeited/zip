using FlowCut.Models;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace FlowCut.Controls;

public sealed class RegionBox : Grid
{
    private const double MinSize = 0.04;

    private readonly Region _region;
    private readonly Canvas _layer;
    private readonly Action _changed;
    private readonly Border _body;
    private readonly Rectangle[] _handles = new Rectangle[4];
    private int _drag = -1;
    private Windows.Foundation.Point _start;
    private (double x, double y, double w, double h) _origin;

    public RegionBox(Region region, Canvas layer, Color color, Action changed)
    {
        _region = region; _layer = layer; _changed = changed;
        var brush = new SolidColorBrush(color);
        _body = new Border
        {
            BorderBrush = brush, BorderThickness = new Thickness(2), Background = new SolidColorBrush(Color.FromArgb(0x22, color.R, color.G, color.B)),
        };
        _body.PointerPressed += (s, e) => Begin(0, e);
        _body.PointerMoved += Move;
        _body.PointerReleased += End;
        _body.PointerCanceled += End;
        Children.Add(_body);

        for (int i = 0; i < 4; i++)
        {
            var h = _handles[i] = new Rectangle
            {
                Width = 12, Height = 12, Fill = brush, Stroke = new SolidColorBrush(Colors.White), StrokeThickness = 1,
                HorizontalAlignment = i % 2 == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                VerticalAlignment = i < 2 ? VerticalAlignment.Top : VerticalAlignment.Bottom,
                Margin = new Thickness(-6),
            };
            int k = i + 1;
            h.PointerPressed += (s, e) => Begin(k, e);
            h.PointerMoved += Move;
            h.PointerReleased += End;
            h.PointerCanceled += End;
            Children.Add(h);
        }
        Visibility = Visibility.Collapsed;
    }

    public void Sync(bool show)
    {
        Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show || _layer.Width <= 0 || _layer.Height <= 0) return;
        Width = Math.Max(8, _region.W * _layer.Width); Height = Math.Max(8, _region.H * _layer.Height);
        Canvas.SetLeft(this, _region.X * _layer.Width); Canvas.SetTop(this, _region.Y * _layer.Height);
    }

    private void Begin(int part, PointerRoutedEventArgs e)
    {
        var target = (UIElement)(part == 0 ? _body : _handles[part - 1]);
        if (!target.CapturePointer(e.Pointer)) return;
        _drag = part;
        _start = e.GetCurrentPoint(_layer).Position;
        _origin = (_region.X, _region.Y, _region.W, _region.H);
        e.Handled = true;
    }

    private void Move(object sender, PointerRoutedEventArgs e)
    {
        if (_drag < 0 || _layer.Width <= 0 || _layer.Height <= 0) return;
        var p = e.GetCurrentPoint(_layer).Position;
        double dx = (p.X - _start.X) / _layer.Width, dy = (p.Y - _start.Y) / _layer.Height;
        var (x, y, w, h) = _origin;
        if (_drag == 0)
        {
            _region.X = Math.Clamp(x + dx, 0, 1 - w);
            _region.Y = Math.Clamp(y + dy, 0, 1 - h);
        }
        else
        {
            bool left = _drag is 1 or 3, top = _drag is 1 or 2;
            double x0 = x, y0 = y, x1 = x + w, y1 = y + h;
            if (left) x0 = Math.Clamp(x + dx, 0, x1 - MinSize); else x1 = Math.Clamp(x + w + dx, x0 + MinSize, 1);
            if (top) y0 = Math.Clamp(y + dy, 0, y1 - MinSize); else y1 = Math.Clamp(y + h + dy, y0 + MinSize, 1);
            _region.X = x0; _region.Y = y0; _region.W = x1 - x0; _region.H = y1 - y0;
        }
        Sync(true);
        _changed();
        e.Handled = true;
    }

    private void End(object sender, PointerRoutedEventArgs e)
    {
        if (_drag < 0) return;
        _drag = -1;
        ((UIElement)sender).ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }
}
