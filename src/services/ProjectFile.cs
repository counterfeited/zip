using System.Text.Json;
using System.Text.Json.Serialization;
using zip.Models;

namespace zip.Services;

public sealed class SegmentState
{
    public double Start, End;
    // Only in projects from version 1.
    public Extras? Fx;
}

public sealed class ProjectState
{
    public int Version = ProjectFile.Version;
    public List<string> Files = [];
    public List<string>? Relative;
    public List<SegmentState> Segments = [];
    public List<Effect> Effects = [];
}

public sealed class SessionTab
{
    public string? ProjectPath, State, SavedState;
    public int Selected;
    // Old: from a session before the last one, that was never brought back.
    public bool Edited, Old;
    public double Position;
}

public static class ProjectFile
{
    public const string Extension = ".zipproj";
    public const int Version = 2;

    private static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields = true, IgnoreReadOnlyProperties = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    private static readonly JsonSerializerOptions Pretty = new(Options) { WriteIndented = true };

    private static string SessionPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "zip", "session.json");

    public static bool Is(string path) => Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase);

    // The text form of a clip's edits. Two clips with the same edits give the same text, so undo can compare them.
    public static string Capture(IEnumerable<string> files, Edit edit) => JsonSerializer.Serialize(new ProjectState
    {
        Files = files.ToList(),
        Segments = edit.Segments.Select(s => new SegmentState { Start = s.Start, End = s.End }).ToList(),
        Effects = edit.Effects.Select(e => { var c = e.Clone(); c.Seg = e.Segment == null ? null : edit.Segments.IndexOf(e.Segment); return c; }).ToList(),
    }, Options);

    public static ProjectState Parse(string json)
    {
        var state = JsonSerializer.Deserialize<ProjectState>(json, Options);
        if (state == null || state.Files.Count == 0) throw new InvalidDataException("not a zip project");
        if (state.Version > Version) throw new InvalidDataException("made with a newer zip");
        if (state.Version < 2) Upgrade(state);
        return state;
    }

    // Turns the effects that used to be kept in each segment into timeline items.
    private static void Upgrade(ProjectState state)
    {
        var edit = new Edit();
        var made = new List<Effect>();
        double taken = 0;
        foreach (var s in state.Segments.OrderBy(s => s.Start))
        {
            // Segments could overlap back then.
            var seg = new CutSegment(Math.Max(taken, s.Start), s.End);
            if (seg.Length < Edit.Shortest) continue;
            taken = seg.End;
            edit.Segments.Add(seg);
            if (s.Fx != null) made.AddRange(s.Fx.ToEffects(seg));
            s.Fx = null;
        }
        // The same song in segments that follow each other is one song.
        foreach (var e in made)
            if (e.Kind == FxKind.Music && edit.Effects.FirstOrDefault(o => o.Kind == e.Kind && o.Track == e.Track && o.Volume == e.Volume && o.Replace == e.Replace
                && !edit.Segments.Any(s => s.Start >= o.End - 0.001 && s.End <= e.Start + 0.001)) is { } same) (same.Start, same.End) = (Math.Min(same.Start, e.Start), Math.Max(same.End, e.End));
            else edit.Effects.Add(e);
        edit.Sync();
        edit.Tidy();
        state.Segments = edit.Segments.Select(s => new SegmentState { Start = s.Start, End = s.End }).ToList();
        foreach (var e in edit.Effects) e.Seg = e.Segment == null ? null : edit.Segments.IndexOf(e.Segment);
        state.Effects = edit.Effects;
        state.Version = Version;
    }

    public static Edit EditOf(ProjectState state)
    {
        var edit = new Edit(state.Segments.Select(s => new CutSegment(s.Start, s.End)));
        foreach (var e in state.Effects)
        {
            var c = e.Clone();
            c.Segment = c.Seg is { } i ? edit.Segments.ElementAtOrDefault(i) : null;
            if (c.Kind is FxKind.Blur or FxKind.Pixelate or FxKind.Crop) c.Area ??= Effect.New(c.Kind).Area;
            edit.Effects.Add(c);
        }
        edit.Sync();
        return edit;
    }

    public static void Save(string path, string json)
    {
        var state = Parse(json);
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        state.Relative = state.Files.Concat(Tracks(state).Select(e => e.Track!)).Select(f => Path.GetRelativePath(folder, f)).ToList();
        WriteSafely(path, JsonSerializer.Serialize(state, Pretty));
    }

    private static IEnumerable<Effect> Tracks(ProjectState state) => state.Effects.Where(e => !string.IsNullOrEmpty(e.Track));

    // Finds each video and song at its saved path, or at the same place relative to the project file.
    public static ProjectState Load(string path)
    {
        ProjectState state;
        try { state = Parse(File.ReadAllText(path)); }
        catch (JsonException) { throw new InvalidDataException("not a zip project, or damaged"); }
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        string Find(string file, int i) => File.Exists(file) ? file : new[] { state.Relative?.ElementAtOrDefault(i), Path.GetFileName(file) }
            .Where(r => r != null).Select(r => Path.GetFullPath(Path.Combine(folder, r!))).FirstOrDefault(File.Exists) ?? file;
        for (int i = 0; i < state.Files.Count; i++) state.Files[i] = Find(state.Files[i], i);
        int n = state.Files.Count;
        foreach (var e in Tracks(state)) e.Track = Find(e.Track!, n++);
        state.Relative = null;
        return state;
    }

    public static string Text(ProjectState state) => JsonSerializer.Serialize(state, Options);

    public static List<SessionTab> LoadSession()
    {
        try { if (File.Exists(SessionPath)) return JsonSerializer.Deserialize<List<SessionTab>>(File.ReadAllText(SessionPath), Options) ?? []; }
        catch { }
        return [];
    }

    public static void SaveSession(List<SessionTab> tabs)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SessionPath)!);
            WriteSafely(SessionPath, JsonSerializer.Serialize(tabs, Options));
        }
        catch { }
    }

    private static void WriteSafely(string path, string text)
    {
        File.WriteAllText(path + ".tmp", text);
        File.Move(path + ".tmp", path, true);
    }
}
