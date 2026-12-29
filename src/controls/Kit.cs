using zip.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace zip.Controls;

// The few pieces every part of the window is made of.
public static class Kit
{
    // Every icon is from Lucide (lucide.dev), whose names are on the right.
    private static readonly Dictionary<string, string> Icons = new()
    {
        ["x"] = "M18 6 6 18M6 6l12 12", // x
        ["plus"] = "M5 12h14M12 5v14", // plus
        ["down"] = "M6 9l6 6 6 -6", // chevron-down
        ["up"] = "M18 15l-6 -6 -6 6", // chevron-up
        ["undo"] = "M9 14 4 9l5 -5M4 9h10.5a5.5 5.5 0 0 1 5.5 5.5 5.5 5.5 0 0 1 -5.5 5.5H11", // undo-2
        ["redo"] = "M15 14l5 -5 -5 -5M20 9H9.5A5.5 5.5 0 0 0 4 14.5 5.5 5.5 0 0 0 9.5 20H13", // redo-2
        ["prev"] = "M15 18l-6 -6 6 -6", // chevron-left
        ["next"] = "M9 18l6 -6 -6 -6", // chevron-right
        ["prevkey"] = "M11 17l-5 -5 5 -5M18 17l-5 -5 5 -5", // chevrons-left
        ["nextkey"] = "M6 17l5 -5 -5 -5M13 17l5 -5 -5 -5", // chevrons-right
        ["prevfile"] = "M17.971 4.285A2 2 0 0 1 21 6v12a2 2 0 0 1 -3.029 1.715l-9.997 -5.998a2 2 0 0 1 -0.003 -3.432zM3 20V4", // skip-back
        ["nextfile"] = "M21 4v16M6.029 4.285A2 2 0 0 0 3 6v12a2 2 0 0 0 3.029 1.715l9.997 -5.998a2 2 0 0 0 0.003 -3.432z", // skip-forward
        ["more"] = "M11 12a1 1 0 1 0 2 0a1 1 0 1 0 -2 0zM18 12a1 1 0 1 0 2 0a1 1 0 1 0 -2 0zM4 12a1 1 0 1 0 2 0a1 1 0 1 0 -2 0z", // ellipsis
        ["zoom"] = "M21 21l-4.34 -4.34M3 11a8 8 0 1 0 16 0a8 8 0 1 0 -16 0z", // search
        ["volume"] = "M11 4.702a0.705 0.705 0 0 0 -1.203 -0.498L6.413 7.587A1.4 1.4 0 0 1 5.416 8H3a1 1 0 0 0 -1 1v6a1 1 0 0 0 1 1h2.416a1.4 1.4 0 0 1 0.997 0.413l3.383 3.384A0.705 0.705 0 0 0 11 19.298zM16 9a5 5 0 0 1 0 6M19.364 18.364a9 9 0 0 0 0 -12.728", // volume-2
        ["mute"] = "M11 4.702a0.7 0.7 0 0 0 -1.203 -0.498L6.413 7.587A1.4 1.4 0 0 1 5.416 8H3a1 1 0 0 0 -1 1v6a1 1 0 0 0 1 1h2.416a1.4 1.4 0 0 1 0.997 0.413l3.383 3.384A0.7 0.7 0 0 0 11 19.298zM16.5 14.5l5 -5M16.5 9.5l5 5", // volume-x
        ["settings"] = "M14 17H5M19 7h-9M14 17a3 3 0 1 0 6 0a3 3 0 1 0 -6 0zM4 7a3 3 0 1 0 6 0a3 3 0 1 0 -6 0z", // settings-2
        ["trash"] = "M10 11v6M14 11v6M19 6v14a2 2 0 0 1 -2 2H7a2 2 0 0 1 -2 -2V6M3 6h18M8 6V4a2 2 0 0 1 2 -2h4a2 2 0 0 1 2 2v2", // trash
        ["play"] = "M5 5a2 2 0 0 1 3.008 -1.728l11.997 6.998a2 2 0 0 1 0.003 3.458l-12 7A2 2 0 0 1 5 19z", // play
        ["pause"] = "M15 3h3a1 1 0 0 1 1 1v16a1 1 0 0 1 -1 1h-3a1 1 0 0 1 -1 -1v-16a1 1 0 0 1 1 -1zM6 3h3a1 1 0 0 1 1 1v16a1 1 0 0 1 -1 1h-3a1 1 0 0 1 -1 -1v-16a1 1 0 0 1 1 -1z", // pause
        ["text"] = "M12 4v16M4 7V5a1 1 0 0 1 1 -1h14a1 1 0 0 1 1 1v2M9 20h6", // type
        ["blur"] = "M12 22a7 7 0 0 0 7 -7c0 -2 -1 -3.9 -3 -5.5s-3.5 -4 -4 -6.5c-0.5 2.5 -2 4.9 -4 6.5S5 13 5 15a7 7 0 0 0 7 7", // droplet
        ["pixelate"] = "M12 3v18M3 12h18M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1 -2 2h-14a2 2 0 0 1 -2 -2v-14a2 2 0 0 1 2 -2z", // grid-2x2
        ["look"] = "M2 12a10 10 0 1 0 20 0a10 10 0 1 0 -20 0zM12 18a6 6 0 0 0 0 -12z", // contrast
        ["crop"] = "M6 2v14a2 2 0 0 0 2 2h14M18 22V8a2 2 0 0 0 -2 -2H2", // crop
        ["rotate"] = "M21 12a9 9 0 1 1 -9 -9c2.52 0 4.93 1 6.74 2.74L21 8M21 3v5h-5", // rotate-cw
        ["speed"] = "M12 14l4 -4M3.34 19a10 10 0 1 1 17.32 0", // gauge
        ["fade"] = "M22 18a2 2 0 0 1 -2 2H3c-1.1 0 -1.3 -0.6 -0.4 -1.3L20.4 4.3c0.9 -0.7 1.6 -0.4 1.6 0.7Z", // triangle-right
        ["music"] = "M21 16V3a1 1 0 0 0 -1.28 -0.96l-10 2.917a1 1 0 0 0 -0.72 0.96V19M15 16a3 3 0 1 0 6 0a3 3 0 1 0 -6 0zM3 19a3 3 0 1 0 6 0a3 3 0 1 0 -6 0z", // music
    };

