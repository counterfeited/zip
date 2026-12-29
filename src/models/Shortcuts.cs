namespace zip.Models;

// Always: also works while something is being typed, as long as it's pressed with ctrl or alt.
public sealed record Shortcut(string Id, string Name, bool Always, string[] Keys);

// What can be done with the keyboard, and with which keys. The defaults are the ones of Premiere Pro where it has them,
// followed by the ones other editors and players use.
public sealed class Shortcuts
{
    public static readonly IReadOnlyList<Shortcut> All =
    [
        new("play", "play / pause", false, ["space"]),
        new("stop", "pause", false, ["k"]),
        new("faster", "play faster", false, ["l"]),
        new("back", "back 5 seconds", false, ["j", "ctrl+shift+left"]),
        new("forward", "forward 5 seconds", false, ["ctrl+shift+right"]),
        new("prevframe", "previous frame", false, ["left"]),
        new("nextframe", "next frame", false, ["right"]),
        new("prev5", "back 5 frames", false, ["shift+left"]),
        new("next5", "forward 5 frames", false, ["shift+right"]),
        new("prevcut", "previous cut", false, ["up"]),
        new("nextcut", "next cut", false, ["down"]),
        new("prevkey", "previous keyframe", false, ["alt+left"]),
        new("nextkey", "next keyframe", false, ["alt+right"]),
        new("first", "go to start", false, ["home"]),
        new("last", "go to end", false, ["end"]),
        new("start", "set start", false, ["i"]),
        new("end", "set end", false, ["o"]),
        new("split", "split", false, ["ctrl+k", "ctrl+b", "ctrl+\\", "s"]),
        new("new", "new segment", false, ["n"]),
        new("remove", "remove", false, ["delete", "backspace", "shift+delete"]),
        new("playsegment", "play segment", false, ["ctrl+shift+space", "p"]),
        new("undo", "undo", false, ["ctrl+z"]),
        new("redo", "redo", false, ["ctrl+shift+z", "ctrl+y"]),
        new("zoomin", "zoom in", false, ["=", "ctrl+=", "num +"]),
        new("zoomout", "zoom out", false, ["-", "ctrl+-", "num -"]),
        new("fit", "zoom to fit", false, ["\\", "shift+z"]),
        new("snapshot", "snapshot", false, ["ctrl+shift+e", "c"]),
        new("mute", "mute", false, ["m"]),
        new("full", "full screen", false, ["f11", "ctrl+`", "ctrl+f", "f"]),
        new("open", "open", true, ["ctrl+o", "ctrl+i"]),
        new("save", "save project", true, ["ctrl+s"]),
        new("saveas", "save project as", true, ["ctrl+shift+s"]),
        new("export", "export", true, ["ctrl+m", "ctrl+e"]),
        new("settings", "settings", true, ["ctrl+,"]),
        new("prevfile", "previous file", false, ["ctrl+left"]),
        new("nextfile", "next file", false, ["ctrl+right"]),
        new("nexttab", "next tab", true, ["ctrl+tab"]),
        new("prevtab", "previous tab", true, ["ctrl+shift+tab"]),
        new("close", "close tab", true, ["ctrl+w", "ctrl+f4"]),
    ];

    // Windows' numbers for the keys.
    private static readonly Dictionary<string, int> Codes = Names();

    private static Dictionary<string, int> Names()
    {
        var all = new Dictionary<string, int>
        {
            ["backspace"] = 8, ["tab"] = 9, ["enter"] = 13, ["space"] = 32, ["page up"] = 33, ["page down"] = 34, ["end"] = 35, ["home"] = 36,
            ["left"] = 37, ["up"] = 38, ["right"] = 39, ["down"] = 40, ["insert"] = 45, ["delete"] = 46,
            ["num *"] = 106, ["num +"] = 107, ["num -"] = 109, ["num ."] = 110, ["num /"] = 111,
            [";"] = 186, ["="] = 187, [","] = 188, ["-"] = 189, ["."] = 190, ["/"] = 191, ["`"] = 192, ["["] = 219, ["\\"] = 220, ["]"] = 221, ["'"] = 222,
        };
        for (char c = 'a'; c <= 'z'; c++) all[c.ToString()] = char.ToUpperInvariant(c);
        for (int i = 0; i <= 9; i++) { all[i.ToString()] = '0' + i; all[$"num {i}"] = 96 + i; }
        for (int i = 1; i <= 12; i++) all[$"f{i}"] = 111 + i;
        return all;
    }

    // Null for keys that can't be used: the ones that are only held, and the ones that move the focus or press what has it.
    public static string? Text(int code, bool ctrl, bool shift, bool alt)
    {
        if (Codes.FirstOrDefault(c => c.Value == code).Key is not { } name || !ctrl && !alt && name is ("tab" or "enter")) return null;
        return (ctrl ? "ctrl+" : "") + (shift ? "shift+" : "") + (alt ? "alt+" : "") + name;
    }

    public static (int code, bool ctrl, bool shift, bool alt)? Parse(string text)
    {
        bool Take(string what) { if (!text.StartsWith(what, StringComparison.Ordinal) || text.Length == what.Length) return false; text = text[what.Length..]; return true; }
        bool ctrl = Take("ctrl+"), shift = Take("shift+"), alt = Take("alt+");
        return Codes.TryGetValue(text, out int code) ? (code, ctrl, shift, alt) : null;
    }

    private readonly Dictionary<string, string[]> _mine;

    // Only what was changed is kept, so new defaults reach everyone who never touched them.
    public Shortcuts(Dictionary<string, string[]> changed) => _mine = changed;

    public string[] Of(string id) => _mine.TryGetValue(id, out var keys) ? keys : All.First(s => s.Id == id).Keys;

    // Gives an action one key. If something else had it, that's returned, and it loses the key.
    public Shortcut? Set(string id, string key)
    {
        var other = All.FirstOrDefault(s => s.Id != id && Of(s.Id).Contains(key));
        if (other != null) _mine[other.Id] = Of(other.Id).Where(k => k != key).ToArray();
        _mine[id] = [key];
        return other;
    }

    public bool Changed => _mine.Count > 0;
    public void Reset() => _mine.Clear();
}
