using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using zip.Models;
using static zip.Models.Fmt;

namespace zip.Services;

public sealed partial class FfmpegService
{
    // One frame as raw BGRA pixels, or null if it can't be read. "rough" takes the nearest keyframe, which is much faster.
    public async Task<byte[]?> ThumbnailAsync(MediaInfo info, double time, int width, int height, bool rough)
    {
        string[] seek = rough ? ["-noaccurate_seek", "-skip_frame", "nokey"] : [];
        using var data = new MemoryStream();
        await StreamAsync([.. seek, "-threads", "2", "-ss", Inv(time), "-i", info.Path, "-map", "0:v:0", "-frames:v", "1",
            "-vf", $"scale={width}:{height}:flags=fast_bilinear", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1"], (buffer, n) => data.Write(buffer, 0, n), default);
        return data.Length == width * height * 4 ? data.ToArray() : null;
    }

    // Fills the cache with the loudest sample of every 10 ms, calling "changed" as it goes.
    public async Task LoadPeaksAsync(MediaInfo info, MediaCache cache, Action changed, CancellationToken ct)
    {
        const int Rate = 8000, Window = Rate / MediaCache.PeaksPerSecond;
        cache.PeaksStarted = true;
        var peaks = new float[(int)(info.Duration * MediaCache.PeaksPerSecond) + 1];
        cache.Peaks = peaks; cache.PeakCount = 0;
        int at = 0, max = 0, odd = -1;
        var last = Stopwatch.StartNew();
        try
        {
            await StreamAsync(["-i", info.Path, "-map", "0:a:0", "-ac", "1", "-ar", Rate.ToString(), "-f", "s16le", "pipe:1"], (buffer, n) =>
            {
                int i = 0;
                void Sample(short v)
                {
                    max = Math.Max(max, Math.Abs((int)v));
                    if (++at % Window != 0) return;
                    int k = at / Window - 1;
                    if (k < peaks.Length) { peaks[k] = max / 32768f; cache.PeakCount = k + 1; }
                    max = 0;
                }
                if (odd >= 0 && n > 0) { Sample((short)(odd | buffer[0] << 8)); i = 1; odd = -1; }
                foreach (var v in MemoryMarshal.Cast<byte, short>(buffer.AsSpan(i, (n - i) & ~1))) Sample(v);
                if (((n - i) & 1) == 1) odd = buffer[n - 1];
                if (last.ElapsedMilliseconds > 300) { last.Restart(); changed(); }
            }, ct);
        }
        catch (OperationCanceledException) { cache.PeaksStarted = false; }
        changed();
    }

    // Decides how many small pictures of the video to keep. Decoding every frame of a long one takes too long, so there it's just the keyframes.
    public static void PlanFrames(MediaInfo info, MediaCache cache)
    {
        const int MaxFrames = 600;
        const double MaxPixels = 1920.0 * 1080 * 60 * 180;
        cache.FramesStarted = true; cache.FramesDone = false;
        lock (cache.Frames) cache.Frames.Clear();
        cache.FramesExact = info.Width * (double)info.Height * info.Fps * info.Duration <= MaxPixels;
        cache.FrameRate = Math.Min(Math.Min(15, info.Fps), MaxFrames / info.Duration);
    }

    private static string FramesFilter(MediaInfo info, MediaCache cache)
    {
        int height = Math.Min(480, info.Height / 2 * 2);
        // Files that don't say which colors they use are read the way the player reads them.
        var matrix = info.ColorSpace is "bt709" or "smpte170m" or "bt470bg" or "bt2020nc" ? "auto" : info.Height >= 720 ? "bt709" : "bt601";
        return $"fps={Inv(cache.FrameRate)}:start_time=0,scale=trunc({height}*dar/2)*2:{height}:flags=fast_bilinear:in_color_matrix={matrix}:out_color_matrix=bt601:out_range=pc";
    }

    private static readonly string[] FramesOutput = ["-pix_fmt", "yuvj420p", "-c:v", "mjpeg", "-q:v", "5", "-f", "image2pipe", "pipe:1"];

    // Splits FFmpeg's stream of JPEGs into the cache.
    private static Action<byte[], int> FramesReader(MediaCache cache, Action? added = null)
    {
        var jpeg = new MemoryStream();
        byte last = 0;
        return (buffer, n) =>
        {
            int from = 0;
            for (int i = 0; i < n; i++)
            {
                // FF D9 ends a picture and can't appear inside one.
                bool end = last == 0xFF && buffer[i] == 0xD9;
                last = buffer[i];
                if (!end) continue;
                jpeg.Write(buffer, from, i + 1 - from);
                from = i + 1;
                lock (cache.Frames) cache.Frames.Add(jpeg.ToArray());
                jpeg.SetLength(0);
                added?.Invoke();
            }
            jpeg.Write(buffer, from, n - from);
        };
    }

    public async Task LoadFramesAsync(MediaInfo info, MediaCache cache, CancellationToken ct)
    {
        if (!info.HasVideo || info.Duration <= 0) return;
        PlanFrames(info, cache);
        string[] skip = cache.FramesExact ? [] : ["-skip_frame", "nokey"];
        try
        {
            await StreamAsync([.. skip, "-threads", Math.Clamp(Environment.ProcessorCount / 2, 2, 8).ToString(), "-i", info.Path, "-map", "0:v:0", "-vf", FramesFilter(info, cache), .. FramesOutput],
                FramesReader(cache), ct, ProcessPriorityClass.BelowNormal);
        }
        catch (OperationCanceledException) { cache.FramesStarted = false; }
        finally { cache.FramesDone = true; }
    }

    private static string CopyFolder => Path.Combine(Path.GetTempPath(), "zip", "preview");

    // Copies are kept so a video opens right away the next time. This removes unfinished ones, and the least recently used once there's more than 2 GB.
    public static void TrimCopies(bool unfinished = true)
    {
        try
        {
            long total = 0;
            foreach (var f in new DirectoryInfo(CopyFolder).GetFiles().OrderByDescending(f => f.LastWriteTimeUtc))
                if (unfinished && f.Name.StartsWith("new-") || (total += f.Length) > 2L << 30) try { f.Delete(); } catch { }
        }
        catch { }
    }

    private static string CopyPath(string path)
    {
        var f = new FileInfo(path);
        var id = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{f.FullName.ToLowerInvariant()}|{f.Length}|{f.LastWriteTimeUtc.Ticks}"));
        return Path.Combine(CopyFolder, Convert.ToHexString(id)[..32] + ".mp4");
    }

    // Makes an H.264 copy for the player with every frame at its original time. Keyframes are close together, so it's quick to move around in.
    // With a cache, the small pictures come out of the same run, because decoding is what takes the time.
    public async Task<MediaInfo> MakePlayableAsync(MediaInfo info, Action<double> progress, CancellationToken ct, MediaCache? cache = null)
    {
        Directory.CreateDirectory(CopyFolder);
        var done = CopyPath(info.Path);
        if (File.Exists(done))
            try
            {
                var ready = await ProbeAsync(done);
                try { File.SetLastWriteTimeUtc(done, DateTime.UtcNow); } catch { }
                if (cache != null) _ = LoadFramesAsync(ready, cache, ct);
                return ready;
            }
            catch { try { File.Delete(done); } catch { } }

        var path = Path.Combine(CopyFolder, "new-" + Guid.NewGuid().ToString("N") + ".mp4");
        string? hardware = new[] { "h264_nvenc", "h264_qsv", "h264_amf" }.FirstOrDefault(Encoders.Contains), error = null;
        try
        {
            foreach (bool gpu in hardware != null ? new[] { true, false } : [false])
            {
                string[] encoder = !gpu ? ["-c:v", "libx264", "-preset", "ultrafast", "-crf", "23"]
                    : hardware == "h264_nvenc" ? ["-c:v", hardware, "-preset", "p1", "-rc", "vbr", "-cq", "28", "-b:v", "0"] : ["-c:v", hardware!, "-b:v", "20M"];
                int height = Math.Min(gpu ? 1080 : 720, info.Height / 2 * 2);
                string[] input = [.. gpu ? new[] { "-hwaccel", "auto" } : [], "-y", "-i", info.Path],
                    output = ["-map", "0:a:0?", "-fps_mode", "passthrough", .. encoder, "-g", "30", "-bf", "0", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "160k", "-movflags", "+faststart", path];
                int code;
                if (cache != null)
                {
                    PlanFrames(info, cache);
                    double count = Math.Max(1, info.Duration * cache.FrameRate);
                    code = await StreamAsync([.. input, "-filter_complex", $"[0:v:0]split[a][b];[a]scale=-2:{height}[v];[b]{FramesFilter(info, cache)}[s]", "-map", "[v]", .. output, "-map", "[s]", .. FramesOutput],
                        FramesReader(cache, () => progress(Math.Min(1, cache.Frames.Count / count))), ct);
                }
                else
                    (code, _, error) = await RunAsync(FfmpegPath!, ["-hide_banner", "-nostdin", "-progress", "pipe:1", "-nostats", .. input, "-map", "0:v:0", "-vf", $"scale=-2:{height}", .. output], line =>
                    {
                        if (line.StartsWith("out_time_us=") && double.TryParse(line[12..], CultureInfo.InvariantCulture, out var us) && info.Duration > 0)
                            progress(Math.Clamp(us / 1e6 / info.Duration, 0, 1));
                    }, ct);
                if (code != 0) continue;
                try { File.Move(path, done, true); } catch { done = path; }
                TrimCopies(false);
                return await ProbeAsync(done);
            }
            throw new InvalidOperationException(error);
        }
        catch
        {
            if (cache != null && ct.IsCancellationRequested) cache.FramesStarted = false;
            try { File.Delete(path); } catch { }
            throw;
        }
        finally { if (cache != null) cache.FramesDone = true; }
    }

    // Only what nobody is waiting for should give way to other programs. With a game running, that can make it many times slower.
    private async Task<int> StreamAsync(string[] args, Action<byte[], int> onData, CancellationToken ct, ProcessPriorityClass priority = ProcessPriorityClass.Normal)
    {
        var psi = new ProcessStartInfo(FfmpegPath!) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-v", "quiet", "-nostdin" }.Concat(args)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        using var tracked = Track(p);
        if (priority != ProcessPriorityClass.Normal) try { p.PriorityClass = priority; } catch { }
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        var buffer = new byte[1 << 16];
        int n;
        while ((n = await p.StandardOutput.BaseStream.ReadAsync(buffer).ConfigureAwait(false)) > 0) onData(buffer, n);
        await p.WaitForExitAsync().ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return p.ExitCode;
    }
}
