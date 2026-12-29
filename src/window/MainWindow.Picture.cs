using zip.Controls;
using zip.Models;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace zip;

// Shows the effects on the video the way the export will make them.
public sealed partial class MainWindow
{
    private readonly Dictionary<Effect, Mark> _marks = [];
    private readonly Rectangle[] _shade = new Rectangle[4];
    private List<Effect> _live = [];
    private bool _look;
    private CanvasRenderTarget? _frame, _small;
    private int _frameQueued;
    private readonly Dictionary<Effect, (float amount, ICanvasImage image, IDisposable[] all)> _obscured = [];
    private readonly object _frameLock = new();

    private void InitPicture()
    {
        for (int i = 0; i < 4; i++) Layer.Children.Add(_shade[i] = new() { Fill = Kit.Brush("Under"), IsHitTestVisible = false });
    }

    // The effects that can be seen at a time.
    private List<Effect> LiveAt(double t)
    {
        if (!Advanced || _clip == null) return [];
        var seg = Edit.At(t);
        // Standing at the very end of a segment still shows what's on its last frame.
        bool last = seg != null && t >= seg.End - 0.0005;
        return Edit.Effects.Where(e => e.Picture && (e.Whole ? seg != null && e.Segment == seg : t >= e.Start - 0.0005 && (t < e.End - 0.0005 || last && Math.Abs(e.End - t) < 0.001))).ToList();
    }

    private void Video_SizeChanged(object s, SizeChangedEventArgs e)
    {
        // A video that's turned is scaled up, and the black around it would cover the rest of the window.
        VideoHost.Clip = new Microsoft.UI.Xaml.Media.RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
        if (_ready) ShowPicture(_info != null ? Pos : 0);
    }

    private void ShowPicture(double t)
    {
        _live = LiveAt(t);
        var turn = _live.FirstOrDefault(e => e.Kind == FxKind.Rotate);
        var crop = _live.FirstOrDefault(e => e.Kind == FxKind.Crop);
        double w = VideoHost.ActualWidth, h = VideoHost.ActualHeight, scale = 1;
        bool turned = turn?.Rotate is 90 or 270, seen = _info is { Width: > 0, Height: > 0 } && w > 0 && h > 0;
        if (seen)
        {
            double vw = _info!.Width, vh = _info.Height, plain = Math.Min(w / vw, h / vh), fit = turned ? Math.Min(w / vh, h / vw) : plain;
            scale = fit / plain;
            Layer.Width = DropFrame.Width = (turned ? vh : vw) * fit; Layer.Height = DropFrame.Height = (turned ? vw : vh) * fit;
        }
        Layer.Visibility = If(seen);
        foreach (var m in new[] { PreviewTransform, LookTransform })
        {
            m.Rotation = turn?.Rotate ?? 0;
            m.ScaleX = (turn?.FlipH == true ? -1 : 1) * scale; m.ScaleY = (turn?.FlipV == true ? -1 : 1) * scale;
        }

        var area = crop?.Area is { } c && seen ? new Rect(c.X * Layer.Width, c.Y * Layer.Height, c.W * Layer.Width, c.H * Layer.Height) : new Rect(0, 0, seen ? Layer.Width : 0, seen ? Layer.Height : 0);
        PlaceShade(area, crop != null && seen, crop != null && crop == Timeline.Picked);
        PlaceMarks(seen ? area : default);

        double dark = 0;
        foreach (var f in _live.Where(e => e.Kind == FxKind.Fade)) dark = Math.Max(dark, FadeAt(f, t));
        FadeShade.Opacity = dark;
        SetLook(Advanced && Edit.Effects.Any(e => e.Kind is FxKind.Blur or FxKind.Pixelate || e.Kind == FxKind.Look && e.Active));
        if (_look && !IsPlaying) LookCanvas.Invalidate();
    }

    // How much of the picture and sound a fade takes away at a time.
    private static double FadeAt(Effect f, double t) => Math.Clamp(f.Out ? (t - f.Start) / f.Length : 1 - (t - f.Start) / f.Length, 0, 1);

    // Covers what a crop leaves out. While it's being edited, what's left out can still be made out.
    private void PlaceShade(Rect c, bool show, bool editing)
    {
        double w = Layer.Width, h = Layer.Height;
        foreach (var r in _shade) { r.Visibility = If(show); r.Opacity = editing ? 0.72 : 1; }
        if (!show) return;
        (double x, double y, double w, double h)[] sides = [(-1, -1, w + 2, c.Top + 1), (-1, c.Bottom, w + 2, h - c.Bottom + 1), (-1, c.Top, c.Left + 1, c.Height), (c.Right, c.Top, w - c.Right + 1, c.Height)];
        for (int i = 0; i < 4; i++)
        {
            Canvas.SetLeft(_shade[i], sides[i].x); Canvas.SetTop(_shade[i], sides[i].y);
            _shade[i].Width = Math.Max(0, sides[i].w); _shade[i].Height = Math.Max(0, sides[i].h);
        }
    }

