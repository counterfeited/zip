using System.Globalization;
using System.Text;
using zip.Models;
using static zip.Models.Fmt;

namespace zip.Services;

// A piece is the part of a segment that comes from one video. When several are joined they're written to temporary files with
// uncompressed sound first, and everything that runs through the whole video, like music, is mixed in while joining them.
public sealed partial class FfmpegService
{
    private sealed record Piece(MediaInfo Info, double Offset, CutSegment Seg, double Start, double End, List<Effect> Fx)
    {
        // Timeline time where the piece begins.
        public double Origin => Offset + Start;
        public double Speed => Fx.FirstOrDefault(e => e.Kind == FxKind.Speed)?.Speed ?? 1;
        public double Length => (End - Start) / Speed;
    }

    // A song in the finished video: where it starts and how long it plays.
    private sealed record Cue(string Track, double From, double At, double Length, double Volume);

    private sealed class Plan
    {
        public required ExportOptions O;
        public required List<Piece> Pieces;
        public List<Cue> Cues = [];
        // Songs that play instead of the video's own sound.
        public List<Effect> Replacing = [];
        public required string Target;
        public string Temp = "";
        public bool Encode, Sound, Limit;
        public double FadeIn, FadeOut;
        public int FitWidth, FitHeight, FinalWidth, FinalHeight;
        public double FitFps;
        public string FitMatrix = "";
        public int Rate = 48000;
        public string Layout = "stereo";
        public Dictionary<Effect, double> Gains = [];
        public double Length => Pieces.Sum(p => p.Length);
        public bool Gif => O.Kind == OutputKind.Gif;
    }

