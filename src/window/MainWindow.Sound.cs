using zip.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace zip;

// Lets the volume, fades and music be heard while playing. Each song has a player of its own that's kept in step with the video.
public sealed partial class MainWindow
{
    private sealed class Song(string track)
    {
        public readonly string Track = track;
        public readonly MediaPlayer Player = new() { AutoPlay = false, IsLoopingEnabled = true, Source = MediaSource.CreateFromUri(new Uri(track)) };
        public bool Playing;
        public long Moved;

        public void Close() { var s = Player.Source as IDisposable; Player.Pause(); Player.Source = null; s?.Dispose(); Player.Dispose(); }
    }

    private readonly Dictionary<Effect, Song> _songs = [];
    private readonly Dictionary<Effect, double> _gains = [];
    private CancellationTokenSource? _measuring;

    private void Volume_ValueChanged(object s, RangeBaseValueChangedEventArgs e)
    {
        if (!_ready) return;
        _userMute = e.NewValue <= 0;
        ShowVolume();
    }

    private void Mute_Click(object s, RoutedEventArgs e) => ToggleMute();

    private void ToggleMute()
    {
        _userMute = !_userMute;
        if (!_userMute && VolumeSlider.Value <= 0) VolumeSlider.Value = 50;
        ShowVolume();
    }

    private void ShowVolume()
    {
        MuteButton.Icon = _userMute ? "mute" : "volume";
        MuteButton.Tip = Tip(_userMute ? "unmute" : "mute", "mute");
        ShowSound(Pos);
    }

    private void ShowSound(double t)
    {
        double own = _userMute ? 0 : VolumeSlider.Value / 100, user = own;
        var seg = Advanced ? Edit.At(t) : null;
        var music = Advanced && _clip != null ? Edit.Effects.Where(e => e.Kind == FxKind.Music && e.Active).ToList() : [];
        if (Advanced && _clip != null)
        {
            foreach (var e in Edit.Effects.Where(e => t >= e.Start - 0.0005 && t < e.End))
                if (e.Kind == FxKind.Volume) own *= e.Volume * (e.Normalize ? _gains.GetValueOrDefault(e, 1) : 1);
                else if (e.Kind == FxKind.Fade) own *= 1 - FadeAt(e, t);
                else if (e is { Kind: FxKind.Music, Active: true, Replace: true } && seg != null) own = 0;
        }
        own = Math.Clamp(own, 0, 1);
        if (Math.Abs(_mp.Volume - own) > 0.002) _mp.Volume = own;

        foreach (var (e, song) in _songs.Where(s => !music.Contains(s.Key) || s.Key.Track != s.Value.Track).ToList()) { song.Close(); _songs.Remove(e); }
        // Music is heard where the finished video has it, so not over parts that are cut.
        bool on = IsPlaying && seg != null;
        foreach (var e in music)
        {
            if (!_songs.TryGetValue(e, out var song))
            {
                if (!File.Exists(e.Track)) continue;
                _songs[e] = song = new Song(e.Track!);
            }
            bool play = on && t >= e.Start - 0.0005 && t < e.End;
            if (!play)
            {
                if (song.Playing) { song.Player.Pause(); song.Playing = false; }
                continue;
            }
            double level = user * e.Volume;
            if (Edit.Of(Edit.Segments[0], FxKind.Fade) is { } first) level *= t <= first.End ? 1 - FadeAt(first, t) : 1;
            if (Edit.Of(Edit.Segments[^1], FxKind.Fade, true) is { } last) level *= t >= last.Start ? 1 - FadeAt(last, t) : 1;
            song.Player.Volume = Math.Clamp(level, 0, 1);
            var session = song.Player.PlaybackSession;
            double want = e.From + Edit.OutTime(t) - Edit.OutTime(e.Start), length = session.NaturalDuration.TotalSeconds;
            if (length > 0) want %= length;
            if (Math.Abs(session.PlaybackRate - _boost) > 0.01) session.PlaybackRate = _boost;
            if (!song.Playing) { song.Player.Play(); song.Playing = true; song.Moved = 0; }
            // Jumping can be heard, so it's only done when it's really off.
            if (length > 0 && Math.Abs(session.Position.TotalSeconds - want) is > 0.12 and var off && off < length - 0.12 && Environment.TickCount64 - song.Moved > 500)
            {
                session.Position = TimeSpan.FromSeconds(want);
                song.Moved = Environment.TickCount64;
            }
        }
    }

    // Finds out how much to turn up or down the parts whose loudness is evened out.
    private async Task MeasureLoudnessAsync()
    {
        _measuring?.Cancel();
        if (_clip is not { Info: not null } clip || !Advanced) return;
        var wanted = clip.Edit.Effects.Where(e => e is { Kind: FxKind.Volume, Normalize: true }).ToList();
        foreach (var e in _gains.Keys.Where(e => !wanted.Contains(e)).ToList()) _gains.Remove(e);
        if (wanted.Count == 0) return;
        var stop = _measuring = new CancellationTokenSource();
        try
        {
            var sources = clip.Parts.Select(p => (p.Info!, p.Offset)).ToList();
            foreach (var e in wanted)
            {
                double gain = await _ff.LoudnessGainAsync(sources, clip.Edit.Segments.ToList(), e.Clone(), stop.Token);
                if (stop.IsCancellationRequested) return;
                _gains[e] = gain;
                ShowSound(Pos);
            }
        }
        catch { }
    }
}