    private void PlaceMarks(Rect area)
    {
        // A crop only gets in the way when it isn't the one being edited.
        var wanted = _live.Where(e => e.Kind == FxKind.Text || e.Area != null && !e.Area.Full && (e.Kind != FxKind.Crop || e == Timeline.Picked)).ToHashSet();
        foreach (var (e, mark) in _marks.Where(m => !wanted.Contains(m.Key) && !m.Value.Held).ToList()) { Layer.Children.Remove(mark); _marks.Remove(e); }
        foreach (var e in wanted)
        {
            if (!_marks.TryGetValue(e, out var mark))
            {
                void Pressed() => PickEffect(e, false);
                void Changed() { ShowEdit(); UpdateTimes(); }
                void Done() { ShowPanel(); CommitEdit(); }
                mark = _marks[e] = e.Kind == FxKind.Text ? new TextMark(e, Layer, Pressed, Changed, Done) : new RegionBox(e, Layer, () => Pos, Pressed, Changed, Done);
                Canvas.SetZIndex(mark, e.Kind switch { FxKind.Crop => 1, FxKind.Text => 3, _ => 2 });
                Layer.Children.Add(mark);
            }
            if (mark is RegionBox box && e.Kind == FxKind.Crop) box.Shape = CropRatio(e);
            mark.Place(area, e == Timeline.Picked);
        }
    }

    private void RecordMarks() { foreach (var box in _marks.Values.OfType<RegionBox>().ToList()) box.Record(); }

    private static readonly double[] CropShapes = [0, 16 / 9.0, 9 / 16.0, 1, 4 / 5.0, 4 / 3.0];

    // The crop shape as a share of the frame's width over a share of its height, which is what the box works in.
    private double CropRatio(Effect crop)
    {
        if (_info is not { Width: > 0, Height: > 0 } i || crop.Shape <= 0) return 0;
        bool turned = Edit.Of(crop.Segment, FxKind.Rotate)?.Rotate is 90 or 270;
        return CropShapes[Math.Min(crop.Shape, CropShapes.Length - 1)] * (turned ? (double)i.Width / i.Height : (double)i.Height / i.Width);
    }

    private void SetLook(bool on)
    {
        if (_look == on) return;
        _look = on;
        if (on) { Player.SetMediaPlayer(null); _mp.IsVideoFrameServerEnabled = true; }
        else { _mp.IsVideoFrameServerEnabled = false; Player.SetMediaPlayer(_mp); }
        ShowLookCanvas();
        if (_mp.Source == null || IsPlaying) return;
        if (on)
        {
            // The picture from last time is out of date, so fill in with a cached one until the player hands over a new one.
            lock (_frameLock) { _frame?.Dispose(); _frame = null; }
            if (_clip is { } c && _partIdx < c.Parts.Count && CachedFrame(c.Parts[_partIdx], LocalPos) is { } jpeg) { _scrubbing = true; ShowScrub(jpeg); }
        }
        LocalPos = LocalPos;
    }

