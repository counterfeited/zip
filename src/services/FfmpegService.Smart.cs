using System.Globalization;
using zip.Models;
using static zip.Models.Fmt;

namespace zip.Services;

public sealed partial class FfmpegService
{
    private readonly record struct Packet(double Pts, double Dts, bool Key);

    // Packets from the keyframe before "from" up to "to", in decode order. Empty when timestamps are missing.
    private async Task<List<Packet>> PacketsAsync(MediaInfo info, double from, double to, CancellationToken ct)
    {
        var list = new List<Packet>();
        bool bad = false;
        static bool Num(string s, out double v) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        string At(double t) => Inv(Math.Max(0, t) + info.StartTime);
        await RunAsync(FfprobePath!, ["-v", "error", "-select_streams", "v:0", "-read_intervals", $"{At(from)}%{At(to)}",
            "-show_entries", "packet=pts_time,dts_time,flags", "-of", "csv=p=0", info.Path], line =>
        {
            var p = line.Split(',');
            if (p.Length < 3) return;
            if (Num(p[0], out var pts)) list.Add(new(pts - info.StartTime, Num(p[1], out var dts) ? dts - info.StartTime : double.NaN, p[2].StartsWith('K')));
            else bad = true;
        }, ct);
        // Matroska has no decode times for the first packets after a seek, so count back from the first known one.
        for (int i = list.Count - 2; i >= 0; i--)
            if (double.IsNaN(list[i].Dts)) list[i] = list[i] with { Dts = list[i + 1].Dts - 1 / info.Fps };
        if (list.Count > 0 && double.IsNaN(list[^1].Dts)) bad = true;
        int key = list.FindIndex(p => p.Key);
        return bad || key < 0 ? [] : list[key..];
    }

    // The point nearest "end" where copying can stop without losing or repeating a frame.
    private static (double pts, double dts)? CleanEnd(List<Packet> p, double end, double latest)
    {
        (double pts, double dts)? best = null;
        var next = new double[p.Count + 1];
        next[p.Count] = double.MaxValue;
        for (int i = p.Count - 1; i >= 0; i--) next[i] = Math.Min(next[i + 1], p[i].Pts);
        double max = double.MinValue;
        for (int i = 0; i < p.Count; max = Math.Max(max, p[i].Pts), i++)
            if (max < next[i] && next[i] <= latest && (best == null || Math.Abs(next[i] - end) < Math.Abs(best.Value.pts - end)))
                best = (next[i], p[i].Dts);
        return best;
    }

    private static string Floor(double t) => Inv(Math.Floor(Math.Max(0, t) * 1e6 + 0.01) / 1e6);

