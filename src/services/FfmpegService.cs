using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using zip.Models;
using static zip.Models.Fmt;

namespace zip.Services;

public sealed partial class FfmpegService
{
    public string? FfmpegPath { get; private set; }
    public string? FfprobePath { get; private set; }
    public HashSet<string> Encoders { get; private set; } = new();
    public bool Available => FfmpegPath != null && FfprobePath != null;
    public bool HasHardwareEncoder => new[] { "h264_nvenc", "h264_qsv", "h264_amf" }.Any(Encoders.Contains);

    public bool Locate(string? preferred)
    {
        FfmpegPath = Find("ffmpeg.exe", preferred);
        var dir = FfmpegPath == null ? null : Path.GetDirectoryName(FfmpegPath);
        FfprobePath = dir != null && File.Exists(Path.Combine(dir, "ffprobe.exe")) ? Path.Combine(dir, "ffprobe.exe") : Find("ffprobe.exe", null);
        return Available;
    }

    private static string? Find(string exe, string? preferred)
    {
        if (!string.IsNullOrEmpty(preferred) && File.Exists(preferred)) return preferred;
        var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        var dirs = new List<string> { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "ffmpeg") };
        dirs.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(d => d.Trim('"')));
        if (!string.IsNullOrEmpty(local)) dirs.Add(Path.Combine(local, "Microsoft", "WinGet", "Links"));
        foreach (var d in dirs)
            try { var f = Path.Combine(d, exe); if (File.Exists(f)) return f; } catch { }
        if (string.IsNullOrEmpty(local)) return null;
        try
        {
            foreach (var d in Directory.EnumerateDirectories(Path.Combine(local, "Microsoft", "WinGet", "Packages"), "Gyan.FFmpeg*"))
                foreach (var hit in Directory.EnumerateFiles(d, exe, SearchOption.AllDirectories)) return hit;
        }
        catch { }
        return null;
    }

    public async Task DetectEncodersAsync()
    {
        var o = (await RunAsync(FfmpegPath!, new[] { "-hide_banner", "-encoders" }, null, default)).stdout;
        Encoders = o.Split('\n').Select(l => l.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length > 1).Select(p => p[1]).ToHashSet();
    }

    private readonly Dictionary<string, Task<MediaInfo>> _early = new(StringComparer.OrdinalIgnoreCase);

    // Starts reading a file before the window is there to ask for it.
    public void ProbeEarly(string path) { lock (_early) _early[path] = ProbeNowAsync(path); }

    public Task<MediaInfo> ProbeAsync(string path)
    {
        lock (_early) return _early.Remove(path, out var started) ? started : ProbeNowAsync(path);
    }

    private async Task<MediaInfo> ProbeNowAsync(string path)
    {
        Task<(int, string, string)> RawStart() =>
            RunAsync(FfprobePath!, new[] { "-v", "error", "-ignore_editlist", "1", "-select_streams", "v:0", "-show_entries", "stream=start_time", "-of", "csv=p=0", path }, null, default);
        var rawStart = Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".mov" or ".m4v" ? RawStart() : null;
        var (code, o, e) = await RunAsync(FfprobePath!, new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", path }, null, default);
        if (code != 0) throw new InvalidOperationException(e);
        using var doc = JsonDocument.Parse(o);
        string? vc = null, ac = null; int w = 0, h = 0, rotation = 0; double fps = 25;
        string pix = "", field = "", colors = "";
        double videoStart = 0, nominal = 0;
        string timeBase = "", audio = "";
        foreach (var s in doc.RootElement.GetProperty("streams").EnumerateArray())
        {
            var type = s.GetProperty("codec_type").GetString();
            if (type == "video" && vc == null && !(s.TryGetProperty("disposition", out var d) && d.TryGetProperty("attached_pic", out var ap) && ap.GetInt32() == 1))
            {
                vc = s.GetProperty("codec_name").GetString();
                w = s.TryGetProperty("width", out var ww) ? ww.GetInt32() : 0;
                h = s.TryGetProperty("height", out var hh) ? hh.GetInt32() : 0;
                var r = s.TryGetProperty("avg_frame_rate", out var a) ? a.GetString() : null;
                if (string.IsNullOrEmpty(r) || r.StartsWith("0/")) r = s.TryGetProperty("r_frame_rate", out var rr) ? rr.GetString() : null;
                fps = ParseRate(r) ?? 25;
                nominal = ParseRate(s.TryGetProperty("r_frame_rate", out var made) ? made.GetString() : null) ?? fps;
                timeBase = s.TryGetProperty("time_base", out var tb) ? tb.GetString() ?? "" : "";
                if (s.TryGetProperty("start_time", out var vs)) _ = double.TryParse(vs.GetString(), CultureInfo.InvariantCulture, out videoStart);
                pix = s.TryGetProperty("pix_fmt", out var pf) ? pf.GetString() ?? "" : "";
                colors = s.TryGetProperty("color_space", out var cs) ? cs.GetString() ?? "" : "";
                field = s.TryGetProperty("field_order", out var fo) ? fo.GetString() ?? "" : "";
                if (s.TryGetProperty("side_data_list", out var sides))
                    foreach (var side in sides.EnumerateArray())
                        if (side.TryGetProperty("rotation", out var rot)) rotation = (int)Math.Round(rot.GetDouble());
                if (Math.Abs(rotation) % 180 == 90) (w, h) = (h, w);
            }
            else if (type == "audio" && ac == null)
            {
                ac = s.GetProperty("codec_name").GetString();
                audio = $"{(s.TryGetProperty("sample_rate", out var sr) ? sr.GetString() : "")} {(s.TryGetProperty("channels", out var ch) ? ch.GetInt32() : 0)}";
            }
        }
        var fmt = doc.RootElement.GetProperty("format");
        double offset = 0;
        if (vc != null && fmt.TryGetProperty("format_name", out var fn) && fn.GetString()!.Contains("mp4"))
        {
            var (_, raw, _) = await (rawStart ?? RawStart());
            if (double.TryParse(raw.Trim().TrimEnd(','), CultureInfo.InvariantCulture, out var first)) offset = Math.Max(0, first - videoStart);
        }
        return new MediaInfo
        {
            Path = path, Fps = fps, VideoCodec = vc, AudioCodec = ac, Width = w, Height = h,
            Duration = double.Parse(fmt.GetProperty("duration").GetString() ?? "0", CultureInfo.InvariantCulture),
            StartTime = fmt.TryGetProperty("start_time", out var st) && double.TryParse(st.GetString(), CultureInfo.InvariantCulture, out var start) ? start : 0,
            PlayerOffset = offset, PixelFormat = pix, ColorSpace = colors, Rotation = rotation, Interlaced = field is "tt" or "bb" or "tb" or "bt",
            NominalFps = nominal, TimeBase = timeBase, AudioFormat = audio,
            Container = Path.GetExtension(path).TrimStart('.').ToLowerInvariant(),
        };
    }

    private static double? ParseRate(string? r)
    {
        var p = (r ?? "").Split('/');
        if (p.Length == 2 && double.TryParse(p[0], CultureInfo.InvariantCulture, out var n) && double.TryParse(p[1], CultureInfo.InvariantCulture, out var d) && d > 0) return n / d;
        return double.TryParse(r, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;
    }

    public async Task<double[]> KeyframesAsync(MediaInfo info, CancellationToken ct)
    {
        var list = new List<double>();
        await RunAsync(FfprobePath!, new[] { "-v", "error", "-select_streams", "v:0", "-show_entries", "packet=pts_time,flags", "-of", "csv=p=0", info.Path }, line =>
        {
            var p = line.Split(',');
            if (p.Length >= 2 && p[1].StartsWith('K') && double.TryParse(p[0], CultureInfo.InvariantCulture, out var t)) list.Add(Math.Max(0, t - info.StartTime));
        }, ct);
        list.Sort();
        return list.ToArray();
    }

    private static readonly HashSet<Process> Running = [];

    private sealed class Tracked(Process p) : IDisposable { public void Dispose() { lock (Running) Running.Remove(p); } }

    private static Tracked Track(Process p) { lock (Running) Running.Add(p); return new Tracked(p); }

    // FFmpeg would carry on by itself after the app is gone.
    public static void StopAll()
    {
        lock (Running) foreach (var p in Running) try { p.Kill(true); } catch { }
    }

    private static string Unique(string path)
    {
        if (!File.Exists(path)) return path;
        var d = Path.GetDirectoryName(path)!; var n = Path.GetFileNameWithoutExtension(path); var e = Path.GetExtension(path);
        for (int i = 1; ; i++) { var p = Path.Combine(d, $"{n} ({i}){e}"); if (!File.Exists(p)) return p; }
    }

    private static string Tail(string s) => s.Length > 1200 ? s[^1200..] : s;

    private static async Task<(int code, string stdout, string stderr)> RunAsync(string exe, string[] args, Action<string>? onLine, CancellationToken ct, ProcessPriorityClass priority = ProcessPriorityClass.Normal)
    {
        ct.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        using var tracked = Track(p);
        if (priority != ProcessPriorityClass.Normal) try { p.PriorityClass = priority; } catch { }
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        var err = new StringBuilder();
        var errTask = Task.Run(async () => { string? l; while ((l = await p.StandardError.ReadLineAsync()) != null) lock (err) err.AppendLine(l); });
        var sb = new StringBuilder();
        string? line;
        while ((line = await p.StandardOutput.ReadLineAsync()) != null) { if (onLine != null) onLine(line); else sb.AppendLine(line); }
        await p.WaitForExitAsync();
        await errTask;
        ct.ThrowIfCancellationRequested();
        return (p.ExitCode, sb.ToString(), err.ToString());
    }
}
