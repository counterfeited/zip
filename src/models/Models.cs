using System.Globalization;

namespace zip.Models;

public static class Fmt
{
    public static string Time(double sec, bool millis = true)
    {
        if (double.IsNaN(sec) || sec < 0) sec = 0;
        var t = TimeSpan.FromSeconds(sec);
        var s = $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
        return millis ? s + "." + t.Milliseconds.ToString("000") : s;
    }

    // As short as it can be: 0:13, or 1:02:13 with hours. Digits after the point are cut off, not rounded, so a clock never runs ahead.
    public static string Short(double sec, int digits = 0)
    {
        if (double.IsNaN(sec) || sec < 0) sec = 0;
        long unit = (long)Math.Pow(10, digits), all = (long)Math.Floor(sec * unit + 0.001 * unit / 10), s = all / unit;
        var text = s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
        return digits > 0 ? text + "." + (all % unit).ToString("D" + digits) : text;
    }

    // What someone typed: 75.5, 1:15.5 or 0:01:15.5. Null if it isn't a time.
    public static double? Read(string text)
    {
        double sum = 0;
        var parts = text.Trim().Replace(',', '.').Split(':');
        if (parts.Length > 3) return null;
        foreach (var p in parts)
        {
            if (!double.TryParse(p, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v)) return null;
            sum = sum * 60 + v;
        }
        return double.IsFinite(sum) ? sum : null;
    }

    // The player can be a hair before the frame it shows.
    public static string FileTime(double sec) => Time(sec + 0.0001).Replace(':', '.');

    public static string Inv(double d) => d.ToString("0.######", CultureInfo.InvariantCulture);
}

public sealed class CutSegment(double start, double end)
{
    public double Start = start, End = end;
    public double Length => Math.Max(0, End - Start);
}

public sealed class MediaInfo
{
    public string Path { get; init; } = "";
    public double Duration { get; init; }
    public double Fps { get; init; } = 25;
    public string? VideoCodec { get; init; }
    public string? AudioCodec { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public string Container { get; init; } = "";
    public string PixelFormat { get; init; } = "";
    public double StartTime { get; init; }
    // How far the Windows player's clock is ahead, because it ignores the edit list in MP4 and MOV files.
    public double PlayerOffset { get; init; }
    public string ColorSpace { get; init; } = "";
    public int Rotation { get; init; }
    public bool Interlaced { get; init; }
    // The frame rate the file is made for. Fps is the average, which is a little lower when a recording dropped frames.
    public double NominalFps { get; init; }
    public string TimeBase { get; init; } = "";
    public string AudioFormat { get; init; } = "";

    // Whether the two can be joined without re-encoding.
    public bool Matches(MediaInfo b) => VideoCodec == b.VideoCodec && AudioCodec == b.AudioCodec && AudioFormat == b.AudioFormat && Width == b.Width && Height == b.Height
        && Rotation == b.Rotation && PixelFormat == b.PixelFormat && TimeBase == b.TimeBase && Math.Abs(Fps - b.Fps) < 0.01;
    public bool HasVideo => VideoCodec != null;
    public bool HasAudio => AudioCodec != null;
}

public sealed class Part(string path)
{
    public string Path { get; } = path;
    public MediaInfo? Info;
    public double Offset;
    public double[] Keyframes = [];
    public MediaCache Cache = new();
    public double Duration => Info?.Duration ?? 0;
}

public sealed class MediaCache
{
    public const int PeaksPerSecond = 100;
    public readonly Dictionary<(int level, int index), object?> Thumbs = [];
    public float[] Peaks = [];
    public int PeakCount;
    public bool PeaksStarted;

    // Small JPEGs shown while the playhead is dragged, FrameRate per second. Long videos only have their keyframes.
    public readonly List<byte[]> Frames = [];
    public double FrameRate;
    public bool FramesStarted, FramesDone, FramesExact;

    // A temporary copy to play when Windows can't play the file itself.
    public MediaInfo? Copy;
    public Task<MediaInfo>? CopyTask;
    public CancellationTokenSource? CopyStop;
    public bool Unplayable, FramesFromCopy;
    public double CopyProgress;
}

public sealed class Clip(string path)
{
    public List<Part> Parts = [new(path)];
    public string Path => Parts[0].Path;
    public MediaInfo? Info;
    public Edit Edit = new();
    public int Selected;
    public double[] Keyframes = [];
    public double Position;

    public string? ProjectPath, SavedState;
    public string? State;
    public int StateSelected;
    public bool Edited;
    public readonly Stack<(string state, int selected)> Undo = new(), Redo = new();
    public readonly Dictionary<string, Part> Known = new(StringComparer.OrdinalIgnoreCase);

    public bool IsProject => Parts.Count > 1;
    public double Total => Parts.Sum(p => p.Duration);

    public bool Compatible
    {
        get
        {
            var a = Parts[0].Info;
            return a == null || Parts.All(p => p.Info is { } b && b.Matches(a));
        }
    }