    // The player keeps announcing a frame until it's collected, so collect it right away and redraw once.
    private void OnFrame()
    {
        if (!_look || Interlocked.Exchange(ref _frameQueued, 1) == 1) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            _frameQueued = 0;
            if (!_look) return;
            GrabFrame();
            if (!_detour) LookCanvas.Invalidate();
        });
    }

    private void GrabFrame()
    {
        lock (_frameLock)
        {
            int w = (int)_mp.PlaybackSession.NaturalVideoWidth, h = (int)_mp.PlaybackSession.NaturalVideoHeight;
            if (w <= 0 || h <= 0) return;
            if (_frame == null || (int)_frame.SizeInPixels.Width != w || (int)_frame.SizeInPixels.Height != h)
            {
                _frame?.Dispose();
                _frame = new CanvasRenderTarget(CanvasDevice.GetSharedDevice(), w, h, 96);
            }
            try { _mp.CopyFrameToVideoSurface(_frame); } catch { }
        }
    }

    private static Matrix5x4 LookMatrix(double sat, double c, double brightness)
    {
        double off = 0.5 - 0.5 * c + brightness;
        float[] l = [0.299f, 0.587f, 0.114f];
        float M(int i, int j) => (float)(c * ((i == j ? sat : 0) + (1 - sat) * l[i]));
        return new Matrix5x4
        {
            M11 = M(0, 0), M12 = M(0, 1), M13 = M(0, 2), M21 = M(1, 0), M22 = M(1, 1), M23 = M(1, 2), M31 = M(2, 0), M32 = M(2, 1), M33 = M(2, 2), M44 = 1,
            M51 = (float)off, M52 = (float)off, M53 = (float)off,
        };
    }

    private void LookCanvas_Draw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        lock (_frameLock)
        {
            if ((_scrub ?? _frame) is not { } frame) return;
            double fw = frame.Size.Width, fh = frame.Size.Height;
            double dpi = sender.DpiScale, scale = Math.Min(sender.ActualWidth / fw, sender.ActualHeight / fh), dw = fw * scale, dh = fh * scale;
            double dx = (sender.ActualWidth - dw) / 2, dy = (sender.ActualHeight - dh) / 2;
            int sw = Math.Max(1, (int)Math.Round(Math.Min(fw, dw * dpi))), sh = Math.Max(1, (int)Math.Round(sw * fh / fw));
            if (_small == null || (int)_small.SizeInPixels.Width != sw || (int)_small.SizeInPixels.Height != sh)
            {
                DisposeObscured();
                _small?.Dispose();
                _small = new CanvasRenderTarget(CanvasDevice.GetSharedDevice(), sw, sh, 96);
            }
            var looks = new List<ColorMatrixEffect>();
            ICanvasImage picture = frame;
            foreach (var e in _live.Where(e => e.Kind == FxKind.Look && e.Active))
            {
                var fx = new ColorMatrixEffect { Source = picture, ColorMatrix = LookMatrix(e.Grayscale ? 0 : e.Saturation, e.Contrast, e.Brightness), ClampOutput = true };
                looks.Add(fx);
                picture = fx;
            }
            using (var sds = _small.CreateDrawingSession())
                sds.DrawImage(picture, new Rect(0, 0, sw, sh), new Rect(0, 0, fw, fh), 1f, CanvasImageInterpolation.Linear);
            foreach (var fx in looks) fx.Dispose();

            var ds = args.DrawingSession;
            ds.DrawImage(_small, new Rect(dx, dy, dw, dh), new Rect(0, 0, sw, sh));
            foreach (var e in _obscured.Keys.Where(e => !_live.Contains(e)).ToList()) Release(e);
            var obscuring = _live.Where(e => e.Kind == FxKind.Blur).Concat(_live.Where(e => e.Kind == FxKind.Pixelate)).ToList();
            if (obscuring.Count == 0) return;

            var turn = _live.FirstOrDefault(e => e.Kind == FxKind.Rotate);
            double ks = sw / fw, outH = turn?.Rotate is 90 or 270 ? fw : fh;
            ds.Transform = System.Numerics.Matrix3x2.CreateScale((float)(dw / sw)) * System.Numerics.Matrix3x2.CreateTranslation((float)dx, (float)dy);
            foreach (var e in obscuring) DrawRegion(ds, e, turn, sw, sh, Obscured(e, outH, ks));
            ds.Transform = System.Numerics.Matrix3x2.Identity;
        }
    }

    // The whole picture blurred or pixelated. Making it anew for every frame would be slow.
    private ICanvasImage Obscured(Effect e, double outH, double ks)
    {
        double strength = e.Area!.Strength / 100;
        float amount = e.Kind == FxKind.Blur ? (float)Math.Max(0.5, strength * outH * 0.03 * ks) : Math.Max(1f, (float)Math.Round(strength * outH * 0.06) * (float)ks);
        if (_obscured.TryGetValue(e, out var had)) { if (Math.Abs(had.amount - amount) < 0.01) return had.image; Release(e); }
        if (e.Kind == FxKind.Blur)
        {
            var blur = new GaussianBlurEffect { Source = _small, BlurAmount = amount, BorderMode = EffectBorderMode.Hard };
            _obscured[e] = (amount, blur, [blur]);
            return blur;
        }
        var down = new ScaleEffect { Source = _small, Scale = new System.Numerics.Vector2(1f / amount), InterpolationMode = CanvasImageInterpolation.Linear, BorderMode = EffectBorderMode.Hard };
        var up = new ScaleEffect { Source = down, Scale = new System.Numerics.Vector2(amount), InterpolationMode = CanvasImageInterpolation.NearestNeighbor };
        _obscured[e] = (amount, up, [up, down]);
        return up;
    }

    private void Release(Effect e) { if (_obscured.Remove(e, out var had)) foreach (var d in had.all) d.Dispose(); }
    private void DisposeObscured() { foreach (var e in _obscured.Keys.ToList()) Release(e); }

    // The canvas is turned and flipped as a whole, so a box on the finished picture has to be turned back to find its place in the frame.
    private void DrawRegion(CanvasDrawingSession ds, Effect e, Effect? turn, double fw, double fh, ICanvasImage image)
    {
        var r = e.Area!;
        double u0 = 0, v0 = 0, du = 1, dv = 1;
        if (!r.Full)
        {
            var (x, y) = r.At(Pos);
            (u0, v0, du, dv) = (turn?.Rotate ?? 0) switch
            {
                90 => (y, 1 - x - r.W, r.H, r.W),
                180 => (1 - x - r.W, 1 - y - r.H, r.W, r.H),
                270 => (1 - y - r.H, x, r.H, r.W),
                _ => (x, y, r.W, r.H),
            };
            if (turn?.FlipH == true) u0 = 1 - u0 - du;
            if (turn?.FlipV == true) v0 = 1 - v0 - dv;
        }
        using var layer = ds.CreateLayer(1f, new Rect(u0 * fw, v0 * fh, du * fw, dv * fh));
        ds.DrawImage(image);
    }
}
