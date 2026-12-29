using zip.Models;
using zip.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace zip;

// Windows can't play everything FFmpeg can read, HEVC and AV1 above all. For those files FFmpeg makes a copy to
// play. Until it's ready the cached pictures stand in for the player, so the video can be looked through and cut right away.
public sealed partial class MainWindow
{
    private HashSet<string> _missingCodecs = [];
    private Task _codecs = Task.CompletedTask;
    private bool _noPlayer, _playWhenReady;
    private int _sourceToken;

    private Part? CurrentPart => _clip is { } c && _partIdx < c.Parts.Count ? c.Parts[_partIdx] : null;

    private bool NeedsCopy(Part part) => part.Cache.Copy == null && part.Info is { HasVideo: true, VideoCodec: { } codec } && (part.Cache.Unplayable || _missingCodecs.Contains(codec));

    // Asks Windows which decoders it doesn't have, so there's no need to try and fail first.
    private async Task FindMissingCodecsAsync()
    {
        try
        {
            var query = new Windows.Media.Core.CodecQuery();
            foreach (var (name, id) in new[] { ("hevc", Windows.Media.Core.CodecSubtypes.VideoFormatHevc), ("av1", "{31305641-0000-0010-8000-00AA00389B71}"), ("vp9", Windows.Media.Core.CodecSubtypes.VideoFormatVP90) })
                if ((await query.FindAllAsync(Windows.Media.Core.CodecKind.Video, Windows.Media.Core.CodecCategory.Decoder, id)).Count == 0) _missingCodecs.Add(name);
        }
        catch { }
    }

    private async Task CheckPictureAsync()
    {
        int token = _sourceToken;
        await Task.Delay(100);
        if (token == _sourceToken && _mp.PlaybackSession.NaturalVideoWidth == 0) CantPlay();
    }

    private void CantPlay()
    {
        if (_noPlayer || CurrentPart is not { } part) return;
        if (part.Cache.Copy != null || part.Info is not { HasVideo: true })
        {
            Toast("can't preview this video, but cutting works");
            return;
        }
        part.Cache.Unplayable = true;
        double at = _target ?? _pendingSeek ?? LocalPos;
        bool play = IsPlaying;
        DisposeSource();
        _ = PlayCopyAsync(part, at, play);
    }

    private async Task PlayCopyAsync(Part part, double local, bool play)
    {
        EndScrub();
        int token = _sourceToken;
        _noPlayer = true; _playWhenReady = play; _target = local;
        var cache = part.Cache;
        var task = StartCopy(part);
        PreparingNote.Visibility = Visibility.Visible;
        while (!task.IsCompleted)
        {
            PreparingText.Text = $"preparing preview… {cache.CopyProgress * 100:0}%";
            ShowStill();
            await Task.WhenAny(task, Task.Delay(100));
            if (token != _sourceToken) return;
        }
        PreparingNote.Visibility = Visibility.Collapsed;
        try { cache.Copy = await task; }
        catch
        {
            if (cache.CopyTask == task) cache.CopyTask = null;
            if (!cache.CopyStop!.IsCancellationRequested) Toast("can't preview this video, but cutting works");
            return;
        }
        double at = _target ?? local;
        play = _playWhenReady;
        // The last picture stays up until the player has its own.
        _noPlayer = false; _playWhenReady = false;
        _pendingSeek = at;
        _mp.Source = Windows.Media.Core.MediaSource.CreateFromUri(new Uri(cache.Copy.Path));
        if (play) _mp.Play();
    }

    // Short videos get their small pictures from the same run that makes the copy.
    private static void ClaimFrames(Part part)
    {
        var cache = part.Cache;
        if (cache.FramesStarted) return;
        FfmpegService.PlanFrames(part.Info!, cache);
        cache.FramesFromCopy = cache.FramesStarted = cache.FramesExact;
    }

    private Task<MediaInfo> StartCopy(Part part)
    {
        var cache = part.Cache;
        if (cache.CopyTask != null) return cache.CopyTask;
        ClaimFrames(part);
        cache.CopyStop = new CancellationTokenSource();
        return cache.CopyTask = MakeCopyAsync(part, cache.CopyStop.Token);
    }

    private async Task<MediaInfo> MakeCopyAsync(Part part, CancellationToken ct)
    {
        var cache = part.Cache;
        try
        {
            await _encoders;
            return await _ff.MakePlayableAsync(part.Info!, p => cache.CopyProgress = p, ct, cache.FramesFromCopy ? cache : null);
        }
        catch { if (cache.FramesFromCopy) cache.FramesDone = true; throw; }
    }

    // Loads the timeline's pictures and gets a copy ready for every video that needs one, so playback doesn't have to wait at the next one.
    private void ShowMedia(Clip clip)
    {
        var parts = clip.Parts.Where(NeedsCopy).ToList();
        foreach (var part in parts) ClaimFrames(part);
        Timeline.ShowMedia(clip, _ff);
        _ = PrepareAsync(clip, parts);
    }

    private async Task PrepareAsync(Clip clip, List<Part> parts)
    {
        foreach (var part in parts.OrderBy(p => p == CurrentPart ? 0 : 1))
        {
            if (!_tabs.Contains(clip)) return;
            try { part.Cache.Copy = await StartCopy(part); } catch { }
        }
    }

    // Shows the nearest cached picture in place of the player.
    private void ShowStill()
    {
        if (CurrentPart is not { } part || _target is not { } t) return;
        var cache = part.Cache;
        byte[]? jpeg = null;
        lock (cache.Frames)
            if (cache.Frames.Count > 0) jpeg = cache.Frames[Math.Clamp((int)Math.Round(t * cache.FrameRate), 0, cache.Frames.Count - 1)];
        if (jpeg == null) return;
        _scrubbing = true;
        ShowScrub(jpeg);
    }

    private void Play()
    {
        if (_noPlayer) _playWhenReady = true;
        else _mp.Play();
    }

    private static void StopCopies(Clip clip)
    {
        foreach (var cache in clip.Parts.Select(p => p.Cache))
        {
            cache.CopyStop?.Cancel();
            if (cache.FramesFromCopy && !cache.FramesDone) cache.FramesStarted = false;
            cache.Copy = null; cache.CopyTask = null; cache.CopyProgress = 0;
        }
    }
}