    public static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
    public static FontFamily Font(string key) => (FontFamily)Application.Current.Resources[key];

    // Icons are drawn on a 24 by 24 grid.
    public static Path Icon(string name, double size, Brush color)
    {
        bool solid = name is "play" or "pause";
        double scale = size / 24;
        var data = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), Icons[name]);
        data.Transform = new ScaleTransform { ScaleX = scale, ScaleY = scale };
        return new Path
        {
            Data = data, Width = size, Height = size, StrokeThickness = 1.6 * scale, IsHitTestVisible = false,
            Stroke = solid ? null : color, Fill = solid ? color : null,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        };
    }

    public static string IconOf(FxKind kind) => kind.ToString().ToLowerInvariant();

    public static string NameOf(Effect e) => e.Kind switch
    {
        FxKind.Text => string.IsNullOrWhiteSpace(e.Text) ? "text" : e.Text.ReplaceLineEndings(" "),
        FxKind.Speed => $"speed {Times(e.Speed)}",
        FxKind.Fade => e.Out ? "fade out" : "fade in",
        FxKind.Volume => $"volume {e.Volume * 100:0}%",
        FxKind.Music => string.IsNullOrEmpty(e.Track) ? "music" : System.IO.Path.GetFileName(e.Track),
        _ => IconOf(e.Kind),
    };

    public static string Times(double v) => FormattableString.Invariant($"{v:0.##}×");

    public static TextBlock Label(string text, bool dim = false) => new()
    {
        Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
        Foreground = Brush(dim ? "Dim" : "Fore"),
    };

    public static TextBlock Hint(string text, bool important = false) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontFamily = Font("PoppinsLight"), FontSize = 11.5, LineHeight = 17.5, Margin = new Thickness(0, 3, 0, 5),
        Foreground = Brush(important ? "Accent" : "Dim"),
    };

    // A name on the left and whatever goes with it on the right.
    public static Grid Row(FrameworkElement left, params FrameworkElement[] right)
    {
        var row = new Grid { MinHeight = 28, ColumnSpacing = 10, ColumnDefinitions = { new ColumnDefinition() } };
        row.Children.Add(left);
        foreach (var e in right)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(e, row.ColumnDefinitions.Count - 1);
            row.Children.Add(e);
        }
        return row;
    }

    public static StackPanel Section(FrameworkElement title, IEnumerable<FrameworkElement> rows, double indent = 12, bool line = true)
    {
        var body = new StackPanel { Padding = new Thickness(indent, 0, 0, 12) };
        foreach (var r in rows) body.Children.Add(r);
        var all = new StackPanel { BorderBrush = Brush("Line"), BorderThickness = new Thickness(0, 0, 0, line ? 1 : 0) };
        all.Children.Add(title);
        all.Children.Add(body);
        return all;
    }

    public static Grid Head(string title, string detail = "")
    {
        var small = Label(detail, true);
        small.FontSize = 12;
        var row = Row(Label(title), small);
        row.Height = 38;
        return row;
    }

    public static Grid Slide(string name, double width, double min, double max, double step, double value, Func<double, string> show, Action<double> set)
    {
        var text = Label(show(value), true);
        text.Width = 44; text.TextAlignment = TextAlignment.Right; text.TextTrimming = TextTrimming.None;
        var slider = new Slider { Width = width, Minimum = min, Maximum = max, StepFrequency = step, SmallChange = step, LargeChange = step * 5, Value = value };
        AutomationProperties.SetName(slider, name);
        slider.ValueChanged += (_, e) => { text.Text = show(e.NewValue); set(e.NewValue); };
        return Row(Label(name), slider, text);
    }

    public static Grid Check(string name, bool on, Action<bool> set, bool enabled = true)
    {
        var box = new CheckBox { IsChecked = on, IsEnabled = enabled, Margin = new Thickness(0, 0, -7, 0) };
        AutomationProperties.SetName(box, name);
        box.Checked += (_, _) => set(true);
        box.Unchecked += (_, _) => set(false);
        var row = Row(Label(name), box);
        if (!enabled) row.Children[0].Opacity = 0.4;
        return row;
    }

    public static Grid Pick(string name, IReadOnlyList<string> options, int selected, Action<int> set, bool enabled = true)
    {
        var box = new ComboBox { Width = 140, IsEnabled = enabled };
        foreach (var o in options) box.Items.Add(new ComboBoxItem { Content = o, MinHeight = 26, Padding = new Thickness(9, 3, 9, 3), FontSize = 12.5 });
        box.SelectedIndex = selected;
        box.Loaded += (_, _) => Arrow(box);
        AutomationProperties.SetName(box, name);
        box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) set(box.SelectedIndex); };
        var row = Row(Label(name), box);
        if (!enabled) row.Children[0].Opacity = 0.4;
        return row;
    }

    // Puts our arrow in place of the one Windows draws.
    private static void Arrow(DependencyObject o)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
        {
            var child = VisualTreeHelper.GetChild(o, i);
            if (child is not FrameworkElement { Name: "DropDownGlyph", Visibility: Visibility.Visible } glyph) { Arrow(child); continue; }
            if (glyph.Parent is not Grid grid) return;
            glyph.Visibility = Visibility.Collapsed;
            var arrow = Icon("down", 11, Brush("Dim"));
            (arrow.HorizontalAlignment, arrow.VerticalAlignment, arrow.Margin) = (HorizontalAlignment.Right, VerticalAlignment.Center, new Thickness(0, 0, 8, 0));
            Grid.SetColumn(arrow, Grid.GetColumn(glyph)); Grid.SetRow(arrow, Grid.GetRow(glyph));
            grid.Children.Add(arrow);
            return;
        }
    }

    // A few words to choose from, with the current one lit up.
    public static WrapRow Choose(string name, IReadOnlyList<string> options, int selected, Action<int> set)
    {
        var row = new WrapRow();
        row.Children.Add(Label(name));
        var all = new List<FlatButton>();
        for (int i = 0; i < options.Count; i++)
        {
            int at = i;
            var b = new FlatButton { Look = "text", Label = options[i], Active = i == selected };
            AutomationProperties.SetName(b, $"{name} {options[i]}");
            b.Click += (_, _) => { foreach (var o in all) o.Active = o == b; set(at); };
            all.Add(b);
            row.Children.Add(b);
        }
        return row;
    }

    public static FlatButton Button(string icon, string tip, Action click, string look = "icon")
    {
        var b = new FlatButton { Look = look, Icon = icon, Tip = tip };
        b.Click += (_, _) => click();
        return b;
    }

    public static FlatButton TextButton(string label, Action click, string look = "text")
    {
        var b = new FlatButton { Look = look, Label = label };
        b.Click += (_, _) => click();
        return b;
    }
}