    public async Task<ExportResult> ExportAsync(IReadOnlyList<(MediaInfo info, double offset)> sources, IReadOnlyList<CutSegment> segments, IReadOnlyList<Effect> effects, ExportOptions o,
        IProgress<(double fraction, string text)> progress, CancellationToken ct)
    {
        var first = sources[0].info;
        var folder = o.OutputFolder ?? Path.GetDirectoryName(first.Path)!;
        Directory.CreateDirectory(folder);
        var baseName = Path.GetFileNameWithoutExtension(first.Path);
        var temp = Path.Combine(Path.GetTempPath(), "zip", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        var produced = new List<string>();
        string? writing = null;
        try
        {
            var used = effects.Where(e => e.Active).ToList();
            if (used.FirstOrDefault(e => e.Kind == FxKind.Music && !File.Exists(e.Track)) is { } lost)
                return new ExportResult([], $"song not found:\n{lost.Track}", false);

            List<Piece> PiecesOf(CutSegment s) => sources
                .Select(p => (p.info, p.offset, start: Math.Max(s.Start, p.offset) - p.offset, end: Math.Min(s.End, p.offset + p.info.Duration) - p.offset))
                .Where(p => p.end - p.start > 0.001)
                .Select(p => new Piece(p.info, p.offset, s, p.start, p.end,
                    used.Where(e => e.Kind != FxKind.Music && (e.Bound ? e.Segment == s : true) && e.Touches(p.offset + p.start, p.offset + p.end)).ToList())).ToList();
            var jobs = segments.OrderBy(s => s.Start).Select(s => (first: s, last: s, pieces: PiecesOf(s))).Where(j => j.pieces.Count > 0).ToList();
            if (jobs.Count == 0) return new ExportResult([], "nothing to export", false);
            bool merge = o.Merge && jobs.Sum(j => j.pieces.Count) > 1;
            if (merge) jobs = [(jobs[0].first, jobs[^1].last, jobs.SelectMany(j => j.pieces).ToList())];

            var plans = new List<Plan>();
            foreach (var job in jobs)
            {
                var name = merge ? $"{baseName}-merged" : $"{baseName}-{FileTime(job.first.Start)}-{FileTime(job.first.End)}";
                plans.Add(MakePlan(first, job.pieces, used, o, Path.Combine(folder, name), temp));
            }
            if (o.Kind == OutputKind.Audio && plans.Any(p => !p.Sound)) return new ExportResult([], "no sound to export", false);
            var loud = plans.Where(p => p.Encode).SelectMany(p => p.Pieces).SelectMany(p => p.Fx).Where(e => e is { Kind: FxKind.Volume, Normalize: true }).Distinct().ToList();
            if (loud.Count > 0) progress.Report((0, "measuring loudness"));
            foreach (var e in loud)
            {
                double gain = await LoudnessGainAsync(sources, segments, e, ct);
                foreach (var plan in plans) plan.Gains[e] = gain;
            }

            double total = plans.Sum(p => p.Length), done = 0;
            foreach (var plan in plans)
            {
                plan.Target = Unique(plan.Target);
                double from = done;
                var part = new Report(f => progress.Report((Math.Min(0.99, (from + f * plan.Length) / total), "exporting")));
                writing = plan.Target;
                var err = plan.Encode ? await EncodeAsync(plan, part, ct) : await CopyAsync(plan, part, ct);
                if (err != null) return new ExportResult(produced, err, false);
                writing = null;
                produced.Add(plan.Target);
                done += plan.Length;
            }
            progress.Report((1, "done"));
            return new ExportResult(produced, null, false);
        }
        catch (OperationCanceledException)
        {
            foreach (var f in produced) try { File.Delete(f); } catch { }
            return new ExportResult([], null, true);
        }
        finally
        {
            // Whatever it was in the middle of is only half a video.
            if (writing != null) try { File.Delete(writing); } catch { }
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    // Unlike Progress, this reports right away and in order.
    private sealed class Report(Action<double> act) : IProgress<double> { void IProgress<double>.Report(double v) => act(v); }

    private static Plan MakePlan(MediaInfo first, List<Piece> pieces, List<Effect> used, ExportOptions o, string path, string temp)
    {
        o = o.Clone();
        bool Muted(Piece p) => p.Fx.Any(e => e.Silences && e.Covers(p.Origin, p.Offset + p.End));
        var fx = pieces.SelectMany(p => p.Fx).Distinct().ToList();
        var music = o.Kind == OutputKind.Gif ? [] : used.Where(e => e.Kind == FxKind.Music && pieces.Any(p => e.Touches(p.Origin, p.Offset + p.End))).ToList();
        bool allMuted = pieces.All(Muted), joined = pieces.Count > 1;
        // Leaving out the sound altogether doesn't need the video re-encoded.
        bool onlyMuted = allMuted && fx.All(e => e.Silences) && music.Count == 0;
        // What gets joined has to be the same all the way through, or players stop at the first change.
        bool alike = pieces.All(p => first.Matches(p.Info));
        bool encode = o.Mode == CutMode.FrameAccurate || o.Kind != OutputKind.Video || music.Count > 0 || fx.Count > 0 && !onlyMuted || joined && !alike;

        var plan = new Plan
        {
            O = o, Pieces = pieces, Encode = encode, Target = $"{path}.{OutputExtension(first, o, encode)}", Temp = temp,
            Sound = o.Kind != OutputKind.Gif && (music.Count > 0 || !allMuted && pieces.Any(p => p.Info.HasAudio)),
        };
        if (!encode) return plan;

        bool sameSound = pieces.All(p => p.Info.AudioFormat == first.AudioFormat) && pieces.All(p => p.Info.HasAudio);
        var format = first.AudioFormat.Split(' ');
        if (sameSound && int.TryParse(format[0], out var rate) && rate is 44100 or 48000) plan.Rate = rate;
        if (sameSound && format.Length > 1 && format[1] == "6") plan.Layout = "5.1";

        if (joined)
        {
            if (!alike) (plan.FitWidth, plan.FitHeight) = (first.Width, first.Height);
            if (!alike || pieces.Any(p => p.Speed != 1)) plan.FitFps = StandardFps(first);
            if (o.Codec == VideoCodecChoice.MatchSource) o.Codec = first.VideoCodec is "hevc" or "h265" ? VideoCodecChoice.H265 : VideoCodecChoice.H264;
            plan.FitMatrix = Matrix(first);
            var sizes = pieces.Select(p => OutputSize(p, plan)).ToList();
            if (sizes.Distinct().Count() > 1) (plan.FinalWidth, plan.FinalHeight) = sizes[0];
        }

        double Out(double t)
        {
            double at = 0;
            foreach (var p in pieces)
            {
                if (t <= p.Origin) break;
                at += (Math.Min(t, p.Offset + p.End) - p.Origin) / p.Speed;
            }
            return at;
        }
        plan.Replacing = music.Where(e => e.Replace).ToList();
        foreach (var e in music)
            if (Out(e.End) - Out(e.Start) is > 0.01 and var length) plan.Cues.Add(new Cue(e.Track!, e.From, Out(e.Start), length, e.Volume));
        // Music fades where the video begins and ends. Fades in between are only about their own segment.
        var fadeIn = pieces[0].Fx.FirstOrDefault(e => e is { Kind: FxKind.Fade, Out: false });
        var fadeOut = pieces[^1].Fx.FirstOrDefault(e => e is { Kind: FxKind.Fade, Out: true });
        plan.FadeIn = (fadeIn?.Length ?? 0) / pieces[0].Speed;
        plan.FadeOut = (fadeOut?.Length ?? 0) / pieces[^1].Speed;
        plan.Limit = plan.Cues.Count > 0 || fx.Any(e => e.Kind == FxKind.Volume && (e.Volume > 1.001 || e.Normalize));
        return plan;
    }

    private async Task<string?> CopyAsync(Plan plan, IProgress<double> progress, CancellationToken ct)
    {
        var files = new List<string>();
        double total = plan.Length, done = 0;
        bool joined = plan.Pieces.Count > 1;
        var ext = Path.GetExtension(plan.Target);
        foreach (var p in plan.Pieces)
        {
            var target = joined ? Path.Combine(plan.Temp, $"{Guid.NewGuid():N}{ext}") : plan.Target;
            double from = done;
            var part = new Report(f => progress.Report((from + f * p.Length) / total));
            double? videoEnd = null;
            bool copied = false;
            if (p.Info.HasVideo && plan.O.Mode == CutMode.Smart) copied = await SmartCutAsync(p.Info, plan.Sound, p.Start, p.End, target, plan.Temp, part, ct);
            else if (p.Info.HasVideo && p.End < p.Info.Duration - 0.05) videoEnd = CleanEnd(await PacketsAsync(p.Info, p.End, p.End + 2, ct), p.End, double.MaxValue)?.dts;
            if (!copied)
            {
                var err = plan.O.Mode == CutMode.Smart && p.Info.HasVideo
                    ? await EncodePieceAsync(plan, p, target, true, part, ct)
                    : await RunJobAsync(CopyArgs(p, plan.Sound, target, videoEnd), p.Length, part, ct);
                if (err != null) return err;
            }
            files.Add(target);
            done += p.Length;
        }
        if (!joined) return null;
        string[] tag = plan.O.Mode == CutMode.Smart && plan.Pieces[0].Info.VideoCodec == "hevc" && ext is ".mp4" or ".mov" ? ["-tag:v", "hev1"] : [];
        var list = WriteList(plan.Temp, files.Select(f => $"file '{Quote(f)}'"));
        var (code, _, e) = await RunAsync(FfmpegPath!, ["-hide_banner", "-y", "-f", "concat", "-safe", "0", "-i", list, "-map", "0", "-c", "copy", .. tag, .. FastStart(ext), plan.Target], null, ct);
        return code == 0 ? null : Tail(e);
    }

    private async Task<string?> EncodeAsync(Plan plan, IProgress<double> progress, CancellationToken ct)
    {
        if (plan.Pieces.Count == 1) return await EncodePieceAsync(plan, plan.Pieces[0], plan.Target, true, progress, ct);

        double total = plan.Length, done = 0;
        var files = new List<(string file, double length)>();
        bool hw = UseHardware(plan);
        for (int i = 0; i < plan.Pieces.Count; i++)
        {
            var p = plan.Pieces[i];
            var target = Path.Combine(plan.Temp, $"{Guid.NewGuid():N}.mov");
            double from = done;
            var err = await RunJobAsync(EncodeArgs(plan, p, target, hw, false), p.Length, new Report(f => progress.Report((from + f * p.Length) / total * 0.97)), ct);
            if (err != null && hw)
            {
                // Pieces from two encoders don't always join, so start over without the graphics card.
                hw = false; i = -1; done = 0; files.Clear();
                continue;
            }
            if (err != null) return err;
            files.Add((target, p.Length));
            done += p.Length;
        }
        var list = WriteList(plan.Temp, files.SelectMany(f => new[] { $"file '{Quote(f.file)}'", $"duration {Inv(f.length)}" }));
        return await RunJobAsync(JoinArgs(plan, list), total, new Report(f => progress.Report(0.97 + f * 0.03)), ct);
    }

    private bool UseHardware(Plan plan) => plan.O.Kind == OutputKind.Video && plan.O.Hardware && HasHardwareEncoder;

    private async Task<string?> EncodePieceAsync(Plan plan, Piece p, string target, bool direct, IProgress<double> progress, CancellationToken ct)
    {
        string? err = null;
        bool hw = UseHardware(plan);
        for (int attempt = 0; attempt < (hw ? 2 : 1); attempt++)
            if ((err = await RunJobAsync(EncodeArgs(plan, p, target, hw && attempt == 0, direct), p.Length, progress, ct)) == null) return null;
        return err;
    }

    private async Task<string?> RunJobAsync(List<string> args, double length, IProgress<double> progress, CancellationToken ct)
    {
        var (code, _, e) = await RunAsync(FfmpegPath!, ["-hide_banner", "-y", "-nostdin", "-progress", "pipe:1", "-nostats", .. args], line =>
        {
            if (line.StartsWith("out_time_us=") && double.TryParse(line[12..], CultureInfo.InvariantCulture, out var us) && length > 0)
                progress.Report(Math.Clamp(us / 1e6 / length, 0, 1));
        }, ct);
        return code == 0 ? null : Tail(e);
    }

    private static string Quote(string p) => p.Replace("\\", "/").Replace("'", "'\\''");

    private static string WriteList(string temp, IEnumerable<string> lines)
    {
        var list = Path.Combine(temp, $"list{Guid.NewGuid():N}.txt");
        File.WriteAllLines(list, lines.Prepend("ffconcat version 1.0"));
        return list;
    }

    private static string[] FastStart(string ext) => ext is ".mp4" or ".mov" or ".m4v" ? ["-movflags", "+faststart"] : [];

    private static (int w, int h) OutputSize(Piece p, Plan plan)
    {
        var (w, h) = plan.FitWidth > 0 ? (plan.FitWidth, plan.FitHeight) : (p.Info.Width, p.Info.Height);
        if (p.Fx.Any(e => e is { Kind: FxKind.Rotate, Rotate: 90 or 270 })) (w, h) = (h, w);
        return p.Fx.FirstOrDefault(e => e.Kind == FxKind.Crop)?.Area is { } c ? (Even(w * c.W), Even(h * c.H)) : (w, h);
    }

    // Files that don't say which colors they use are read the way players read them.
    private static string Matrix(MediaInfo info) => info.ColorSpace switch
    {
        "bt709" => "bt709", "smpte170m" or "bt470bg" => "bt601", "bt2020nc" => "bt2020",
        _ => info.Height >= 720 ? "bt709" : "bt601",
    };

    private static double StandardFps(MediaInfo info)
    {
        double fps = info.NominalFps > 0 && info.NominalFps < info.Fps * 1.5 ? info.NominalFps : info.Fps;
        double near = new[] { 24000 / 1001.0, 24, 25, 30000 / 1001.0, 30, 48, 50, 60000 / 1001.0, 60, 90, 100, 120, 144, 165, 240 }.MinBy(f => Math.Abs(f - fps));
        return Math.Abs(near - fps) < fps * 0.005 ? near : fps;
    }

    private static int Even(double v) => Math.Max(2, (int)(v / 2) * 2);

    public static string OutputExtension(MediaInfo info, ExportOptions o, bool encode)
    {
        if (o.Kind == OutputKind.Gif) return "gif";
        if (o.Kind == OutputKind.Audio) return o.AudioFormat;
        if (o.VideoContainer != "same") return o.VideoContainer;
        if (!encode) return string.IsNullOrEmpty(info.Container) ? "mp4" : info.Container;
        return info.Container == "mkv" ? "mkv" : "mp4";
    }

    private static List<string> CopyArgs(Piece p, bool sound, string target, double? videoEnd)
    {
        var a = new List<string>();
        void A(params string[] s) => a.AddRange(s);
        var ext = Path.GetExtension(target).ToLowerInvariant();
        double dur = p.End - p.Start;
        bool ownEnd = videoEnd > p.Start;
        if (ownEnd) A("-ss", Inv(p.Start), "-t", Inv(videoEnd!.Value - p.Start - 0.0005), "-i", p.Info.Path);
        A("-ss", Inv(p.Start), "-t", Inv(dur), "-i", p.Info.Path);
        var rest = ownEnd ? "1" : "0";
        A("-map", "0:v?");
        if (sound) A("-map", rest + ":a?");
        if (ext == ".mkv") A("-map", rest + ":s?");
        A("-c", "copy", "-map_metadata", "0", "-avoid_negative_ts", "make_zero");
        A(FastStart(ext));
        A(target);
        return a;
    }

    // Everything a piece's picture goes through. Filters see timeline time, so effects can use their own times as they are.
    private static List<string> PictureFilters(Plan plan, Piece p, bool still = false)
    {
        var vf = new List<string>();
        double origin = p.Origin, end = p.Offset + p.End;
        bool timed = false;
        string On(Effect e)
        {
            if (e.Covers(origin, end)) return "";
            timed = true;
            return $":enable=gte(t\\,{Inv(e.Start - 0.0005)})*lt(t\\,{Inv(e.End - 0.0005)})";
        }
        IEnumerable<Effect> All(FxKind kind) => p.Fx.Where(e => e.Kind == kind);

        foreach (var e in All(FxKind.Look))
        {
            var on = On(e);
            if (e.HasEq) vf.Add($"eq=brightness={Inv(e.Brightness)}:contrast={Inv(e.Contrast)}:saturation={Inv(e.Saturation)}{on}");
            if (e.Grayscale) vf.Add("hue=s=0" + on);
        }
        var turn = All(FxKind.Rotate).FirstOrDefault();
        if (turn?.FlipH == true) vf.Add("hflip");
        if (turn?.FlipV == true) vf.Add("vflip");
        if (turn?.Rotate is 90 or 180 or 270) vf.Add(turn.Rotate switch { 90 => "transpose=1", 180 => "hflip,vflip", _ => "transpose=2" });
        bool turned = turn?.Rotate is 90 or 270;
        double frameH = Math.Max(1, plan.FitHeight > 0 ? (turned ? plan.FitWidth : plan.FitHeight) : turned ? p.Info.Width : p.Info.Height);
        int n = 0;
        foreach (var e in All(FxKind.Blur).Concat(All(FxKind.Pixelate)))
        {
            int size = Math.Max(2, (int)Math.Round(e.Area!.Strength / 100 * frameH * 0.06));
            var filter = e.Kind == FxKind.Blur ? $"gblur=sigma={Inv(Math.Max(1, e.Area.Strength / 100 * frameH * 0.03))}" : $"pixelize=w={size}:h={size}";
            timed |= e.Area.Moves;
            vf.Add(Obscure(e.Area, ++n, filter, On(e)));
        }
        var (outW, outH) = OutputSize(p, plan);
        if (All(FxKind.Crop).FirstOrDefault()?.Area is { } crop) vf.Add($"crop=w={outW}:h={outH}:x=trunc(iw*{Inv(crop.X)}/2)*2:y=trunc(ih*{Inv(crop.Y)}/2)*2");
        foreach (var e in All(FxKind.Text))
        {
            var tf = Path.Combine(plan.Temp, $"{Guid.NewGuid():N}.txt");
            File.WriteAllText(tf, e.Text!.ReplaceLineEndings("\n"), new UTF8Encoding(false));
            int size = outH > 2 ? Math.Max(10, (int)(outH * e.Size / 100)) : 48;
            vf.Add($"drawtext=fontfile='C\\:/Windows/Fonts/segoeui.ttf':textfile='{EscapePath(tf)}':expansion=none:fontcolor=0x{e.Color}:fontsize={size}"
                + $":x=max(0\\,min(w-text_w\\,w*{Inv(e.X)}-text_w/2)):y=max(0\\,min(h-text_h\\,h*{Inv(e.Y)}-text_h/2))"
                + (e.Box ? $":box=1:boxcolor=black@0.5:boxborderw={size / 3}" : "") + On(e));
        }
        if (plan.FinalWidth > 0 && (outW != plan.FinalWidth || outH != plan.FinalHeight))
            vf.Add($"scale={plan.FinalWidth}:{plan.FinalHeight}:force_original_aspect_ratio=decrease,pad={plan.FinalWidth}:{plan.FinalHeight}:(ow-iw)/2:(oh-ih)/2,setsar=1");
        foreach (var e in All(FxKind.Fade))
        {
            timed = true;
            vf.Add($"fade=t={(e.Out ? "out" : "in")}:st={Inv(e.Start)}:d={Inv(e.Length)}");
        }
        if (timed) { vf.Insert(0, $"setpts=PTS+round({Inv(origin)}/TB)"); vf.Add($"setpts=PTS-round({Inv(origin)}/TB)"); }

        if (plan.FitWidth > 0)
        {
            // Every piece gets the size and colors of the first video.
            vf.Insert(0, $"scale={plan.FitWidth}:{plan.FitHeight}:force_original_aspect_ratio=decrease:force_divisible_by=2:in_color_matrix={Matrix(p.Info)}:out_color_matrix={plan.FitMatrix}:out_range=tv,"
                + $"pad={plan.FitWidth}:{plan.FitHeight}:(ow-iw)/2:(oh-ih)/2,setsar=1");
        }
        if (still) return vf;
        if (p.Speed != 1)
        {
            vf.Add($"setpts=PTS/{Inv(p.Speed)}");
            if (p.Speed < 1 && p.Info.Fps > 0 && plan.FitFps <= 0) vf.Add($"fps={Inv(p.Info.Fps)}");
        }
        if (plan.FitFps > 0) vf.Add($"fps={Inv(plan.FitFps)}");
        if (plan.FitWidth > 0 && !plan.Gif)
            vf.Add($"format=yuv420p,setparams=range=tv:color_primaries=unknown:color_trc=unknown:colorspace={plan.FitMatrix switch { "bt601" => "smpte170m", "bt2020" => "bt2020nc", var m => m }}");
        return vf;
    }

    private static string Obscure(Region r, int n, string filter, string on)
    {
        if (r.Full) return filter + on;
        string W = Inv(r.W), H = Inv(r.H), X = Inv(r.X), Y = Inv(r.Y);
        if (r.Moves)
        {
            var keys = r.SimplifiedKeys(80);
            X = "(" + MotionExpr(keys, k => k.X, 0, keys.Count - 1) + ")";
            Y = "(" + MotionExpr(keys, k => k.Y, 0, keys.Count - 1) + ")";
        }
        return $"split[a{n}][b{n}];[b{n}]crop=w=trunc(iw*{W}/2)*2:h=trunc(ih*{H}/2)*2:x=trunc(iw*{X}/2)*2:y=trunc(ih*{Y}/2)*2,{filter}[c{n}];"
             + $"[a{n}][c{n}]overlay=x=trunc(W*{X}/2)*2:y=trunc(H*{Y}/2)*2{on}";
    }

    private static string MotionExpr(List<RegionKey> k, Func<RegionKey, double> v, int lo, int hi)
    {
        static string N(double d) => d.ToString("0.####", CultureInfo.InvariantCulture);
        if (lo == hi) return N(v(k[lo]));
        if (hi - lo == 1)
        {
            double t0 = k[lo].T, t1 = k[hi].T, slope = (v(k[hi]) - v(k[lo])) / (t1 - t0);
            return $"{N(v(k[lo]))}+({Inv(slope)})*(clip(t\\,{N(t0)}\\,{N(t1)})-({N(t0)}))";
        }
        int mid = (lo + hi) / 2;
        return $"if(lt(t\\,{N(k[mid].T)})\\,{MotionExpr(k, v, lo, mid)}\\,{MotionExpr(k, v, mid, hi)})";
    }

    // What a piece's own sound goes through, ending up exactly as long as the piece.
    private static string SoundFilters(Plan plan, Piece p, IEnumerable<Effect> replacing)
    {
        double origin = p.Origin, end = p.Offset + p.End;
        var af = new List<string>();
        string On(Effect e) => e.Covers(origin, end) ? "" : $":enable=gte(t\\,{Inv(e.Start)})*lt(t\\,{Inv(e.End)})";
        foreach (var e in p.Fx.Where(e => e.Kind == FxKind.Volume))
            af.Add($"volume={Inv(e.Volume * plan.Gains.GetValueOrDefault(e, 1))}{On(e)}");
        foreach (var e in replacing) af.Add("volume=0" + On(e));
        foreach (var e in p.Fx.Where(e => e.Kind == FxKind.Fade)) af.Add($"afade=t={(e.Out ? "out" : "in")}:st={Inv(e.Start)}:d={Inv(e.Length)}");
        if (af.Count > 0)
        {
            af.Insert(0, $"asetnsamples=n=480,asetpts=PTS+round({Inv(origin)}/TB)");
            af.Add($"asetpts=PTS-round({Inv(origin)}/TB)");
        }
        af.Insert(0, $"aresample={plan.Rate}:async=1:first_pts=0,aformat=sample_fmts=fltp:channel_layouts={plan.Layout}");
        if (p.Speed != 1) for (var s = p.Speed; ; s /= 0.5) { if (s >= 0.5) { af.Add($"atempo={Inv(s)}"); break; } af.Add("atempo=0.5"); }
        af.Add($"apad,atrim=end={Inv(p.Length)}");
        return string.Join(",", af);
    }

    // Mixes the songs into sound that runs from the start to the end of the finished video.
    private static string Mix(Plan plan, string source, int firstSong)
    {
        var graph = new StringBuilder(source);
        if (plan.Cues.Count == 0) return graph.Append(plan.Limit ? $",{Limiter}[aout]" : "[aout]").ToString();
        graph.Append("[own];");
        double total = plan.Length;
        for (int i = 0; i < plan.Cues.Count; i++)
        {
            var c = plan.Cues[i];
            graph.Append($"[{firstSong + i}:a:0]aresample={plan.Rate},aformat=sample_fmts=fltp:channel_layouts={plan.Layout},atrim=start={Inv(c.From)},asetpts=PTS-STARTPTS,atrim=end={Inv(c.Length)},volume={Inv(c.Volume)}");
            if (c.At > 0) graph.Append($",adelay=delays={(long)Math.Round(c.At * plan.Rate)}S:all=1");
            if (plan.FadeIn > 0) graph.Append($",afade=t=in:st=0:d={Inv(plan.FadeIn)}");
            if (plan.FadeOut > 0) graph.Append($",afade=t=out:st={Inv(Math.Max(0, total - plan.FadeOut))}:d={Inv(plan.FadeOut)}");
            graph.Append($"[song{i}];");
        }
        graph.Append("[own]");
        for (int i = 0; i < plan.Cues.Count; i++) graph.Append($"[song{i}]");
        return graph.Append($"amix=inputs={plan.Cues.Count + 1}:duration=first:dropout_transition=0:normalize=0,{Limiter}[aout]").ToString();
    }

    // Only touches peaks that would be too loud to store.
    private const string Limiter = "alimiter=limit=0.98:level=false:latency=1";

    private List<string> EncodeArgs(Plan plan, Piece p, string target, bool hw, bool direct)
    {
        var a = new List<string>();
        void A(params string[] s) => a.AddRange(s);
        var inputs = new List<string> { "-ss", Inv(p.Start), "-t", Inv(p.End - p.Start), "-i", p.Info.Path };
        var o = plan.O;
        bool picture = o.Kind != OutputKind.Audio && p.Info.HasVideo;
        if (picture)
        {
            var vf = PictureFilters(plan, p);
            if (plan.Gif && direct) vf.Add($"{GifSize(o)},split[s0][s1];[s0]palettegen[p];[s1][p]paletteuse");
            A("-map", "0:v:0");
            if (vf.Count > 0) A("-vf", string.Join(",", vf));
            if (!plan.Gif || !direct) A(VideoEncoderArgs(p.Info, o, hw));
        }
        else A("-vn");

        if (!plan.Sound) A("-an");
        else
        {
            var replacing = plan.Cues.Count == 0 ? [] : plan.Replacing.Where(e => e.Touches(p.Origin, p.Offset + p.End)).ToList();
            bool plain = direct && p.Info.HasAudio && plan.Cues.Count == 0 && !p.Fx.Any(e => e.Kind is FxKind.Volume or FxKind.Fade or FxKind.Speed);
            if (plain) A("-map", "0:a:0");
            else
            {
                int next = 1;
                if (!p.Info.HasAudio) { inputs.AddRange(["-f", "lavfi", "-t", Inv(p.Length), "-i", $"anullsrc=r={plan.Rate}:cl={plan.Layout}"]); next = 2; }
                var own = p.Info.HasAudio ? "[0:a:0]" + SoundFilters(plan, p, replacing) : $"[1:a:0]aformat=sample_fmts=fltp,atrim=end={Inv(p.Length)}";
                if (direct) foreach (var c in plan.Cues) inputs.AddRange(["-stream_loop", "-1", "-i", c.Track]);
                A("-filter_complex", direct ? Mix(plan, own, next) : own + "[aout]", "-map", "[aout]", "-ar", plan.Rate.ToString(CultureInfo.InvariantCulture));
            }
            A(direct ? AudioEncoderArgs(o) : ["-c:a", "pcm_f32le"]);
        }
        A(FastStart(Path.GetExtension(target).ToLowerInvariant()));
        A("-t", Inv(p.Length), "-sn", "-map_metadata", "0", target);
        return [.. inputs, .. a];
    }

    private List<string> JoinArgs(Plan plan, string list)
    {
        var a = new List<string>();
        void A(params string[] s) => a.AddRange(s);
        var o = plan.O;
        A("-f", "concat", "-safe", "0", "-i", list);
        foreach (var c in plan.Cues) A("-stream_loop", "-1", "-i", c.Track);
        if (plan.Gif) A("-filter_complex", $"[0:v:0]{GifSize(o)},split[s0][s1];[s0]palettegen[p];[s1][p]paletteuse[v]", "-map", "[v]");
        else if (o.Kind == OutputKind.Video && plan.Pieces.Any(p => p.Info.HasVideo))
        {
            A("-map", "0:v:0", "-c:v", "copy");
            if (o.Codec == VideoCodecChoice.H265 && Path.GetExtension(plan.Target) is ".mp4" or ".mov") A("-tag:v", "hvc1");
        }
        if (plan.Sound)
        {
            A("-filter_complex", Mix(plan, "[0:a:0]aresample=async=1:first_pts=0", 1), "-map", "[aout]", "-ar", plan.Rate.ToString(CultureInfo.InvariantCulture));
            A(AudioEncoderArgs(o));
        }
        A(FastStart(Path.GetExtension(plan.Target)));
        A("-t", Inv(plan.Length), plan.Target);
        return a;
    }

    private static string GifSize(ExportOptions o) => $"fps={o.GifFps}" + (o.GifWidth > 0 ? $",scale=min({o.GifWidth}\\,iw):-1:flags=lanczos" : "");

    private static string EscapePath(string p) => p.Replace('\\', '/').Replace(":", "\\:").Replace("'", "\\'");

    private static string[] AudioEncoderArgs(ExportOptions o) => (o.Kind == OutputKind.Audio ? o.AudioFormat : "") switch
    {
        "mp3" => ["-c:a", "libmp3lame", "-q:a", "2"],
        "flac" => ["-c:a", "flac"],
        "wav" => ["-c:a", "pcm_s16le"],
        _ => ["-c:a", "aac", "-b:a", "192k"],
    };

    private static readonly (string name, Func<string, string[]> args)[] HwEncoders =
    [
        ("nvenc", q => ["-preset", "p4", "-rc", "vbr", "-cq", q, "-b:v", "0"]),
        ("qsv", q => ["-global_quality", q, "-preset", "medium"]),
        ("amf", q => ["-quality", "quality", "-rc", "cqp", "-qp_i", q, "-qp_p", q, "-qp_b", q]),
    ];

    private string[] VideoEncoderArgs(MediaInfo info, ExportOptions o, bool hw)
    {
        bool h265 = o.Codec == VideoCodecChoice.H265 || (o.Codec == VideoCodecChoice.MatchSource && info.VideoCodec is "hevc" or "h265");
        var q = o.Quality.ToString(CultureInfo.InvariantCulture);
        string[] tag = h265 ? ["-tag:v", "hvc1"] : [];
        if (hw)
            foreach (var (name, args) in HwEncoders)
            {
                var enc = $"{(h265 ? "hevc" : "h264")}_{name}";
                if (Encoders.Contains(enc)) return ["-c:v", enc, .. args(q), .. tag];
            }
        return h265
            ? ["-c:v", "libx265", "-preset", "medium", "-crf", (o.Quality + 4).ToString(CultureInfo.InvariantCulture), "-pix_fmt", "yuv420p", .. tag]
            : ["-c:v", "libx264", "-preset", "medium", "-crf", q, "-pix_fmt", "yuv420p"];
    }

    private readonly Dictionary<string, double> _gains = [];

    // How much louder or quieter an effect's part of the video has to be to reach the usual loudness for online video.
    public async Task<double> LoudnessGainAsync(IReadOnlyList<(MediaInfo info, double offset)> sources, IReadOnlyList<CutSegment> segments, Effect e, CancellationToken ct)
    {
        var parts = (from s in segments
                     from p in sources
                     let start = Math.Max(Math.Max(s.Start, e.Start), p.offset) - p.offset
                     let end = Math.Min(Math.Min(s.End, e.End), p.offset + p.info.Duration) - p.offset
                     where p.info.HasAudio && end - start > 0.01
                     select (p.info.Path, start, length: end - start)).ToList();
        if (parts.Count == 0) return 1;
        var key = string.Join("|", parts);
        lock (_gains) if (_gains.TryGetValue(key, out var known)) return known;
        var args = new List<string> { "-hide_banner", "-nostats" };
        foreach (var (path, start, length) in parts) args.AddRange(["-vn", "-ss", Inv(start), "-t", Inv(length), "-i", path]);
        var graph = string.Concat(parts.Select((_, i) => $"[{i}:a:0]aresample=48000,aformat=channel_layouts=stereo[a{i}];")) + string.Concat(parts.Select((_, i) => $"[a{i}]"))
            + $"concat=n={parts.Count}:v=0:a=1,ebur128=framelog=quiet[out]";
        args.AddRange(["-filter_complex", graph, "-map", "[out]", "-f", "null", "-"]);
        var (code, _, text) = await RunAsync(FfmpegPath!, args.ToArray(), null, ct);
        var match = System.Text.RegularExpressions.Regex.Match(text, @"I:\s*(-?[\d.]+) LUFS", System.Text.RegularExpressions.RegexOptions.RightToLeft);
        // Quieter than this is silence, and turning that up only brings out noise.
        double gain = code == 0 && match.Success && double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) is > -60 and var now ? Math.Pow(10, Math.Min(-16 - now, 30) / 20) : 1;
        lock (_gains) _gains[key] = gain;
        return gain;
    }

    // Saves one frame the way it will look in the finished video.
    public async Task<string> SnapshotAsync(MediaInfo info, double offset, double local, CutSegment? seg, IEnumerable<Effect> effects, string folder)
    {
        double t = offset + local;
        var fx = effects.Where(e => e.Active && e.Picture && e.Kind != FxKind.Speed && (e.Bound ? seg != null && e.Segment == seg : t >= e.Start - 0.0005 && t < e.End - 0.0005)).ToList();
        var temp = Path.Combine(Path.GetTempPath(), "zip", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var piece = new Piece(info, offset, seg ?? new CutSegment(t, t), local, local + 0.0004, fx);
            var vf = PictureFilters(new Plan { O = new(), Pieces = [piece], Target = "", Temp = temp }, piece, true);
            var target = Unique(Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(info.Path)}-{FileTime(local)}.png"));
            string[] filter = vf.Count > 0 ? ["-vf", string.Join(",", vf)] : [];
            var (code, _, err) = await RunAsync(FfmpegPath!, ["-hide_banner", "-y", "-ss", Inv(local), "-i", info.Path, "-map", "0:v:0", .. filter, "-frames:v", "1", target], null, default);
            return code == 0 && File.Exists(target) ? target : throw new InvalidOperationException(Tail(err));
        }
        finally { try { Directory.Delete(temp, true); } catch { } }
    }
}
