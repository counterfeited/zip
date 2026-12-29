using zip.Controls;
using zip.Models;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace zip;

// Shortcuts, and changing them.
public sealed partial class MainWindow
{
    private Shortcuts _keys = null!;
    // The action that's waiting for its new key.
    private string? _catching;

    private Action Action(string id) => id switch
    {
        "play" => TogglePlay, "stop" => () => { if (IsPlaying) TogglePlay(); }, "faster" => Faster, "back" => () => Jump(Pos - 5), "forward" => () => Jump(Pos + 5),
        "prevframe" => () => Step(-1), "nextframe" => () => Step(1), "prev5" => () => Step(-5), "next5" => () => Step(5),
        "prevcut" => () => JumpCut(-1), "nextcut" => () => JumpCut(1), "prevkey" => () => JumpKey(-1), "nextkey" => () => JumpKey(1),
        "first" => () => Jump(0), "last" => () => Jump(_info?.Duration ?? 0),
        "start" => () => SetEdge(true), "end" => () => SetEdge(false), "split" => Split, "new" => AddSegment, "remove" => DeleteSelected,
        "playsegment" => () => PlaySegment(CurrentSeg), "undo" => () => StepHistory(true), "redo" => () => StepHistory(false),
        "zoomin" => () => ZoomBy(1), "zoomout" => () => ZoomBy(-1), "fit" => () => ZoomSlider.Value = 0,
        "snapshot" => () => _ = SnapshotAsync(), "mute" => ToggleMute, "full" => ToggleFull,
        "open" => () => Open_Click(this, new RoutedEventArgs()), "save" => () => _ = SaveProjectAsync(false), "saveas" => () => _ = SaveProjectAsync(true),
        "export" => () => ExportButton_Click(this, new RoutedEventArgs()), "settings" => () => TogglePop("settings"),
        "prevfile" => () => Navigate(_prevFile), "nextfile" => () => Navigate(_nextFile), "nexttab" => () => NextTab(1), "prevtab" => () => NextTab(-1),
        "close" => () => { if (_clip != null) CloseTab(_clip, true); },
        _ => throw new ArgumentOutOfRangeException(nameof(id)),
    };

    private readonly Dictionary<string, (Shortcut shortcut, Action act)> _byKey = [];

    // What's worth doing again and again while the key is held.
    private static bool Repeats(string id) => id is "back" or "forward" or "prevframe" or "nextframe" or "prev5" or "next5" or "prevcut" or "nextcut"
        or "prevkey" or "nextkey" or "undo" or "redo" or "zoomin" or "zoomout";

    private void InitKeys()
    {
        _keys = new Shortcuts(_settings.Keys);
        Root.PreviewKeyDown += Root_PreviewKeyDown;
        ReadKeys();
    }

    private void ReadKeys()
    {
        _byKey.Clear();
        foreach (var s in Shortcuts.All) foreach (var key in _keys.Of(s.Id)) _byKey[key] = (s, Action(s.Id));
    }

    // Accelerators leave out some keys, like \ and `, so this looks at all of them itself.
    private void Root_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        static bool Down(VirtualKey key) => (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;
        var focused = FocusManager.GetFocusedElement(Root.XamlRoot);
        // An open list closes itself.
        if (e.Key == VirtualKey.Escape && focused is ComboBoxItem or ComboBox { IsDropDownOpen: true }) return;
        if (e.Key == VirtualKey.Escape) { e.Handled = true; if (_catching != null) Catch(null); else Escape(); return; }
        bool held = Down(VirtualKey.Control) || Down(VirtualKey.Menu);
        var key = Shortcuts.Text((int)e.Key, Down(VirtualKey.Control), Down(VirtualKey.Shift), Down(VirtualKey.Menu));
        if (_catching != null) { e.Handled = true; if (key != null) SetKey(_catching, key); return; }
        if (key == null || !_byKey.TryGetValue(key, out var found)) return;
        var (shortcut, act) = found;
        // These keys already do something in what has the focus.
        if (focused is TextBox or ComboBox or ComboBoxItem ? !(shortcut.Always && held)
            : !held && (e.Key == VirtualKey.Space && focused is ButtonBase || e.Key is >= VirtualKey.PageUp and <= VirtualKey.Down && focused is Slider)) return;
        e.Handled = true;
        if (!e.KeyStatus.WasKeyDown || Repeats(shortcut.Id)) act();
    }

    // What a button does, with the key for it.
    private string Tip(string text, string id) => _keys.Of(id).FirstOrDefault() is { } key ? $"{text} ({key})" : text;
    private string Tip(string id) => Tip(Shortcuts.All.First(s => s.Id == id).Name, id);

    private void ShowTips()
    {
        foreach (var (button, id) in new[]
        {
            (SettingsButton, "settings"), (ExportButton, "export"), (PrevEdge, "prevfile"), (NextEdge, "nextfile"), (UndoButton, "undo"), (RedoButton, "redo"),
            (StartButton, "start"), (EndButton, "end"), (NewButton, "new"), (SplitButton, "split"), (PrevKeyButton, "prevkey"), (PrevFrameButton, "prevframe"),
            (NextFrameButton, "nextframe"), (NextKeyButton, "nextkey"), (SnapshotButton, "snapshot"), (FitButton, "fit"),
        }) button.Tip = Tip(id);
        PlayButton.Tip = Tip(IsPlaying ? "pause" : "play", "play");
        MuteButton.Tip = Tip(_userMute ? "unmute" : "mute", "mute");
    }

    // Changing them

    private FrameworkElement KeysSection()
    {
        var back = Kit.Button("prev", "settings", () => TogglePop("settings"));
        back.Margin = new Thickness(-8, 0, 0, 0);
        var title = Kit.Label("shortcuts");
        var head = new Grid { Height = 38, ColumnSpacing = 6, ColumnDefinitions = { new() { Width = GridLength.Auto }, new(), new() { Width = GridLength.Auto } } };
        Grid.SetColumn(title, 1);
        head.Children.Add(back); head.Children.Add(title);
        if (_keys.Changed)
        {
            var reset = Kit.TextButton("reset", () => { _keys.Reset(); KeysChanged(); });
            Grid.SetColumn(reset, 2);
            head.Children.Add(reset);
        }
        return Kit.Section(head, Shortcuts.All.Select(s =>
        {
            var keys = _keys.Of(s.Id);
            var b = Kit.TextButton(_catching == s.Id ? "press a key" : keys.Length > 0 ? string.Join(", ", keys) : "none", () => Catch(_catching == s.Id ? null : s.Id));
            b.Active = _catching == s.Id;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, s.Name);
            return (FrameworkElement)Kit.Row(Kit.Label(s.Name), b);
        }), 0, false);
    }

    private void Catch(string? id)
    {
        _catching = id;
        ShowPop();
        Defocus();
    }

    private void SetKey(string id, string key)
    {
        if (_keys.Set(id, key) is { } other) Toast($"{key} was \"{other.Name}\"");
        KeysChanged();
    }

    private void KeysChanged()
    {
        _settings.Save();
        ReadKeys();
        Catch(null);
        ShowTips();
        ShowTabs();
        ShowPanel();
    }
}