// A time that can be typed over.
public sealed partial class TimeBox : TextBox
{
    private bool _leaving;
    private string _before = "";

    public Func<string> Shows { get; set; } = () => "";
    public Action<double> Sets { get; set; } = _ => { };
    // Entered is only for the keyboard. Clicking elsewhere already moved the focus.
    public Action? Left { get; set; }
    public Action? Entered { get; set; }

    public TimeBox()
    {
        (Width, Height, MinHeight, MinWidth, FontSize, Padding) = (74, 24, 0, 0, 12, new Thickness(2, 3, 2, 2));
        TextAlignment = TextAlignment.Center; VerticalAlignment = VerticalAlignment.Center; FontFamily = Kit.Font("PoppinsLight");
        // A box that wraps has no button to clear it, and there's only room for the time.
        TextWrapping = TextWrapping.Wrap;
        Resources["TextControlThemeMinHeight"] = Resources["TextControlThemeMinWidth"] = 0.0;
        GotFocus += (_, _) => { (_leaving, _before) = (false, Text); SelectAll(); };
        LostFocus += (_, _) => Take();
        KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; Take(); Entered?.Invoke(); } };
    }

    public void Refresh() { if (FocusState == FocusState.Unfocused) Text = Shows(); }

    // Leaves what was there.
    public void Revert() { Text = Shows(); Take(); Entered?.Invoke(); }

    private void Take()
    {
        if (_leaving) return;
        _leaving = true;
        if (Text != _before && Fmt.Read(Text) is { } t) Sets(t);
        Text = Shows();
        Left?.Invoke();
    }
}

