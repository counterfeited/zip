namespace zip.Models;

// The cuts and effects of a video, and the changes that can be made to them.
public sealed class Edit
{
    public const double Shortest = 0.05;

    // Always in time order, and never overlapping.
    public readonly List<CutSegment> Segments = [];
    public readonly List<Effect> Effects = [];

    public Edit() { }
    public Edit(IEnumerable<CutSegment> segments, IEnumerable<Effect>? effects = null) { Segments.AddRange(segments); Effects.AddRange(effects ?? []); Sync(); }

    public double Length => Segments.Sum(s => s.Length / SpeedOf(s));
    public double End => Segments.Count > 0 ? Segments[^1].End : 0;

    public Effect? Of(CutSegment? s, FxKind kind, bool end = false) => s == null ? null : Effects.FirstOrDefault(e => e.Segment == s && e.Kind == kind && (kind != FxKind.Fade || e.Out == end));
    public double SpeedOf(CutSegment? s) => Of(s, FxKind.Speed) is { Active: true } e ? e.Speed : 1;
    public CutSegment? At(double t) => Segments.LastOrDefault(s => t >= s.Start - 0.0005 && t < s.End - 0.0005) ?? Segments.FirstOrDefault(s => Math.Abs(t - s.End) < 0.001);

    public CutSegment? Nearest(double t) =>
        At(t) ?? Segments.MinBy(s => Math.Min(Math.Abs(s.Start - t), Math.Abs(s.End - t)));

    // Where a moment ends up in the finished video, with the cuts taken out and speed counted.
    public double OutTime(double t)
    {
        double at = 0;
        foreach (var s in Segments)
        {
            if (t <= s.Start) break;
            at += (Math.Min(t, s.End) - s.Start) / SpeedOf(s);
        }
        return at;
    }

    // Puts segments in order, and effects that belong to a segment where that segment is now.
    public void Sync()
    {
        for (int i = 1; i < Segments.Count; i++)
            if (Segments[i].Start < Segments[i - 1].Start) { var order = Segments.OrderBy(s => s.Start).ToList(); Segments.Clear(); Segments.AddRange(order); break; }
        Effects.RemoveAll(e => e.Bound && (e.Segment == null || !Segments.Contains(e.Segment)));
        foreach (var e in Effects.Where(e => e.Bound))
        {
            var s = e.Segment!;
            (e.Start, e.End) = (s.Start, s.End);
            if (e.Kind != FxKind.Fade) continue;
            e.Length = Math.Min(e.Length, s.Length);
            if (e.Out) e.Start = s.End - e.Length; else e.End = s.Start + e.Length;
        }
    }

    // How far each edge of a segment can go before it meets its neighbors.
    public (double from, double to) Room(CutSegment s, double duration)
    {
        int i = Segments.IndexOf(s);
        return (i > 0 ? Segments[i - 1].End : 0, i >= 0 && i < Segments.Count - 1 ? Segments[i + 1].Start : duration);
    }

    // Nothing has been cut yet, so the one segment there is stands for the whole video.
    private bool Uncut(double duration) => Segments.Count == 1 && Segments[0].Start < 0.001 && Segments[0].End > duration - 0.001;

    public bool CanAdd(double t, double duration) => duration - t >= Shortest && (Uncut(duration)
        || !Segments.Any(s => t >= s.Start - 0.001 && t < s.End - 0.001) && Segments.All(s => s.Start <= t || s.Start - t >= Shortest));

    // A new segment in the gap at a time, or null if there's already one there.
    public CutSegment? Add(double t, double length, double duration)
    {
        if (!CanAdd(t, duration)) return null;
        if (Uncut(duration))
        {
            (Segments[0].Start, Segments[0].End) = (t, Math.Min(duration, t + length));
            Sync();
            return Segments[0];
        }
        double end = Segments.Where(s => s.Start > t).Select(s => s.Start).Append(duration).Min();
        var seg = new CutSegment(t, Math.Min(end, t + length));
        Segments.Add(seg);
        Sync();
        return seg;
    }

    // The segment whose start or end is moved to a time: the one there, or else the one across the gap.
    public CutSegment? ForEdge(double t, bool start) => start
        ? Segments.FirstOrDefault(s => t >= s.Start - 0.001 && t < s.End - Shortest) ?? Segments.FirstOrDefault(s => s.Start > t)
        : Segments.LastOrDefault(s => t > s.Start + Shortest && t <= s.End + 0.001) ?? Segments.LastOrDefault(s => s.End < t);

    // The second half, or null if there's no segment at that time to split.
    public CutSegment? Split(double t)
    {
        var seg = Segments.FirstOrDefault(s => t > s.Start + Shortest && t < s.End - Shortest);
        if (seg == null) return null;
        var right = new CutSegment(t, seg.End);
        seg.End = t;
        Segments.Insert(Segments.IndexOf(seg) + 1, right);
        foreach (var e in Effects.Where(e => e.Segment == seg).ToList())
            if (e.Whole) { var c = e.Clone(); c.Segment = right; Effects.Add(c); }
            else if (e.Out) e.Segment = right;
        Sync();
        Tidy();
        return right;
    }

    public void Remove(CutSegment s) { Segments.Remove(s); Sync(); Tidy(); }

