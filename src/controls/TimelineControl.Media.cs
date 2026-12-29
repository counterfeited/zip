using zip.Models;
using zip.Services;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Windows.Foundation;
using Windows.Graphics.DirectX;
using Windows.UI;

namespace zip.Controls;

// The thumbnails and waveform behind the track. Only the visible part is drawn, and only its thumbnails are read.
public sealed partial class TimelineControl
{
    private const int ThumbHeight = 72, MaxWorkers = 3, MaxThumbs = 700;

    private Clip? _clip;
    private FfmpegService? _media;
    private CancellationTokenSource _loadCts = new();
    private Task _frames = Task.CompletedTask, _peaks = Task.CompletedTask;
    private List<(Part part, int level, int index)> _wanted = [];
    private int _workers;

    public void ShowMedia(Clip? clip, FfmpegService media)
    {
        if (clip != _clip) { _loadCts.Cancel(); _loadCts = new CancellationTokenSource(); }
        _clip = clip; _media = media;
        _wanted = [];
        if (clip != null)
        {
            _frames = LoadFramesAsync(_frames, clip, media, _loadCts.Token);
            _peaks = LoadPeaksAsync(_peaks, clip, media, _loadCts.Token);
        }
        Backdrop.Invalidate();
    }

    // Each waits for the one before it, which may still be stopping and holding on to the same video.
    private async Task LoadPeaksAsync(Task before, Clip clip, FfmpegService media, CancellationToken ct)
    {
        await before;
        // The peaks come in on another thread, where controls can't be touched.
        var queue = DispatcherQueue;
        void Redraw() => queue.TryEnqueue(() => Backdrop.Invalidate());
        foreach (var part in clip.Parts.ToList())
            if (part.Info is { HasAudio: true } info && !part.Cache.PeaksStarted && !ct.IsCancellationRequested)
                try { await media.LoadPeaksAsync(info, part.Cache, Redraw, ct); }
                catch { }
    }

    private static async Task LoadFramesAsync(Task before, Clip clip, FfmpegService media, CancellationToken ct)
    {
        await before;
        foreach (var part in clip.Parts.ToList())
            if (part.Info is { } info && !part.Cache.FramesStarted && !ct.IsCancellationRequested)
                try { await media.LoadFramesAsync(info, part.Cache, ct); }
                catch { }
    }

    private void Backdrop_CreateResources(CanvasControl sender, Microsoft.Graphics.Canvas.UI.CanvasCreateResourcesEventArgs args)
    {
        foreach (var p in _clip?.Parts ?? []) p.Cache.Thumbs.Clear();
    }

    private static readonly Color Bg = Color.FromArgb(255, 0x0D, 0x0D, 0x0F), LineColor = Color.FromArgb(255, 0x3A, 0x3C, 0x42), Accent = Color.FromArgb(255, 0x9A, 0xC3, 0xFF),
        Idle = Color.FromArgb(255, 0x7C, 0x80, 0x8A), IdleEdge = Color.FromArgb(255, 0x6B, 0x6E, 0x76), Empty = Color.FromArgb(255, 0x18, 0x19, 0x1C), CutShade = Color.FromArgb(200, 0x0D, 0x0D, 0x0F);

    private void Backdrop_Draw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var ds = args.DrawingSession;
        double left = Pad, right = Pad + ViewW, top = RulerH, h = TrackHeight, end = Math.Min(right, X(_duration));
        for (double i = Math.Max(0, Math.Ceiling(_off / Pps / LabelStep)); i * LabelStep <= _duration + 1e-6 && X(i * LabelStep) <= right; i++)
            ds.FillRectangle(new Rect(Math.Round(X(i * LabelStep)), 0, 1, RulerH), LineColor);
        if (_zoom > 1)
            ds.FillRectangle(new Rect(left + _off / _zoom, sender.ActualHeight - 6, ViewW / _zoom, 3), LineColor);