// Every button in the window. Look says which kind: icon, text, go, tab, tile, play or drop.
public sealed partial class FlatButton : Button
{
    private string _look = "icon", _icon = "", _label = "", _tip = "";
    private bool _active, _over;
    private Path? _path;
    private TextBlock? _text;
    private Rectangle? _line;
    private FlatButton? _shut;
    private double _iconSize;

    public string Look { get => _look; set { _look = value; Shape(); Build(); } }
    public string Icon { get => _icon; set { if (_icon == value) return; _icon = value; Build(); } }
    public string Label
    {
        get => _label;
        set
        {
            if (_label == value) return;
            bool had = _text != null;
            _label = value;
            if (had && _label.Length > 0) _text!.Text = value; else Build();
            if (_tip.Length == 0) AutomationProperties.SetName(this, value);
        }
    }
    public string Tip { get => _tip; set { _tip = value; ToolTipService.SetToolTip(this, value.Length > 0 ? value : null); if (value.Length > 0) AutomationProperties.SetName(this, value.Split(" (")[0]); } }
    public bool Active { get => _active; set { if (_active == value) return; _active = value; Paint(); } }
    public double IconSize { get => _iconSize; set { _iconSize = value; Build(); } }

    // Gives a tab a cross that shows while it's the current one.
    public void Closes(Action close)
    {
        _shut = new FlatButton { Look = "icon", Icon = "x", IconSize = 11, Tip = "close" };
        (_shut.Width, _shut.Height) = (20, 20);
        _shut.Click += (_, _) => close();
        Build();
    }

    public FlatButton()
    {
        IsEnabledChanged += (_, _) => Paint();
        Shape();
        Build();
    }

    protected override void OnPointerEntered(PointerRoutedEventArgs e) { base.OnPointerEntered(e); _over = true; Paint(); }
    protected override void OnPointerExited(PointerRoutedEventArgs e) { base.OnPointerExited(e); _over = false; Paint(); }
    protected override void OnPointerCanceled(PointerRoutedEventArgs e) { base.OnPointerCanceled(e); _over = false; Paint(); }

