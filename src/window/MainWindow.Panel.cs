using zip.Controls;
using zip.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Storage.Pickers;
using Path = System.IO.Path;

namespace zip;

// The left panel: the segments and videos, the effects that can be added, and the settings of the one that's selected.
public sealed partial class MainWindow
{
    private string _tab = "effects";
    // Bring what the panel says up to date while something is dragged.
    private readonly List<Action> _updates = [];

    private void CutTab_Click(object s, RoutedEventArgs e) => ToggleTab("cut");
    private void EffectsTab_Click(object s, RoutedEventArgs e) => ToggleTab("effects");

    private void ToggleTab(string tab)
    {
        _tab = _tab == tab && Timeline.Picked == null ? "" : tab;
        Timeline.Picked = null;
        ShowPanel();
        ApplyLayout();
        ShowEdit();
    }

    // Long times leave out some digits, because there's only so much room.
    private string Range(double a, double b)
    {
        int digits = Math.Max(0, (b >= 3600 ? 0 : b >= 600 ? 1 : 2) - (_fit == Fit.Small ? 1 : 0));
        return $"{Fmt.Short(a, digits)} – {Fmt.Short(b, digits)}";
    }
    private static string Lasts(double s) => s < 60 ? FormattableString.Invariant($"{s:0.0} s") : Fmt.Short(s);

    private void ShowPanel()
    {
        if (!_ready) return;
        CutTab.Active = _tab == "cut"; EffectsTab.Active = _tab == "effects";
        Leave(SidePanel);
        SidePanel.Children.Clear();
        _updates.Clear();
        if (_clip is not { } clip || !Advanced || _tab == "") return;
        if (_tab == "cut") ShowCuts(clip);
        else if (Timeline.Picked is { } e) ShowEffect(e);
        else ShowTiles();
    }

    private void UpdateTimes() { foreach (var update in _updates) update(); }

    // Like Do, but the panel stays, because the focus may be on its way to something else in it.
    private void Change(Action change)
    {
        if (_clip == null || _loading) return;
        CommitEdit();
        change();
        ShowEdit();
        UpdateTimes();
        CommitEdit();
    }

    private double TimeWidth => _info?.Duration >= 3600 ? (_fit == Fit.Wide ? 78 : 66) : _info?.Duration >= 600 ? 64 : 58;