    public MediaInfo Relayout()
    {
        double offset = 0;
        foreach (var p in Parts) { p.Offset = offset; offset += p.Duration; }
        var f = Parts[0].Info!;
        Keyframes = Parts.SelectMany(p => p.Keyframes.Select(k => p.Offset + k).Prepend(p.Offset)).Distinct().Order().ToArray();
        return Info = new MediaInfo
        {
            Path = f.Path, Duration = offset, Fps = f.Fps, VideoCodec = f.VideoCodec, AudioCodec = f.AudioCodec,
            Width = f.Width, Height = f.Height, Container = f.Container, PixelFormat = f.PixelFormat, Rotation = f.Rotation, Interlaced = f.Interlaced,
        };
    }

    public (int index, double local) Locate(double t)
    {
        for (int i = Parts.Count - 1; i > 0; i--)
            if (t >= Parts[i].Offset) return (i, t - Parts[i].Offset);
        return (0, t);
    }
}

public sealed class RegionKey
{
    public double T, X, Y;
}

public sealed class Region
{
    public bool On, Full = true;
    public double X = 0.3, Y = 0.3, W = 0.4, H = 0.4;
    public double Strength = 40;
    public List<RegionKey> Keys = [];

    public bool Moves => Keys.Count > 0;

    public void Reset() => CopyFrom(new Region());

    public void CopyFrom(Region r)
    {
        (On, Full, X, Y, W, H, Strength) = (r.On, r.Full, r.X, r.Y, r.W, r.H, r.Strength);
        Keys = r.Keys.Select(k => new RegionKey { T = k.T, X = k.X, Y = k.Y }).ToList();
    }

    public Region Clone() { var c = new Region(); c.CopyFrom(this); return c; }

    public (double x, double y) At(double t)
    {
        if (Keys.Count == 0) return (X, Y);
        int i = Keys.FindIndex(k => k.T > t);
        if (i == 0) return (Keys[0].X, Keys[0].Y);
        if (i < 0) return (Keys[^1].X, Keys[^1].Y);
        var (a, b) = (Keys[i - 1], Keys[i]);
        double f = (t - a.T) / (b.T - a.T);
        return (a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f);
    }

    public void SetKey(double t, double x, double y, double tolerance)
    {
        Keys.RemoveAll(k => Math.Abs(k.T - t) < tolerance);
        int i = Keys.FindIndex(k => k.T > t);
        Keys.Insert(i < 0 ? Keys.Count : i, new RegionKey { T = t, X = x, Y = y });
    }

    // Adds a point while the video plays, replacing the ones passed over since "from". Returns where the next stretch starts:
    // the newest point keeps moving along until it's far enough from the last one to stay.
    public double RecordKey(double from, double t, double x, double y, double spacing)
    {
        if (t < from) from = t;
        Keys.RemoveAll(k => k.T > from + 1e-6 && k.T <= t);
        SetKey(t, x, y, 0.001);
        return t - from >= spacing ? t : from;
    }

    public List<RegionKey> SimplifiedKeys(int max)
    {
        for (double tolerance = 0.002; ; tolerance *= 1.6)
        {
            var keep = new SortedSet<int> { 0, Keys.Count - 1 };
            void Split(int lo, int hi)
            {
                int at = -1; double worst = tolerance;
                for (int i = lo + 1; i < hi; i++)
                {
                    double f = (Keys[i].T - Keys[lo].T) / (Keys[hi].T - Keys[lo].T);
                    double d = Math.Max(Math.Abs(Keys[lo].X + (Keys[hi].X - Keys[lo].X) * f - Keys[i].X), Math.Abs(Keys[lo].Y + (Keys[hi].Y - Keys[lo].Y) * f - Keys[i].Y));
                    if (d > worst) { worst = d; at = i; }
                }
                if (at < 0) return;
                keep.Add(at); Split(lo, at); Split(at, hi);
            }
            if (Keys.Count > 2) Split(0, Keys.Count - 1);
            if (keep.Count <= max) return keep.Select(i => Keys[i]).ToList();
        }
    }
}

public enum CutMode { Lossless, Smart, FrameAccurate }
public enum OutputKind { Video, Audio, Gif }
public enum VideoCodecChoice { MatchSource, H264, H265 }

public sealed class ExportOptions
{
    public CutMode Mode;
    public OutputKind Kind;
    public string VideoContainer = "same";
    public string AudioFormat = "mp3";
    public bool Merge;
    [System.Text.Json.Serialization.JsonIgnore] public string? OutputFolder;
    public VideoCodecChoice Codec;
    public bool Hardware;
    public int Quality = 20;
    // 0 keeps the width of the video.
    public int GifWidth = 480, GifFps = 15;

    public ExportOptions Clone() => (ExportOptions)MemberwiseClone();
}

public sealed record ExportResult(IReadOnlyList<string> Files, string? Error, bool Cancelled);
