using System.Text.Json.Serialization;

namespace zip.Models;

public enum FxKind { Text, Blur, Pixelate, Look, Crop, Rotate, Speed, Fade, Volume, Music }

// One item on the timeline. Crop, rotate, speed and fades belong to a segment and follow it. The rest have times of their own.
public sealed class Effect
{
    public FxKind Kind;
    public double Start, End;
    public int Lane;

    [JsonIgnore] public CutSegment? Segment;
    // The segment's place in the list, for saved projects.
    public int? Seg;

    // Blur, pixelate and crop.
    public Region? Area;
    public int Shape;

    public string? Text;
    public double X = 0.5, Y = 0.88, Size = 6;
    public string Color = "FFFFFF";
    public bool Box = true;

    public double Brightness, Contrast = 1, Saturation = 1;
    public bool Grayscale;

    public int Rotate;
    public bool FlipH, FlipV;

    public double Speed = 1;

    // A fade sits on its segment's start, or on its end if Out is set.
    public bool Out;
    public double Length = 1;

    public double Volume = 1;
    public bool Normalize;

    public string? Track;
    public double From;
    public bool Replace;

    public static Effect New(FxKind kind) => kind switch
    {
        FxKind.Text => new() { Kind = kind, Text = "your text" },
        FxKind.Blur or FxKind.Pixelate => new() { Kind = kind, Area = new Region { On = true, Full = false } },
        FxKind.Crop => new() { Kind = kind, Area = new Region { On = true, Full = false, X = 0.1, Y = 0.1, W = 0.8, H = 0.8 } },
        FxKind.Music => new() { Kind = kind, Volume = 0.5 },
        _ => new() { Kind = kind },
    };

    [JsonIgnore] public bool Whole => Kind is FxKind.Crop or FxKind.Rotate or FxKind.Speed;
    [JsonIgnore] public bool Bound => Whole || Kind == FxKind.Fade;
    [JsonIgnore] public bool Picture => Kind is not (FxKind.Volume or FxKind.Music);

    private static bool Off(double v, double neutral = 0) => Math.Abs(v - neutral) > 0.001;

    [JsonIgnore] public bool HasEq => Off(Brightness) || Off(Contrast, 1) || Off(Saturation, 1);
    [JsonIgnore] public bool Silences => Kind == FxKind.Volume && Volume < 0.001;

    // Whether it changes anything as it's set now.
    [JsonIgnore] public bool Active => Kind switch
    {
        FxKind.Text => !string.IsNullOrWhiteSpace(Text),
        FxKind.Look => HasEq || Grayscale,
        FxKind.Crop => Area is { } a && (a.W < 0.999 || a.H < 0.999),
        FxKind.Rotate => Rotate != 0 || FlipH || FlipV,
        FxKind.Speed => Off(Speed, 1),
        FxKind.Fade => Length > 0.001,
        FxKind.Volume => Off(Volume, 1) || Normalize,
        FxKind.Music => !string.IsNullOrEmpty(Track),
        _ => true,
    };

    public bool Touches(double start, double end) => Start < end - 0.001 && End > start + 0.001;
    public bool Covers(double start, double end) => Start <= start + 0.001 && End >= end - 0.001;

    public Effect Clone()
    {
        var c = (Effect)MemberwiseClone();
        c.Area = Area?.Clone();
        return c;
    }

    // Moves it in time, along with the points of a moving box.
    public void Shift(double by)
    {
        Start += by; End += by;
        foreach (var k in Area?.Keys ?? []) k.T += by;
    }
}

// Projects from before effects were timeline items kept them all inside each segment.
public sealed class Extras
{
    public string? OverlayText;
    public double OverlayX = 0.5, OverlayY = 0.88;
    public double OverlaySizePercent = 6;
    public string OverlayColor = "FFFFFF";
    public bool OverlayBox = true;
    public Region Blur = new(), Pixelate = new(), Crop = new() { Full = false, X = 0, Y = 0, W = 1, H = 1 };
    public int CropShape;
    public double Speed = 1;
    public double Brightness, Contrast = 1, Saturation = 1;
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

    public IEnumerable<Effect> ToEffects(CutSegment s)
    {
        Effect Make(FxKind kind) { var e = Effect.New(kind); e.Start = s.Start; e.End = s.End; if (e.Bound) e.Segment = s; return e; }
        var all = new List<Effect>();
        var text = Make(FxKind.Text);
        (text.Text, text.X, text.Y, text.Size, text.Color, text.Box) = (OverlayText, OverlayX, OverlayY, OverlaySizePercent, OverlayColor, OverlayBox);
        all.Add(text);
        foreach (var (kind, r) in new[] { (FxKind.Blur, Blur), (FxKind.Pixelate, Pixelate), (FxKind.Crop, Crop) })
            if (r.On) { var e = Make(kind); e.Area = r.Clone(); e.Shape = kind == FxKind.Crop ? CropShape : 0; all.Add(e); }
        var look = Make(FxKind.Look);
        (look.Brightness, look.Contrast, look.Saturation, look.Grayscale) = (Brightness, Contrast, Saturation, Grayscale);
        all.Add(look);
        var turn = Make(FxKind.Rotate);
        (turn.Rotate, turn.FlipH, turn.FlipV) = (Rotate, FlipH, FlipV);
        all.Add(turn);
        var speed = Make(FxKind.Speed);
        speed.Speed = Speed;
        all.Add(speed);
        // Fades used to be measured in the finished video. Now they're measured on the timeline.
        foreach (var (length, end) in new[] { (FadeIn, false), (FadeOut, true) })
        {
            var fade = Make(FxKind.Fade);
            (fade.Length, fade.Out) = (Math.Min(length * Speed, s.Length), end);
            all.Add(fade);
        }
        var volume = Make(FxKind.Volume);
        (volume.Volume, volume.Normalize) = (Mute ? 0 : Volume, Normalize && !Mute);
        all.Add(volume);
        var music = Make(FxKind.Music);
        (music.Track, music.Volume, music.Replace) = (MusicPath, MusicVolume, ReplaceAudio);
        all.Add(music);
        return all.Where(e => e.Active);
    }
}