    // Re-encodes only the frames before the first keyframe and after the last clean stop, and copies everything between.
    private async Task<bool> SmartCutAsync(MediaInfo info, bool sound, double start, double end, string target, string temp, IProgress<double> progress, CancellationToken ct)
    {
        bool hevc = info.VideoCodec == "hevc";
        var ext = Path.GetExtension(target).TrimStart('.').ToLowerInvariant();
        if (ext is not ("mp4" or "mov" or "m4v" or "mkv") || info.Interlaced) return false;
        if (!(info.VideoCodec == "h264" && info.PixelFormat is "yuv420p" or "yuvj420p") && !(hevc && info.PixelFormat is "yuv420p" or "yuv420p10le")) return false;

        List<Packet> head = [];
        Packet? first = null;
        foreach (var span in new[] { 10.0, 60, 600 })
        {
            head = await PacketsAsync(info, start, Math.Min(end, start + span), ct);
            first = head.Where(p => p.Key && p.Pts >= start - 0.002).Cast<Packet?>().FirstOrDefault();
            if (first != null || start + span >= end) break;
        }
        if (first is not { } key || key.Pts >= end - 0.002) return false;
        if (head.Where(p => Math.Abs(p.Pts - start) < 0.002).Cast<Packet?>().FirstOrDefault() is { } exact) start = exact.Pts;
        double copyEnd = end, copyEndDts = 0;
        bool toEof = end >= info.Duration - 0.002;
        if (!toEof)
        {
            if (CleanEnd(await PacketsAsync(info, end, end + 2, ct), end, end + 0.002) is not { } stop || stop.pts <= key.Pts + 0.002) return false;
            (copyEnd, copyEndDts) = stop;
        }

        var id = Guid.NewGuid().ToString("N");
        var list = new List<(string file, double length)>();
        async Task<bool> Run(params string[] args) => (await RunAsync(FfmpegPath!, ["-hide_banner", "-y", "-nostdin", "-v", "error", .. args], null, ct)).code == 0;
        string[] ts = ["-muxdelay", "0", "-muxpreload", "0", "-output_ts_offset", "10", "-f", "mpegts"];

        async Task<bool> Encode(double from, double to, double delay, string name)
        {
            var file = Path.Combine(temp, $"{id}-{name}.ts");
            string[] codec = hevc
                ? ["-c:v", "libx265", "-preset", "medium", "-crf", "18", "-bf", "0", "-x265-params", "log-level=none:bframes=0", "-pix_fmt", info.PixelFormat]
                : ["-c:v", "libx264", "-preset", "medium", "-crf", "16", "-bf", "0", "-pix_fmt", info.PixelFormat];
            // Start decoding a second early: seeking straight to a frame shown just before an open-GOP keyframe skips it.
            double early = Math.Max(0, from - 1);
            if (!await Run(["-noautorotate", "-ss", Floor(early), "-i", info.Path, "-ss", Floor(from - early), "-t", Inv(to - from - 0.0005), "-map", "0:v:0", "-an", "-sn", "-dn",
                "-fps_mode", "passthrough", "-enc_time_base", "1:90000", .. codec, "-bsf:v", $"setts=dts=DTS-{Inv(Math.Max(0, delay))}/TB", .. ts, file])) return false;
            list.Add((file, to - from));
            return true;
        }

        if (key.Pts - start > 0.002 && !await Encode(start, key.Pts, key.Pts - key.Dts, "head")) return false;
        progress.Report(0.3);

        var body = Path.Combine(temp, $"{id}-body.ts");
        string[] stopAt = toEof ? [] : ["-t", Inv(copyEndDts - key.Pts - 0.0005)];
        if (!toEof && copyEndDts - key.Pts <= 0.001) return false;
        if (!await Run(["-ss", Floor(key.Pts), .. stopAt, "-i", info.Path, "-map", "0:v:0", "-c", "copy",
            "-bsf:v", $"noise=drop='lt(pts*tb,-0.002)',{(hevc ? "hevc" : "h264")}_mp4toannexb", .. ts, body])) return false;
        list.Add((body, copyEnd - key.Pts));
        progress.Report(0.6);

        if (!toEof && end - copyEnd > 0.002 && !await Encode(copyEnd, end, copyEnd - copyEndDts, "tail")) return false;
        progress.Report(0.8);

        var script = Path.Combine(temp, id + ".ffconcat");
        File.WriteAllLines(script, list.SelectMany(l => new[] { $"file '{Path.GetFileName(l.file)}'", $"duration {Inv(l.length)}" }).Prepend("ffconcat version 1.0"));
        string[] audio = info.HasAudio && sound ? ["-map", "1:a"] : [];
        string[] rotate = info.Rotation != 0 ? ["-display_rotation:v:0", info.Rotation.ToString(CultureInfo.InvariantCulture)] : [];
        string[] mp4 = ext == "mkv" ? ["-map", "1:s?"] : hevc ? ["-tag:v", "hev1", "-movflags", "+faststart"] : ["-movflags", "+faststart"];
        if (!await Run([.. rotate, "-f", "concat", "-safe", "0", "-i", script, "-ss", Inv(start), "-t", Inv(end - start), "-i", info.Path,
            "-map", "0:v:0", .. audio, "-c", "copy", "-map_metadata", "1", .. mp4, target])) return false;

        foreach (var join in new[] { key.Pts - start, copyEnd - start })
        {
            if (join < 0.01 || join > end - start - 0.01) continue;
            var (code, _, errors) = await RunAsync(FfmpegPath!, ["-v", "error", "-ss", Inv(Math.Max(0, join - 0.5)), "-t", "1", "-i", target, "-map", "0:v:0", "-f", "null", "-"], null, ct);
            if (code != 0 || errors.Trim().Length > 0) return false;
        }
        progress.Report(1);
        return true;
    }
}