    private void Shape()
    {
        Width = double.NaN;
        BorderThickness = new Thickness(_look is "tile" or "play" or "drop" ? 1 : 0);
        switch (_look)
        {
            case "icon": Width = Height = 28; break;
            case "play": Width = 36; Height = 30; Margin = new Thickness(5, 0, 5, 0); break;
            case "text": Height = 28; break;
            case "go": Height = 28; Padding = new Thickness(14, 0, 14, 0); break;
            case "tile": Height = 36; Padding = new Thickness(11, 0, 11, 0); HorizontalAlignment = HorizontalAlignment.Stretch; HorizontalContentAlignment = HorizontalAlignment.Left; break;
            case "drop": Height = 24; Padding = new Thickness(9, 0, 7, 0); MaxWidth = 150; HorizontalContentAlignment = HorizontalAlignment.Stretch; break;
            case "tab": Height = double.NaN; VerticalAlignment = VerticalAlignment.Stretch; VerticalContentAlignment = VerticalAlignment.Stretch; HorizontalContentAlignment = HorizontalAlignment.Stretch; break;
        }
    }

    private void Build()
    {
        _path = null; _text = null; _line = null;
        double icon = _iconSize > 0 ? _iconSize : _look switch { "play" => 16, "tile" => 14, "drop" => 11, _ => 15 };
        if (_icon.Length > 0) _path = Kit.Icon(_icon, icon, Kit.Brush("Dim"));
        if (_label.Length > 0)
        {
            _text = Kit.Label(_label);
            if (_look == "go") _text.FontFamily = Kit.Font("PoppinsBold");
        }
        var parts = new Grid { ColumnSpacing = _path == null || _text == null ? 0 : _look == "tile" ? 10 : 8 };
        parts.ColumnDefinitions.Add(new ColumnDefinition { Width = _look == "drop" ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        parts.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bool iconFirst = _look != "drop";
        if (_path != null) { Grid.SetColumn(_path, iconFirst || _text == null ? 0 : 1); parts.Children.Add(_path); }
        if (_text != null) { Grid.SetColumn(_text, iconFirst && _path != null ? 1 : 0); parts.Children.Add(_text); }
        if (_look == "tab")
        {
            _line = new Rectangle { Height = 2, VerticalAlignment = VerticalAlignment.Bottom, Fill = Kit.Brush("Accent") };
            Grid.SetColumnSpan(_line, 2);
            parts.Children.Add(_line);
            if (_shut != null)
            {
                (_shut.Parent as Grid)?.Children.Remove(_shut);
                parts.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
                parts.ColumnSpacing = 3;
                Grid.SetColumn(_shut, 1); parts.Children.Add(_shut);
            }
        }
        Content = parts;
        Paint();
    }

    private void Paint()
    {
        bool lit = _over && IsEnabled;
        var color = Kit.Brush(_look switch
        {
            "go" => "OnAccent",
            "tab" => _active || lit ? "Fore" : "Dim",
            "tile" or "drop" => "Fore",
            "play" => lit ? "Accent" : "Fore",
            _ => _active ? "Accent" : lit ? "Fore" : "Dim",
        });
        if (_text != null) _text.Foreground = color;
        if (_path != null)
        {
            var ink = _look == "tile" ? Kit.Brush("Accent") : _look == "drop" ? Kit.Brush("Dim") : color;
            if (_path.Stroke != null) _path.Stroke = ink; else _path.Fill = ink;
        }
        if (_shut != null) _shut.Visibility = _active ? Visibility.Visible : Visibility.Collapsed;
        if (_line != null) _line.Visibility = _active ? Visibility.Visible : Visibility.Collapsed;
        if (_look == "go") Background = Kit.Brush(lit ? "AccentHover" : "Accent");
        if (_look is "tile" or "play") BorderBrush = Kit.Brush(lit ? "Accent" : "Edge");
        if (_look == "drop") BorderBrush = Kit.Brush(lit ? "EdgeHover" : "Edge");
        Opacity = IsEnabled ? 1 : 0.35;
    }
}

// The first child on the left, the rest on the right, going on to more lines when there's no room.
public sealed partial class WrapRow : Panel
{
    private const double Gap = 12, Line = 28;

    private List<List<UIElement>> Lines(double width)
    {
        double used = Children[0].DesiredSize.Width;
        var lines = new List<List<UIElement>> { new() };
        foreach (var c in Children.Skip(1))
        {
            if (used + Gap + c.DesiredSize.Width > width && used > 0) { lines.Add([]); used = -Gap; }
            lines[^1].Add(c);
            used += Gap + c.DesiredSize.Width;
        }
        return lines;
    }

    protected override Size MeasureOverride(Size available)
    {
        foreach (var c in Children) c.Measure(new Size(double.PositiveInfinity, Line));
        return new Size(double.IsInfinity(available.Width) ? 0 : available.Width, Lines(available.Width).Count * Line);
    }

    protected override Size ArrangeOverride(Size size)
    {
        Children[0].Arrange(new Rect(0, 0, Children[0].DesiredSize.Width, Line));
        double y = 0;
        foreach (var line in Lines(size.Width))
        {
            double x = size.Width - line.Sum(c => c.DesiredSize.Width) - Gap * Math.Max(0, line.Count - 1);
            foreach (var c in line) { c.Arrange(new Rect(Math.Max(0, x), y, c.DesiredSize.Width, Line)); x += c.DesiredSize.Width + Gap; }
            y += Line;
        }
        return size;
    }
}

// The open files. When there are too many for the width, all but the one that's showing get narrower.
public sealed partial class TabStrip : Panel
{
    private const double Widest = 170, Narrowest = 24;
    private double _gap = 20;
    private List<double> _shown = [];

    public double Gap { get => _gap; set { if (_gap == value) return; _gap = value; InvalidateMeasure(); } }

    private List<double> Widths(double available)
    {
        var want = Children.Select(c => Math.Min(Widest, c.DesiredSize.Width)).ToList();
        double extra = want.Sum() + Gap * Math.Max(0, want.Count - 1) - available;
        var give = Enumerable.Range(0, want.Count).Where(i => Children[i] is FlatButton { Look: "tab", Active: false }).ToList();
        for (int left = give.Count; extra > 0.5 && left > 0; left--)
        {
            // The widest give way first.
            int i = give.MaxBy(k => want[k]);
            give.Remove(i);
            double cut = Math.Min(want[i] - Narrowest, Math.Max(extra / left, 0));
            if (cut > 0) { want[i] -= cut; extra -= cut; }
        }
        int now = Children.ToList().FindIndex(c => c is FlatButton { Look: "tab", Active: true });
        if (extra > 0.5 && now >= 0)
        {
            double cut = Math.Clamp(want[now] - Math.Min(want[now], 90), 0, extra);
            want[now] -= cut; extra -= cut;
            // Then the ones furthest from the one that's showing go. They come back when another one is picked.
            foreach (int i in Enumerable.Range(0, want.Count).Where(i => i != now && Children[i] is FlatButton { Look: "tab" }).OrderByDescending(i => Math.Abs(i - now)))
            {
                if (extra <= 0.5) break;
                extra -= want[i] + Gap;
                want[i] = 0;
            }
        }
        return want;
    }

    protected override Size MeasureOverride(Size available)
    {
        foreach (var c in Children) c.Measure(new Size(Widest, available.Height));
        var widths = Widths(available.Width);
        for (int i = 0; i < Children.Count; i++) if (widths[i] < Children[i].DesiredSize.Width) Children[i].Measure(new Size(widths[i], available.Height));
        _shown = widths;
        return new Size(Math.Min(available.Width, widths.Where(w => w > 0).Sum(w => w + Gap) - Gap * Math.Min(1, Children.Count)), double.IsInfinity(available.Height) ? 48 : available.Height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        double x = 0;
        for (int i = 0; i < Children.Count; i++)
        {
            double w = i < _shown.Count ? _shown[i] : 0;
            Children[i].Arrange(new Rect(w > 0 ? x : -9999, 0, w, size.Height));
            if (w > 0) x += w + Gap;
        }
        return size;
    }
}

// Digits of the same width, so a running clock stands still.
public sealed partial class Clock : UserControl
{
    private string _shown = "";

    private readonly StackPanel _cells = new() { Orientation = Orientation.Horizontal };

    public Clock() { Content = _cells; IsTabStop = false; }

    public string Text
    {
        get => _shown;
        set
        {
            if (value == _shown) return;
            if (value.Length != _shown.Length)
            {
                _cells.Children.Clear();
                foreach (var _ in value) _cells.Children.Add(new TextBlock { TextAlignment = TextAlignment.Center });
                _shown = new string('\0', value.Length);
            }
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] == _shown[i]) continue;
                var cell = (TextBlock)_cells.Children[i];
                cell.Text = value[i].ToString();
                cell.Width = char.IsDigit(value[i]) ? 8.5 : double.NaN;
            }
            _shown = value;
            AutomationProperties.SetName(this, value);
        }
    }
}