        using var layer = ds.CreateLayer(1f, new Rect(left, 0, ViewW, sender.ActualHeight));
        if (_showKeyframes && !_simple)
        {
            double last = -100;
            for (int i = LowerBound(_off / Pps); i < _keyframes.Length && X(_keyframes[i]) <= right; i++)
            {
                double x = X(_keyframes[i]);
                if (x - last < 3) continue;
                last = x;
                ds.FillRectangle(new Rect(x, RulerH - 5, 1, 5), Accent);
            }
        }
        ds.FillRectangle(new Rect(left, top, Math.Max(0, end - left), h), Empty);
        if (_clip == null) return;

        var wanted = new List<(Part, int, int)>();
        var segments = Shown.ToList();
        Color ColorAt(double x)
        {
            double t = TimeAtX(x);
            foreach (var s in segments) if (t >= s.Start && t <= s.End) return s == _selected ? Accent : Idle;
            return LineColor;
        }
        foreach (var part in _clip.Parts)
        {
            if (part.Info is not { } info) continue;
            double x0 = X(part.Offset), x1 = X(part.Offset + part.Duration);
            if (x1 < left || x0 > right) continue;
            bool film = info is { HasVideo: true, Width: > 0, Height: > 0 };
            double filmH = !film ? 0 : info.HasAudio ? FilmH : h;
            if (film) DrawFilm(ds, part, info, x0, left, right, filmH, wanted);
            if (part.Offset > 0) ds.FillRectangle(new Rect(x0 - 1, top, 2, h), Bg);
        }
        double cut = 0;
        foreach (var (start, stop) in segments.Select(s => (s.Start, s.End)).Append((_duration, _duration)))
        {
            if (start > cut) ds.FillRectangle(new Rect(X(cut), top, (start - cut) * Pps, h), CutShade);
            cut = stop;
        }
        foreach (var part in _clip.Parts)
            if (part.Info is { HasAudio: true } info)
            {
                double waveTop = info is { HasVideo: true, Width: > 0 } ? top + FilmH : top;
                DrawWave(ds, part.Cache, X(part.Offset), X(part.Offset + part.Duration), left, right, waveTop, top + h - waveTop, ColorAt);
            }
        foreach (var s in segments)
        {
            double x0 = Math.Round(X(s.Start)), x1 = Math.Round(X(s.End));
            bool on = s == _selected;
            ds.DrawRectangle(new Rect(x0 + 0.5, top + 0.5, Math.Max(1, x1 - x0 - 1), h - 1), on ? Accent : IdleEdge);
            if (!on) continue;
            double w = Math.Min(4, (x1 - x0) / 2);
            ds.FillRectangle(new Rect(x0, top, w, h), Accent); ds.FillRectangle(new Rect(x1 - w, top, w, h), Accent);
        }
        foreach (var t in _points)
        {
            float x = (float)X(t), y = (float)(top + h - 7);
            using var diamond = Microsoft.Graphics.Canvas.Geometry.CanvasGeometry.CreatePolygon(ds, [new(x, y - 4), new(x + 4, y), new(x, y + 4), new(x - 4, y)]);
            ds.FillGeometry(diamond, Colors.White);
            ds.DrawGeometry(diamond, Bg);
        }
        _wanted = wanted;
        while (_workers < MaxWorkers && _workers < _wanted.Count) { _workers++; _ = WorkAsync(); }
    }

    private void DrawFilm(CanvasDrawingSession ds, Part part, MediaInfo info, double x0, double left, double right, double h, List<(Part, int, int)> wanted)
    {
        double aspect = (double)info.Width / info.Height, tile = h * aspect;
        int level = (int)Math.Max(Math.Ceiling(Math.Log2(1 / info.Fps)), Math.Round(Math.Log2(tile / Pps)));
        double step = Math.Pow(2, level), w = step * Pps;
        for (int i = (int)Math.Max(0, Math.Floor((left - x0) / w)); i * step < part.Duration && x0 + i * w < right; i++)
        {
            var thumbs = part.Cache.Thumbs;
            if (!thumbs.TryGetValue((level, i), out var hit)) wanted.Add((part, level, i));
            for (int up = 1; hit is not CanvasBitmap && up <= 8; up++) thumbs.TryGetValue((level + up, i >> up), out hit);
            if (hit is not CanvasBitmap bmp) continue;
            // Fill the tile, cropping whichever side doesn't fit.
            double bw = bmp.Size.Width, bh = bmp.Size.Height, cw = Math.Min(bw, bh * w / h), ch = Math.Min(bh, cw * h / w);
            ds.DrawImage(bmp, new Rect(x0 + i * w, RulerH, Math.Min(w + 0.5, x0 + part.Duration * Pps - x0 - i * w), h), new Rect((bw - cw) / 2, (bh - ch) / 2, cw, ch), 1f, CanvasImageInterpolation.Linear);
        }
    }

    private void DrawWave(CanvasDrawingSession ds, MediaCache cache, double x0, double x1, double left, double right, double top, double h, Func<double, Color> color)
    {
        var peaks = cache.Peaks;
        double perPixel = MediaCache.PeaksPerSecond / Pps, mid = top + h / 2;
        for (double x = Math.Max(left, Math.Ceiling(x0)); x < Math.Min(right, x1); x += 2)
        {
            int from = (int)((x - x0) * perPixel), to = Math.Max(from + 1, (int)((x + 2 - x0) * perPixel));
            if (from >= cache.PeakCount) break;
            float peak = 0;
            for (int i = from; i < Math.Min(to, cache.PeakCount); i++) peak = Math.Max(peak, peaks[i]);
            double half = Math.Max(0.5, Math.Pow(peak, 0.7) * (h / 2 - 1));
            ds.FillRectangle(new Rect(x, mid - half, 1, half * 2), color(x));
        }
    }

    // Takes a thumbnail from the drag previews, which is much cheaper than asking FFmpeg for it. Short videos have all of them soon, so those are waited for a little.
    private async Task<CanvasBitmap?> FromPreviewsAsync(Part part, double time, double step, int width)
    {
        var cache = part.Cache;
        if (!cache.FramesStarted || step * cache.FrameRate < 1) return null;
        int i = (int)Math.Round(time * cache.FrameRate);
        byte[]? jpeg = null;
        for (int wait = 0; ; wait++)
        {
            bool done = cache.FramesDone;
            lock (cache.Frames) if (i < cache.Frames.Count) jpeg = cache.Frames[i];
            if (jpeg != null || done || wait > 10 || !cache.FramesExact || !cache.FramesStarted || _clip?.Parts.Contains(part) != true) break;
            await Task.Delay(40);
        }
        if (jpeg == null) return null;
        try
        {
            using var stream = new MemoryStream(jpeg).AsRandomAccessStream();
            using var picture = await CanvasBitmap.LoadAsync(Backdrop, stream, 96);
            var small = new CanvasRenderTarget(Backdrop, width, ThumbHeight, 96);
            using var ds = small.CreateDrawingSession();
            ds.DrawImage(picture, new Rect(0, 0, width, ThumbHeight), picture.Bounds, 1f, CanvasImageInterpolation.HighQualityCubic);
            return small;
        }
        catch { return null; }
    }

    private async Task WorkAsync()
    {
        try
        {
            while (_wanted.Count > 0 && _media is { Available: true } media)
            {
                var (part, level, index) = _wanted[0];
                _wanted.RemoveAt(0);
                var thumbs = part.Cache.Thumbs;
                if (part.Info is not { } info || !thumbs.TryAdd((level, index), null)) continue;
                double step = Math.Pow(2, level), time = Math.Min((index + 0.5) * step, Math.Max(0, part.Duration - 0.2));
                int width = Math.Clamp((int)Math.Round((double)ThumbHeight * info.Width / info.Height), 16, 400);
                if (await FromPreviewsAsync(part, time, step, width) is { } ready) { thumbs[(level, index)] = ready; Backdrop.Invalidate(); continue; }
                byte[]? data = null;
                try { data = await media.ThumbnailAsync(info, time, width, ThumbHeight, step >= 4); } catch { }
                if (data == null) continue;
                if (thumbs.Count > MaxThumbs) foreach (var old in thumbs.Keys.Where(k => Math.Abs(k.level - level) > 1).ToList()) thumbs.Remove(old);
                try { thumbs[(level, index)] = CanvasBitmap.CreateFromBytes(Backdrop, data, width, ThumbHeight, DirectXPixelFormat.B8G8R8A8UIntNormalized); }
                catch { thumbs.Remove((level, index)); return; }
                Backdrop.Invalidate();
            }
        }
        finally { _workers--; }
    }
}