    private FrameworkElement TimeRange(string of, Func<double> start, Func<double> end, Action<double> setStart, Action<double> setEnd)
    {
        TimeBox Box(string name, Func<double> get, Action<double> set)
        {
            // There's less room for the long times of long videos.
            bool hours = _info?.Duration >= 3600;
            var box = new TimeBox { Width = TimeWidth, Shows = () => Fmt.Short(get(), hours && _fit != Fit.Wide ? 1 : 2), Sets = t => Change(() => set(SnapT(t))), Entered = Defocus };
            AutomationProperties.SetName(box, $"{of} {name}");
            box.Refresh();
            _updates.Add(box.Refresh);
            return box;
        }
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { Box("start", start, setStart), Kit.Label("–", true), Box("end", end, setEnd) } };
    }

    // Segments and videos

    private void ShowCuts(Clip clip)
    {
        var head = Kit.Head("segments", Lasts(Edit.Length));
        _updates.Add(() => ((TextBlock)head.Children[1]).Text = Lasts(Edit.Length));
        SidePanel.Children.Add(Kit.Section(head, Edit.Segments.Select(SegmentRow)));

        var rows = new List<FrameworkElement>();
        for (int i = 0; i < clip.Parts.Count; i++)
        {
            int at = i;
            var part = clip.Parts[i];
            var name = Kit.Label(Path.GetFileName(part.Path));
            ToolTipService.SetToolTip(name, part.Path);
            var right = new List<FrameworkElement> { Kit.Label(Fmt.Short(part.Duration), true) };
            if (clip.IsProject)
            {
                var up = Small("up", "move up", () => MovePart(clip, at, -1)); up.IsEnabled = i > 0;
                var down = Small("down", "move down", () => MovePart(clip, at, 1)); down.IsEnabled = i < clip.Parts.Count - 1;
                right.AddRange([up, down, Small("x", "remove", () => RemovePart(clip, part))]);
            }
            else right.Add(Small("trash", "delete video", () => _ = DeleteAsync(clip)));
            var row = Kit.Row(name, [.. right]);
            row.ColumnSpacing = 6;
            rows.Add(row);
        }
        var save = Kit.TextButton("save project", async () => await SaveProjectAsync(false));
        save.Tip = Tip("save");
        save.HorizontalAlignment = HorizontalAlignment.Left;
        rows.Add(save);
        SidePanel.Children.Add(Kit.Section(Kit.Head("project", clip.IsProject ? $"{clip.Parts.Count} videos, {Fmt.Short(clip.Total)}" : "1 video"), rows, line: false));
    }

    private static FlatButton Small(string icon, string tip, Action act)
    {
        var b = Kit.Button(icon, tip, act);
        (b.Width, b.IconSize) = (20, 12);
        return b;
    }

    private Grid SegmentRow(CutSegment seg)
    {
        bool on = seg == Timeline.Selected;
        var range = Kit.Label(Range(seg.Start, seg.End), !on);
        var length = Kit.Label(Lasts(seg.Length), !on);
        range.TextTrimming = TextTrimming.None;
        _updates.Add(() => { range.Text = Range(seg.Start, seg.End); length.Text = Lasts(seg.Length); });
        var play = Small("play", Tip("playsegment"), () => { SelectSegment(seg); PlaySegment(seg); });
        var remove = Small("x", Tip("remove"), () => RemoveSegment(seg));
        play.Opacity = remove.Opacity = on ? 1 : 0;
        remove.IsEnabled = Edit.Segments.Count > 1;
        var times = on ? TimeRange("segment", () => seg.Start, () => seg.End,
            t => seg.Start = Math.Clamp(t, Edit.Room(seg, _info!.Duration).from, seg.End - Edit.Shortest),
            t => seg.End = Math.Clamp(t, seg.Start + Edit.Shortest, Edit.Room(seg, _info!.Duration).to)) : range;
        if (on && SideWidth - 2 * Pad - 2 * TimeWidth < 115) length.Visibility = Visibility.Collapsed;
        var row = Kit.Row(times, length, play, remove);
        row.ColumnSpacing = 6;
        row.Height = 30;
        row.Margin = new Thickness(-12, 0, 0, 0);
        row.Padding = new Thickness(10, 0, 0, 0);
        row.BorderThickness = new Thickness(2, 0, 0, 0);
        row.BorderBrush = on ? Kit.Brush("Accent") : null;
        row.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        AutomationProperties.SetName(row, "segment " + range.Text);
        row.PointerEntered += (_, _) => { range.Foreground = length.Foreground = Kit.Brush("Fore"); play.Opacity = 1; remove.Opacity = remove.IsEnabled ? 1 : 0.35; };
        row.PointerExited += (_, _) => { if (!on) { range.Foreground = length.Foreground = Kit.Brush("Dim"); play.Opacity = remove.Opacity = 0; } };
        row.Tapped += (_, e) => { if (!Inside<FlatButton>(e.OriginalSource, row) && !Inside<TimeBox>(e.OriginalSource, row)) SelectSegment(seg); };
        return row;
    }

    private static bool Inside<T>(object source, DependencyObject until)
    {
        for (var at = source as DependencyObject; at != null && at != until; at = VisualTreeHelper.GetParent(at)) if (at is T) return true;
        return false;
    }

    // Effects to add

    private void ShowTiles()
    {
        var hint = Kit.Hint("click or drag to add");
        hint.Margin = new Thickness(0, 9, 0, 1);
        SidePanel.Children.Add(hint);
        foreach (var (name, kinds) in new[]
        {
            ("picture", new[] { FxKind.Text, FxKind.Blur, FxKind.Pixelate, FxKind.Look, FxKind.Crop, FxKind.Rotate }),
            ("timing", [FxKind.Speed, FxKind.Fade]), ("sound", [FxKind.Volume, FxKind.Music]),
        })
        {
            var title = Kit.Label(name);
            title.Margin = new Thickness(0, 14, 0, 8);
            SidePanel.Children.Add(title);
            var grid = new Grid { ColumnSpacing = 6, RowSpacing = 6, ColumnDefinitions = { new(), new() } };
            for (int i = 0; i < kinds.Length; i++)
            {
                if (i % 2 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var tile = Tile(kinds[i]);
                Grid.SetRow(tile, i / 2); Grid.SetColumn(tile, i % 2);
                grid.Children.Add(tile);
            }
            SidePanel.Children.Add(grid);
        }
    }

    private FlatButton? _tile;
    private FxKind _tileKind;
    private Point _tileStart;
    private bool _tileMoved;

    private FlatButton Tile(FxKind kind)
    {
        var tile = new FlatButton { Look = "tile", Icon = Kit.IconOf(kind), Label = Kit.IconOf(kind) };
        // Buttons keep these events to themselves otherwise. Letting go also ends the capture, so that only counts as giving up if nothing else came of it.
        tile.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (!e.GetCurrentPoint(tile).Properties.IsLeftButtonPressed) return;
            (_tile, _tileKind, _tileMoved, _tileStart) = (tile, kind, false, e.GetCurrentPoint(Root).Position);
        }), true);
        tile.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) => { if (_tile == tile) MoveTile(e.GetCurrentPoint(Root).Position); }), true);
        tile.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) => { if (_tile == tile) { MoveTile(e.GetCurrentPoint(Root).Position); EndTile(true); } }), true);
        tile.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => DispatcherQueue.TryEnqueue(() => { if (_tile == tile) EndTile(false); })), true);
        tile.Click += (_, _) => { if (!_tileMoved) AddEffect(Edit.Make(kind, Pos, _info?.Duration ?? 0), 0); _tileMoved = false; };
        return tile;
    }

    private Point _tileOnTimeline, _tileOnPicture;
    private bool _overTimeline, _overPicture;

    private void MoveTile(Point p)
    {
        if (!_tileMoved)
        {
            if (Math.Abs(p.X - _tileStart.X) + Math.Abs(p.Y - _tileStart.Y) < 5) return;
            _tileMoved = true;
            ChipItems.Children.Clear();
            ChipItems.Children.Add(Kit.Icon(Kit.IconOf(_tileKind), 14, Kit.Brush("OnAccent")));
            var name = Kit.Label(Kit.IconOf(_tileKind));
            (name.Foreground, name.FontFamily) = (Kit.Brush("OnAccent"), Kit.Font("PoppinsBold"));
            ChipItems.Children.Add(name);
            Chip.Visibility = Visibility.Visible;
            Timeline.DropHint = true;
        }
        _tileOnTimeline = Root.TransformToVisual(Timeline).TransformPoint(p);
        _tileOnPicture = Root.TransformToVisual(Layer).TransformPoint(p);
        _overTimeline = Timeline.Over(_tileOnTimeline);
        _overPicture = !_overTimeline && Layer.Visibility == Visibility.Visible && _tileOnPicture.X >= 0 && _tileOnPicture.Y >= 0 && _tileOnPicture.X <= Layer.Width && _tileOnPicture.Y <= Layer.Height;
        Timeline.Preview(_overTimeline ? _tileKind : null, _tileOnTimeline);
        DropFrame.Visibility = If(_overPicture);
        // The timeline shows the effect itself, so there's no need for both.
        Chip.Opacity = _overTimeline ? 0 : 1;
        Canvas.SetLeft(Chip, p.X + 10); Canvas.SetTop(Chip, p.Y + 8);
    }

    private void EndTile(bool drop)
    {
        var tile = _tile;
        _tile = null;
        Chip.Visibility = DropFrame.Visibility = Visibility.Collapsed;
        Timeline.DropHint = false;
        bool moved = _tileMoved;
        _tileMoved = false;
        if (!moved || _info == null) return;
        var made = drop && _overTimeline ? Timeline.Preview(_tileKind, _tileOnTimeline) : null;
        Timeline.Preview(null, default);
        if (!drop) { tile?.ReleasePointerCaptures(); return; }
        if (_overTimeline) { if (made != null) AddEffect(made, made.Lane); else Toast("add a segment first"); }
        else if (_overPicture)
        {
            var e = Edit.Make(_tileKind, Pos, _info.Duration);
            double x = _tileOnPicture.X / Layer.Width, y = _tileOnPicture.Y / Layer.Height;
            if (e.Kind == FxKind.Text)
            {
                // Text is placed inside what's left of a crop.
                var c = _live.FirstOrDefault(o => o.Kind == FxKind.Crop)?.Area ?? new Region { X = 0, Y = 0, W = 1, H = 1 };
                (e.X, e.Y) = (Math.Clamp((x - c.X) / c.W, 0, 1), Math.Clamp((y - c.Y) / c.H, 0, 1));
            }
            else if (e.Area is { } r && e.Kind != FxKind.Crop) (r.X, r.Y) = (Math.Clamp(x - r.W / 2, 0, 1 - r.W), Math.Clamp(y - r.H / 2, 0, 1 - r.H));
            AddEffect(e, 0);
        }
    }

    private void AddEffect(Effect e, int lane)
    {
        if (_info == null) return;
        // There can be only one of some, so this opens the one that's already there.
        if (Edit.Effects.Contains(e)) { PickEffect(e); return; }
        if (Edit.Twin(e) is { } twin) { PickEffect(twin); return; }
        Do(() =>
        {
            Edit.Effects.Add(e);
            Edit.Settle(e, lane);
            Timeline.Picked = e;
            _tab = "effects";
        });
        ApplyLayout();
        ShowIt(e);
        if (e.Kind == FxKind.Text && FindBox(SidePanel) is { } box) { box.Focus(FocusState.Programmatic); box.SelectAll(); }
    }

    private static TextBox? FindBox(DependencyObject o)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
            if (VisualTreeHelper.GetChild(o, i) is var c && (c as TextBox ?? FindBox(c)) is { } found) return found;
        return null;
    }

    // Goes to where an effect can be seen, unless that's where the playhead is already.
    private void ShowIt(Effect e) { if (Pos < e.Start - 0.0005 || Pos >= e.End - 0.0005) Jump(Math.Min(e.Start + Math.Min(0.05, (e.End - e.Start) / 2), _info?.Duration ?? 0)); }

    private void PickEffect(Effect? e, bool show = true)
    {
        if (e == Timeline.Picked && (e == null || _tab == "effects")) return;
        Timeline.Picked = e;
        if (e != null) _tab = "effects";
        ShowPanel();
        ApplyLayout();
        ShowPoints();
        if (e != null && show && !Timeline.Dragging) ShowIt(e);
        ShowPicture(Pos);
    }

    private void RemoveEffect(Effect e) => Do(() => { Edit.Effects.Remove(e); Timeline.Picked = null; });

    // The settings of one effect

    private void ShowEffect(Effect e)
    {
        var back = Kit.Button("prev", "all effects", () => PickEffect(null));
        back.Margin = new Thickness(-8, 0, 0, 0);
        var remove = Kit.TextButton("remove", () => RemoveEffect(e));
        remove.Tip = Tip("remove");
        var title = Kit.Label(Kit.IconOf(e.Kind));
        var head = new Grid { Height = 38, ColumnSpacing = 6, ColumnDefinitions = { new() { Width = GridLength.Auto }, new(), new() { Width = GridLength.Auto } } };
        Grid.SetColumn(title, 1); Grid.SetColumn(remove, 2);
        head.Children.Add(back); head.Children.Add(title); head.Children.Add(remove);

        var rows = Settings(e).ToList();
        if (!e.Bound)
            rows.Add(Kit.Row(Kit.Label("time"), TimeRange(Kit.IconOf(e.Kind), () => e.Start, () => e.End,
                t => { e.Start = Math.Clamp(t, 0, e.End - 0.1); Edit.Settle(e, e.Lane); }, t => { e.End = Math.Clamp(t, e.Start + 0.1, _info!.Duration); Edit.Settle(e, e.Lane); })));
        var lost = Kit.Hint("cut out, won't be exported", true);
        void ShowLost() => lost.Visibility = If(Edit.Lost(e));
        ShowLost();
        _updates.Add(ShowLost);
        rows.Add(lost);
        if (e.Whole && Edit.Segments.Count > 1)
        {
            var every = Kit.TextButton("apply to all segments", () => UseEverywhere(e));
            every.HorizontalAlignment = HorizontalAlignment.Left;
            rows.Add(every);
        }
        SidePanel.Children.Add(Kit.Section(head, rows, line: false));
    }

    private void UseEverywhere(Effect e)
    {
        Do(() =>
        {
            Edit.Effects.RemoveAll(o => o != e && o.Kind == e.Kind);
            foreach (var seg in Edit.Segments.Where(s => s != e.Segment))
            {
                var c = e.Clone();
                (c.Segment, c.Start, c.End) = (seg, seg.Start, seg.End);
                Edit.Effects.Add(c);
                Edit.Settle(c, e.Lane);
            }
        });
        Toast("applied to all segments");
    }

    private static string Percent(double v) => $"{v * 100:0}%";
    private static string Signed(double v) => Math.Abs(v) < 0.005 ? "0" : $"{v * 100:+0;-0}";

    private IEnumerable<FrameworkElement> Settings(Effect e)
    {
        Grid Slide(string name, double min, double max, double step, double value, Func<double, string> show, Action<double> set) =>
            Kit.Slide(name, SlideWidth, min, max, step, value, show, v => { set(v); ShowEdit(); });
        // Changes that show or hide other settings build the panel again.
        void Again(Action set) => Do(set);
        switch (e.Kind)
        {
            case FxKind.Text:
                var box = new TextBox { Text = (e.Text ?? "").ReplaceLineEndings("\r"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 58, Margin = new Thickness(0, 2, 0, 6), FontSize = 12.5, Padding = new Thickness(9, 6, 9, 6) };
                ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
                AutomationProperties.SetName(box, "text");
                box.TextChanged += (_, _) => { var text = box.Text.ReplaceLineEndings("\n"); if (text == e.Text) return; e.Text = text; ShowEdit(); };
                yield return box;
                yield return ColorRow(e);
                yield return Slide("size", 2, 15, 0.5, e.Size, v => $"{v:0.#}%", v => e.Size = v);
                yield return Kit.Check("background", e.Box, v => Do(() => e.Box = v));
                break;
            case FxKind.Blur or FxKind.Pixelate:
                var r = e.Area!;
                yield return Kit.Choose("area", ["full", "box"], r.Full ? 0 : 1, i => Again(() => r.Full = i == 0));
                yield return Slide("strength", 1, 100, 1, r.Strength, v => $"{v:0}", v => r.Strength = v);
                if (r.Full) break;
                yield return Kit.Choose("movement", ["still", "moving"], r.Moves ? 1 : 0, i => Again(() =>
                {
                    if (i == 1 && !r.Moves) r.SetKey(Pos, r.X, r.Y, 0.001);
                    else if (i == 0 && r.Moves) { (r.X, r.Y) = r.At(Pos); r.Keys.Clear(); }
                }));
                if (r.Moves)
                {
                    yield return PointsRow(r);
                    yield return Kit.Hint("move the box at different times");
                }
                break;
            case FxKind.Look:
                yield return Slide("brightness", -0.5, 0.5, 0.01, e.Brightness, Signed, v => e.Brightness = v);
                yield return Slide("contrast", 0.5, 1.5, 0.01, e.Contrast, v => Signed(v - 1), v => e.Contrast = v);
                yield return Slide("saturation", 0, 2, 0.01, e.Saturation, v => Signed(v - 1), v => e.Saturation = v);
                yield return Kit.Check("black and white", e.Grayscale, v => Do(() => e.Grayscale = v));
                break;
            case FxKind.Crop:
                yield return Kit.Choose("shape", ["free", "16:9", "9:16", "1:1", "4:5", "4:3"], e.Shape, i => Do(() => { e.Shape = i; RegionBox.Fit(e.Area!, CropRatio(e)); }));
                break;
            case FxKind.Rotate:
                int[] turns = [0, 270, 90, 180];
                yield return Kit.Choose("turn", ["none", "left", "right", "180°"], Array.IndexOf(turns, e.Rotate), i => Do(() =>
                {
                    e.Rotate = turns[i];
                    // A crop with a set shape has another shape in a picture that's turned.
                    if (Edit.Of(e.Segment, FxKind.Crop) is { } crop) RegionBox.Fit(crop.Area!, CropRatio(crop));
                }));
                yield return Kit.Check("flip horizontal", e.FlipH, v => Do(() => e.FlipH = v));
                yield return Kit.Check("flip vertical", e.FlipV, v => Do(() => e.FlipV = v));
                break;
            case FxKind.Speed:
                yield return Slide("speed", 0.25, 4, 0.05, e.Speed, Kit.Times, v => e.Speed = Math.Round(v, 2));
                break;
            case FxKind.Fade:
                var length = Slide("length", 0.1, Math.Max(e.Length, Math.Max(0.2, Math.Min(10, e.Segment?.Length ?? 1))), 0.1, e.Length, Lasts, v => e.Length = v);
                var slider = length.Children.OfType<Slider>().First();
                // On the timeline it can be made longer than the slider goes.
                _updates.Add(() => { slider.Maximum = Math.Max(slider.Maximum, e.Length); slider.Value = e.Length; });
                yield return length;
                break;
            case FxKind.Volume:
                yield return Slide("volume", 0, 2, 0.05, e.Volume, Percent, v => e.Volume = v);
                yield return Kit.Hint("above 100% only in the export");
                yield return Kit.Check("normalize", e.Normalize, v => Do(() => e.Normalize = v));
                break;
            case FxKind.Music:
                var pick = new FlatButton { Look = "drop", Icon = "down", Label = string.IsNullOrEmpty(e.Track) ? "choose…" : Path.GetFileName(e.Track), Tip = e.Track ?? "" };
                AutomationProperties.SetName(pick, "track");
                pick.Click += async (_, _) => { if (await Pick(new FileOpenPicker(), SongExts) is { } f) Do(() => e.Track = f.Path); };
                yield return Kit.Row(Kit.Label("track"), pick);
                if (!string.IsNullOrEmpty(e.Track) && !File.Exists(e.Track)) yield return Kit.Hint("file not found", true);
                yield return Slide("start at", 0, Math.Max(180, e.From), 1, e.From, v => Fmt.Short(v), v => e.From = v);
                yield return Slide("volume", 0, 1, 0.05, e.Volume, Percent, v => e.Volume = v);
                yield return Kit.Check("mute original", e.Replace, v => Do(() => e.Replace = v));
                break;
        }
    }

    private FrameworkElement ColorRow(Effect e)
    {
        (string name, string hex)[] colors = [("white", "FFFFFF"), ("black", "000000"), ("blue", "9AC3FF")];
        int at = Array.FindIndex(colors, c => c.hex == e.Color);
        var row = Kit.Choose("color", [.. colors.Select(c => c.name), "other"], at < 0 ? colors.Length : at, i => { if (i < colors.Length) Do(() => e.Color = colors[i].hex); });
        var other = (FlatButton)row.Children[^1];
        var picker = new ColorPicker { IsAlphaEnabled = false, IsMoreButtonVisible = false, IsColorChannelTextInputVisible = false, Color = TextMark.Parse(e.Color), RequestedTheme = ElementTheme.Dark };
        picker.ColorChanged += (_, a) => { e.Color = $"{a.NewColor.R:X2}{a.NewColor.G:X2}{a.NewColor.B:X2}"; ShowEdit(); };
        var flyout = new Flyout { Content = picker };
        flyout.Closed += (_, _) => { if (Timeline.Picked == e) ShowPanel(); };
        other.Flyout = flyout;
        return row;
    }

    private double HalfFrame => 0.5 / (_info?.Fps ?? 25);

    private FrameworkElement PointsRow(Region r)
    {
        var count = Kit.Label("", true);
        void Show() { int at = r.Keys.FindIndex(k => Math.Abs(k.T - Pos) < HalfFrame); count.Text = at >= 0 ? $"{at + 1} of {r.Keys.Count}" : r.Keys.Count == 1 ? "1 point" : $"{r.Keys.Count} points"; }
        Show();
        _showCount = Show;
        return Kit.Row(Kit.Label("points"),
            Small("prev", "previous point", () => { if (r.Keys.LastOrDefault(k => k.T < Pos - HalfFrame) is { } k) Jump(k.T); }), count,
            Small("next", "next point", () => { if (r.Keys.FirstOrDefault(k => k.T > Pos + HalfFrame) is { } k) Jump(k.T); }),
            Small("x", "remove nearest point", () =>
            {
                if (r.Keys.Count < 2) { Toast("can't remove the only point"); return; }
                Do(() => r.Keys.Remove(r.Keys.MinBy(k => Math.Abs(k.T - Pos))!));
            }));
    }

    private Action? _showCount;

    // The points of a moving box are marked on the timeline while it's selected.
    private void ShowPoints()
    {
        Timeline.Points = Timeline.Picked is { Area: { Full: false, Moves: true } r } ? r.Keys.Select(k => k.T).ToArray() : [];
        if (Timeline.Points.Length > 0) _showCount?.Invoke();
    }
}
