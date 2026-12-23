using System.ComponentModel;
using System.Globalization;

namespace FlowCut.Models;

public static class Fmt
{
    public static string Time(double sec, bool millis = true)
    {
        if (double.IsNaN(sec) || sec < 0) sec = 0;
        var t = TimeSpan.FromSeconds(sec);
        var s = $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
        return millis ? s + "." + t.Milliseconds.ToString("000") : s;
    }

    public static string FileTime(double sec) => Time(sec).Replace(':', '.');

    public static string Inv(double d) => d.ToString("0.######", CultureInfo.InvariantCulture);
}

public sealed class CutSegment(double start, double end) : INotifyPropertyChanged
{
    public double Start { get => start; set { start = value; Raise(nameof(Start)); } }
    public double End { get => end; set { end = value; Raise(nameof(End)); } }
    public Extras? Fx;
    public double Length => Math.Max(0, end - start);
    public string Range => $"{Fmt.Time(start)}  →  {Fmt.Time(end)}";
    public string LengthText => Fmt.Time(Length);

    private static readonly string[] Derived = [nameof(Length), nameof(Range), nameof(LengthText)];

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise(string n)
    {
        PropertyChanged?.Invoke(this, new(n));
        foreach (var d in Derived) PropertyChanged?.Invoke(this, new(d));
    }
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
    public bool HasVideo => VideoCodec != null;
    public bool HasAudio => AudioCodec != null;
}

public sealed class Part(string path)
{
    public string Path { get; } = path;
    public MediaInfo? Info;
    public double Offset;
    public double[] Keyframes = [];
    public double Duration => Info?.Duration ?? 0;
}

public sealed class Clip(string path)
{
    public List<Part> Parts = [new(path)];
    public string Path => Parts[0].Path;
    public MediaInfo? Info;
    public List<CutSegment> Segments = [];
    public CutSegment? Selected;
    public double[] Keyframes = [];
    public double Position;

    public bool IsProject => Parts.Count > 1;
    public double Total => Parts.Sum(p => p.Duration);

    public bool Compatible
    {
        get
        {
            var a = Parts[0].Info;
            return a == null || Parts.All(p => p.Info is { } b && b.VideoCodec == a.VideoCodec && b.AudioCodec == a.AudioCodec
                && b.Width == a.Width && b.Height == a.Height && Math.Abs(b.Fps - a.Fps) < 0.01);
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
            Width = f.Width, Height = f.Height, Container = f.Container,
        };
    }

    public (int index, double local) Locate(double t)
    {
        for (int i = Parts.Count - 1; i > 0; i--)
            if (t >= Parts[i].Offset) return (i, t - Parts[i].Offset);
        return (0, t);
    }
}

public sealed class Region
{
    public bool On, Full = true;
    public double X = 0.3, Y = 0.3, W = 0.4, H = 0.4;
    public double Strength = 40;
    public void Reset() { On = false; Full = true; X = Y = 0.3; W = H = 0.4; Strength = 40; }
    public Region Clone() => (Region)MemberwiseClone();
}
public enum CutMode { Lossless, FrameAccurate }
public enum OutputKind { Video, Audio, Gif }
public enum VideoCodecChoice { MatchSource, H264, H265 }

public sealed class Extras
{
    public string? OverlayText;
    public double OverlayX = 0.5, OverlayY = 0.88;
    public double OverlaySizePercent = 6;
    public string OverlayColor = "FFFFFF";
    public bool OverlayBox = true;

    public Region Blur = new(), Pixelate = new();

    public double Speed = 1;
    public double Brightness = 0;
    public double Contrast = 1;
    public double Saturation = 1;
    public bool Grayscale;
    public int Rotate;
    public bool FlipH, FlipV;
    public double FadeIn, FadeOut;
    public bool Mute;
    public double Volume = 1;
    public bool Normalize;
    public string? MusicPath;
    public double MusicVolume = 0.5;
    public bool ReplaceAudio;

    private static bool Off(double v, double neutral = 0) => Math.Abs(v - neutral) > 0.001;

    public bool HasText => !string.IsNullOrWhiteSpace(OverlayText);
    public bool HasLook => Off(Brightness) || Off(Contrast, 1) || Off(Saturation, 1) || Grayscale;
    public bool HasTransform => Rotate != 0 || FlipH || FlipV;
    public bool HasObscure => Blur.On || Pixelate.On;
    public bool HasSpeed => Off(Speed, 1);
    public bool HasFade => FadeIn > 0 || FadeOut > 0;
    public bool HasMusic => !string.IsNullOrEmpty(MusicPath);
    public bool HasAudioFx => Off(Volume, 1) || Normalize || HasMusic;

    public bool NeedsEncode => HasText || HasObscure || HasLook || HasTransform || HasSpeed || HasFade || HasAudioFx;

    public Extras Clone()
    {
        var c = (Extras)MemberwiseClone();
        c.Blur = Blur.Clone(); c.Pixelate = Pixelate.Clone();
        return c;
    }

    public IEnumerable<string> ActiveNames() => new (bool on, string name)[]
    {
        (HasText, "Text overlay"), (Blur.On, "Blur"), (Pixelate.On, "Pixelate"), (HasSpeed, "Speed"), (HasLook, "Look"), (HasTransform, "Rotate / flip"),
        (HasFade, "Fades"), (Off(Volume, 1) || Normalize, "Audio levels"), (HasMusic, "Music"),
    }.Where(e => e.on).Select(e => e.name);
}

public sealed class ExportOptions
{
    public CutMode Mode;
    public OutputKind Kind;
    public string VideoContainer = "same";
    public string AudioFormat = "mp3";
    public bool Merge;
    public string? OutputFolder;
    public VideoCodecChoice Codec;
    public bool Hardware;
    public int Quality = 20;
    public Extras Extras = new();
    public int FitWidth, FitHeight;
    public double FitFps;

    public ExportOptions With(Extras x, CutMode mode)
    {
        var c = (ExportOptions)MemberwiseClone();
        c.Extras = x; c.Mode = mode;
        return c;
    }

    public bool NeedsEncode => Mode == CutMode.FrameAccurate || Kind != OutputKind.Video || Extras.NeedsEncode;
}

public sealed record ExportResult(IReadOnlyList<string> Files, string? Error, bool Cancelled);
