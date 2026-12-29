using zip.Models;
using Microsoft.Graphics.Canvas;
using Microsoft.UI.Xaml;

namespace zip;

// Seeking. Showing an exact frame can take a few hundred milliseconds when keyframes are far apart, so while the playhead
// is dragged a small picture from the cache is shown instead, and the player only has to find the frame it's left on.
public sealed partial class MainWindow
{
    private const double SeekTimeout = 1500;

    private double? _target, _sent;
    private long _sentAt;
    private CanvasBitmap? _scrub;
    private byte[]? _scrubShown, _scrubNext;
    private bool _scrubbing, _scrubLoading;
    private volatile bool _gotFrame;
    private int _retries;
    private bool _detour;
    private double _aside;

    // Where the player was told to go, until it gets there. It's let go after a while in case the player never answers.
    private double? SeekTarget => _noPlayer ? _target ?? 0 : _target != null && (_rest.IsRunning || Environment.TickCount64 - _sentAt < SeekTimeout) ? _target : null;

    // One seek at a time. If the target moves meanwhile, OnSeekDone goes on to the new one.
    private void StartSeek()
    {
        if (_noPlayer || _target is not { } t || _sent != null && Environment.TickCount64 - _sentAt < SeekTimeout) return;
        _sent = t; _sentAt = Environment.TickCount64;
        _gotFrame = false;
        _mp.PlaybackSession.Position = TimeSpan.FromSeconds(t + PlayerOffset + (!_detour ? 0 : t > _aside ? -_aside : _aside));
    }

    private async void OnSeekDone()
    {
        if (_sent == null) return;
        if (_detour) { _detour = false; _sent = null; if (!_rest.IsRunning) StartSeek(); return; }
        bool there = _target == _sent;
        _sent = null;
        if (!there) { if (!_rest.IsRunning) StartSeek(); return; }
        // The player doesn't hand over a picture it thinks is already showing, and now and then it's wrong about that. Going somewhere else first helps.
        if (_look && !_gotFrame && !IsPlaying && _retries < 3 && _target is { } wanted)
        {
            await Task.Delay(40);
            if (_target != wanted || _sent != null) return;
            if (!_gotFrame) { _retries++; (_detour, _aside) = (true, 0.5); StartSeek(); return; }
        }
        _target = null;
        // The new frame reaches the screen a moment after the player says it's done.
        await Task.Delay(50);
        if (_target == null) HideScrub();
    }

    // The player can show the next frame without a seek, as long as it's standing still and there is one.
    private bool CanStepForward(double t) =>
        _target == null && _clip is { } c && c.Parts[_partIdx] is { Info.HasVideo: true } part && t < part.Offset + part.Duration - 1.5 / _info!.Fps;

    private void EndScrub()
    {
        _rest.Stop();
        _target = _sent = null; _detour = false;
        _sourceToken++; _noPlayer = _playWhenReady = false;
        PreparingNote.Visibility = Visibility.Collapsed;
        HideScrub();
    }

    private void ScrubTo(double t)
    {
        if (_info == null || _clip is not { } clip) return;
        t = Math.Clamp(t, 0, _info.Duration);
        var (idx, local) = clip.Locate(t);
        if (_noPlayer) { SeekTo(t); return; }
        if (IsPlaying || idx != _partIdx || CachedFrame(clip.Parts[idx], local) is not { } jpeg) { HideScrub(); SeekTo(t); return; }
        bool first = !_scrubbing;
        _scrubbing = true;
        _target = local; _retries = 0;
        _rest.Stop();
        if (first) StartSeek(); else _rest.Start();
        ShowScrub(jpeg);
        ShowPosition(t);
    }

    // The cached picture for a time, if it's close enough that the difference can't be told on the timeline.
    private byte[]? CachedFrame(Part part, double t)
    {
        var cache = part.Cache;
        lock (cache.Frames)
        {
            if (cache.Frames.Count == 0) return null;
            int i = Math.Min((int)Math.Round(t * cache.FrameRate), cache.Frames.Count - 1);
            double shown = i / cache.FrameRate;
            if (!cache.FramesExact) shown = part.Keyframes.LastOrDefault(k => k <= shown + 0.5 / cache.FrameRate, double.NegativeInfinity);
            return Math.Abs(t - shown) * Timeline.PixelsPerSecond <= 24 ? cache.Frames[i] : null;
        }
    }

    private async void ShowScrub(byte[] jpeg)
    {
        if (jpeg == _scrubShown) return;
        _scrubNext = jpeg;
        if (_scrubLoading) return;
        _scrubLoading = true;
        try
        {
            while (_scrubNext is { } data)
            {
                _scrubNext = null;
                using var stream = new MemoryStream(data).AsRandomAccessStream();
                var picture = await CanvasBitmap.LoadAsync(CanvasDevice.GetSharedDevice(), stream, 96);
                if (!_scrubbing) { picture.Dispose(); break; }
                _scrub?.Dispose();
                _scrub = picture; _scrubShown = data;
                ShowLookCanvas();
                LookCanvas.Invalidate();
            }
        }
        catch { }
        finally { _scrubLoading = false; }
    }

    private void HideScrub()
    {
        _scrubbing = false;
        _scrubNext = _scrubShown = null;
        if (_scrub == null) return;
        _scrub.Dispose(); _scrub = null;
        ShowLookCanvas();
        LookCanvas.Invalidate();
    }

    private void ShowLookCanvas() => LookCanvas.Visibility = _look || _scrub != null ? Visibility.Visible : Visibility.Collapsed;
}