    // An effect as it would be if it were dropped at a time.
    public Effect Make(FxKind kind, double t, double duration)
    {
        var e = Effect.New(kind);
        t = Math.Clamp(t, 0, duration);
        var s = Nearest(t);
        if (e.Bound)
        {
            e.Segment = s;
            if (s == null) return e;
            (e.Start, e.End) = (s.Start, s.End);
            if (kind != FxKind.Fade) return e;
            e.Out = t >= (s.Start + s.End) / 2;
            e.Length = Math.Min(1, s.Length / 2);
            if (e.Out) e.Start = s.End - e.Length; else e.End = s.Start + e.Length;
            return e;
        }
        bool inside = s != null && t >= s.Start && t < s.End - Shortest;
        e.Start = t;
        e.End = kind == FxKind.Music ? (t < End - 0.5 ? End : duration)
            : Math.Min(inside ? s!.End : duration, kind == FxKind.Volume ? duration : t + 3);
        if (e.End - e.Start < 0.5) e.Start = Math.Max(0, e.End - 0.5);
        return e;
    }

    // The one that's already where this would go. A segment has only one crop, turn, speed and fade on each side.
    public Effect? Twin(Effect e) => e.Bound ? Effects.FirstOrDefault(o => o != e && o.Kind == e.Kind && o.Segment == e.Segment && o.Out == e.Out) : null;

    public bool Blocked(Effect e, int lane) => Effects.Any(o => o != e && o.Lane == lane && o.Start < e.End - 0.001 && o.End > e.Start + 0.001);

    // Puts an effect in the first free lane from the one that's wanted.
    public void Settle(Effect e, int want)
    {
        int lane = Math.Max(0, want);
        while (Blocked(e, lane)) lane++;
        e.Lane = lane;
        Tidy();
    }

    // Moves effects that got in each other's way apart, and closes empty lanes.
    public void Tidy()
    {
        foreach (var e in Effects.OrderBy(e => e.Lane).ThenBy(e => e.Start).ToList())
            while (Effects.Any(o => o != e && o.Lane == e.Lane && o.Start < e.End - 0.001 && o.End > e.Start + 0.001 && Before(o, e))) e.Lane++;
        var used = Effects.Select(e => e.Lane).Distinct().Order().ToList();
        foreach (var e in Effects) e.Lane = used.IndexOf(e.Lane);
    }

    private bool Before(Effect a, Effect b) => a.Start != b.Start ? a.Start < b.Start : Effects.IndexOf(a) < Effects.IndexOf(b);

    // The parts of an effect that won't be in the finished video. Music isn't cut, it plays on.
    public List<(double start, double end)> Gaps(Effect e)
    {
        var gaps = new List<(double, double)>();
        if (e.Kind == FxKind.Music) return gaps;
        double t = e.Start;
        foreach (var s in Segments)
        {
            if (s.End <= t) continue;
            if (s.Start >= e.End) break;
            if (s.Start > t + 0.001) gaps.Add((t, s.Start));
            t = s.End;
        }
        if (t < e.End - 0.001) gaps.Add((t, e.End));
        return gaps;
    }

    public bool Lost(Effect e) => !Segments.Any(s => e.Touches(s.Start, s.End));

    // Follows videos of a project that were moved or taken out. Each entry is where a video was, how long it is, and where it is now.
    public void Rearrange(IReadOnlyList<(double was, double length, double? now)> parts, double total)
    {
        double before = parts.Sum(p => p.length);
        List<(double start, double end, double by)> Pieces(double start, double end)
        {
            var list = new List<(double start, double end, double by)>();
            foreach (var (was, length, now) in parts.OrderBy(p => p.was))
            {
                double a = Math.Max(start, was), b = Math.Min(end, was + length);
                if (now is not { } to || b - a < 0.001) continue;
                double by = to - was;
                if (list.Count > 0 && Math.Abs(list[^1].end - a) < 0.001 && Math.Abs(list[^1].by - by) < 0.001) list[^1] = (list[^1].start, b, by);
                else list.Add((a, b, by));
            }
            return list;
        }

        var effects = new List<Effect>();
        var segments = new List<CutSegment>();
        foreach (var s in Segments)
        {
            var pieces = Pieces(s.Start, s.End);
            // The one that's on screen first gets to be the original.
            for (int i = 0; i < pieces.Count; i++)
            {
                var (a, b, by) = pieces[i];
                var seg = new CutSegment(a + by, b + by);
                segments.Add(seg);
                foreach (var e in Effects.Where(e => e.Segment == s))
                    if (e.Whole || (e.Out ? i == pieces.Count - 1 : i == 0)) { var c = e.Clone(); c.Segment = seg; effects.Add(c); }
            }
        }
        foreach (var e in Effects.Where(e => !e.Bound))
        {
            if (e.Kind == FxKind.Music)
            {
                var c = e.Clone();
                double start = parts.FirstOrDefault(p => p.now != null && e.Start >= p.was - 0.001 && e.Start < p.was + p.length) is { now: { } to } p ? e.Start - p.was + to : 0;
                (c.Start, c.End) = e.Covers(0, before) ? (0, total) : (start, Math.Min(total, start + e.End - e.Start));
                if (c.End - c.Start > Shortest) effects.Add(c);
                continue;
            }
            foreach (var (a, b, by) in Pieces(e.Start, e.End))
            {
                var c = e.Clone();
                c.Shift(by);
                (c.Start, c.End) = (a + by, b + by);
                effects.Add(c);
            }
        }
        if (segments.Count == 0) segments.Add(new CutSegment(0, total));
        Segments.Clear(); Segments.AddRange(segments);
        Effects.Clear(); Effects.AddRange(effects);
        Sync();
        Tidy();
    }
}
