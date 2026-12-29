using zip.Controls;
using zip.Models;
using zip.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Shapes;
using Windows.Storage.Pickers;
using Path = System.IO.Path;

namespace zip;

// Exporting, and the two panels that open at the top right: export and settings.
public sealed partial class MainWindow
{
    private readonly ExportOptions _options;
    private CancellationTokenSource? _exportCts;
    private string? _lastOutput, _shownPop;
    private double _progress;
    private readonly System.Diagnostics.Stopwatch _since = new();
    private string _progressText = "";
    private TextBlock? _percent, _doing;
    private Rectangle? _progressBar;

    private void ExportButton_Click(object s, RoutedEventArgs e) { if (_clip != null) TogglePop("export"); }
    private void Settings_Click(object s, RoutedEventArgs e) => TogglePop("settings");

    private void TogglePop(string which)
    {
        if (_shownPop == which) { ClosePop(); return; }
        _catching = null;
        _shownPop = which;
        ShowPop();
        PopPanel.Children.OfType<FlatButton>().LastOrDefault()?.StartBringIntoView();
    }

    private void ClosePop()
    {
        _shownPop = null;
        _catching = null;
        // What was saved has been seen once this closes.
        if (!_busy) _lastOutput = null;
        ShowPop();
    }

    private void Root_PointerPressed(object s, PointerRoutedEventArgs e)
    {
        _popWasOpen = _shownPop != null;
        // Clicking next to what's being typed ends it, so the keys work again.
        if (FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox && !Inside<TextBox>(e.OriginalSource, Root) && Inside(e.OriginalSource, Root)) Defocus();
        // The lists of dropdowns aren't part of the window's own content.
        if (_shownPop != null && Inside(e.OriginalSource, Root) && !Inside(e.OriginalSource, Pop) && !Inside(e.OriginalSource, TopRight)) ClosePop();
    }

    private static bool Inside(object source, DependencyObject parent)
    {
        for (var at = source as DependencyObject; at != null; at = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(at)) if (at == parent) return true;
        return false;
    }

    private void ShowPop()
    {
        if (!_ready) return;
        Pop.Visibility = If(_shownPop != null);
        SettingsButton.Active = _shownPop is "settings" or "keys";
        ShowProgress();
        Leave(Pop);
        PopPanel.Children.Clear();
        _percent = _doing = null; _progressBar = null;
        PopPanel.Padding = new Thickness(Pad, 4, Pad, 16);
        if (_shownPop == "settings") PopPanel.Children.Add(SettingsSection());
        else if (_shownPop == "keys") PopPanel.Children.Add(KeysSection());
        else if (_shownPop == "export") foreach (var e in ExportSections().ToList()) PopPanel.Children.Add(e);
        ShowProgress();
    }

    private FrameworkElement SettingsSection()
    {
        var browse = Kit.TextButton("browse", async () => { await PickFfmpegAsync(); ShowPop(); });
        var path = Kit.Label(_ff.FfmpegPath ?? "not found", true);
        path.MaxWidth = 170;
        ToolTipService.SetToolTip(path, _ff.FfmpegPath);
        List<FrameworkElement> rows =
        [
            Kit.Check("advanced mode", Advanced, v => { _settings.AdvancedMode = v; _settings.Save(); DispatcherQueue.TryEnqueue(ApplyMode); }),
            Kit.Hint("segments, effects, projects"),
            Kit.Row(Kit.Label("shortcuts"), Kit.TextButton("change", () => TogglePop("keys"))),
            Kit.Check("check for updates", _settings.CheckForUpdates, v => { _settings.CheckForUpdates = v; _settings.Save(); }),
            Kit.Row(Kit.Label("ffmpeg"), path, browse),
            Kit.Row(Kit.Label("releases"), Kit.TextButton("github", OpenReleases)),
        ];
        if (_lastSession.Count > 0) rows.Insert(3, Kit.Row(Kit.Label("last session"), Kit.TextButton("restore", () => { ClosePop(); RestoreSession(); })));
        return Kit.Section(Kit.Head("settings", "zip " + UpdateCheck.Current), rows, 0, false);
    }

    // Whether any effect that ends up in the video needs it to be re-encoded. Leaving out all of the sound doesn't.
    private bool Encodes => _clip != null && Edit.Effects.Any(e => e.Active && !Edit.Lost(e)
        && !(e.Silences && Edit.Segments.All(s => e.Covers(s.Start, s.End) || !_options.Merge && !e.Touches(s.Start, s.End))));

    private IEnumerable<FrameworkElement> ExportSections()
    {
        if (_clip is not { } clip) yield break;
        var o = _options;
        bool adv = Advanced, mixed = clip.IsProject && !clip.Compatible;
        var used = adv ? Edit.Effects.Where(e => e.Active && !Edit.Lost(e)).ToList() : [];
        bool video = !adv || o.Kind == OutputKind.Video, encode = adv && Encodes || mixed || o.Mode == CutMode.FrameAccurate || !video;
        int n = adv ? Edit.Segments.Count : 1;
        double length = adv ? Edit.Length : Timeline.Selected?.Length ?? 0;

        void Set(Action a) { a(); DispatcherQueue.TryEnqueue(ShowEdit); }
        FrameworkElement Dropdown(string name, string[] options, int at, Action<int> set, bool on = true) => Kit.Pick(name, options, at, i => Set(() => set(i)), on);

        var rows = new List<FrameworkElement>();
        if (video)
        {
            rows.Add(Dropdown("cuts", ["exact", "smart", "lossless"], o.Mode switch { CutMode.Smart => 1, CutMode.Lossless => 2, _ => 0 }, i => o.Mode = i switch { 1 => CutMode.Smart, 2 => CutMode.Lossless, _ => CutMode.FrameAccurate }));
            rows.Add(Kit.Hint(o.Mode switch
            {
                CutMode.Smart => "re-encodes only around cuts",
                CutMode.Lossless => "instant, cuts at keyframes",
                _ => "re-encodes everything",
            }));
            if (o.Mode != CutMode.FrameAccurate && adv && Encodes) rows.Add(Kit.Hint("uses exact because of effects", true));
            else if (o.Mode != CutMode.FrameAccurate && mixed) rows.Add(Kit.Hint("uses exact because the videos differ", true));
        }
        if (mixed && video) rows.Add(Kit.Hint("uses the first video's size"));
        if (!adv && (Edit.Segments.Count > 1 || Edit.Effects.Count > 0))
            rows.Add(Kit.Hint("without other segments and effects", true));
        if (adv)
        {
            rows.Add(Dropdown("type", ["video", "audio", "gif"], (int)o.Kind, i => o.Kind = (OutputKind)i));
            if (o.Kind == OutputKind.Video)
            {
                string[] kinds = ["same", "mp4", "mkv", "mov"];
                rows.Add(Dropdown("format", ["original", "mp4", "mkv", "mov"], Math.Max(0, Array.IndexOf(kinds, o.VideoContainer)), i => o.VideoContainer = kinds[i]));
                rows.Add(Dropdown("codec", ["original", "h.264", "h.265"], (int)o.Codec, i => o.Codec = (VideoCodecChoice)i, encode));
                var quality = Kit.Slide("quality", 92, 0, 16, 1, 30 - o.Quality, v => v >= 12 ? "best" : v >= 7 ? "high" : v >= 3 ? "medium" : "low", v => o.Quality = 30 - (int)v);
                quality.Children.OfType<Slider>().First().IsEnabled = encode;
                if (!encode) quality.Children[0].Opacity = 0.4;
                rows.Add(quality);
                rows.Add(Kit.Check("use gpu", o.Hardware && _ff.HasHardwareEncoder, v => o.Hardware = v, encode && _ff.HasHardwareEncoder));
            }
            else if (o.Kind == OutputKind.Audio)
            {
                string[] kinds = ["mp3", "m4a", "flac", "wav"];
                rows.Add(Dropdown("format", kinds, Math.Max(0, Array.IndexOf(kinds, o.AudioFormat)), i => o.AudioFormat = kinds[i]));
            }
            else
            {
                int[] widths = [320, 480, 640, 960, 0], rates = [10, 15, 25];
                rows.Add(Dropdown("width", [.. widths.Select(w => w > 0 ? $"{w} px" : "original")], Math.Max(0, Array.IndexOf(widths, o.GifWidth)), i => o.GifWidth = widths[i]));
                rows.Add(Dropdown("frame rate", [.. rates.Select(r => $"{r} fps")], Math.Max(0, Array.IndexOf(rates, o.GifFps)), i => o.GifFps = rates[i]));
            }
            if (n > 1) rows.Add(Kit.Check("join segments", o.Merge, v => Set(() => o.Merge = v)));
            if (n > 1 && !o.Merge && o.Kind != OutputKind.Gif && used.Any(e => e.Kind == FxKind.Music && Edit.Segments.Count(s => e.Touches(s.Start, s.End)) > 1))
                rows.Add(Kit.Hint("music restarts in each file", true));
        }
        var folder = new FlatButton { Look = "drop", Icon = "down", Label = o.OutputFolder == null ? "same as video" : Path.GetFileName(o.OutputFolder.TrimEnd('\\')) is { Length: > 0 } name ? name : o.OutputFolder, Width = 140, Tip = o.OutputFolder ?? "" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(folder, "folder");
        var menu = new MenuFlyout();
        void Item(string text, Action act) { var i = new MenuFlyoutItem { Text = text }; i.Click += (_, _) => act(); menu.Items.Add(i); }
        Item("same as video", () => SetFolder(null));
        Item("choose…", PickFolder);
        folder.Flyout = menu;
        rows.Add(Kit.Row(Kit.Label("folder"), folder));
        yield return Kit.Section(Kit.Head("export", (n > 1 ? $"{n} segments, " : "") + Lasts(length)), rows, 0);

        if (_busy)
        {
            _doing = Kit.Label(""); _percent = Kit.Label("", true);
            var row = Kit.Row(_doing, _percent);
            row.Margin = new Thickness(0, 8, 0, 0);
            yield return row;
            _progressBar = new Rectangle { Height = 2, Fill = Kit.Brush("Accent"), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            yield return new Grid { Height = 2, Background = Kit.Brush("Line"), Margin = new Thickness(0, 5, 0, 4), Children = { _progressBar } };
            var cancel = Kit.TextButton("cancel", () => _exportCts?.Cancel());
            cancel.HorizontalAlignment = HorizontalAlignment.Left;
            yield return cancel;
            yield break;
        }
        var go = Kit.TextButton("export", () => _ = ExportAsync(), "go");
        (go.Height, go.HorizontalAlignment, go.Margin) = (32, HorizontalAlignment.Stretch, new Thickness(0, 14, 0, 0));
        go.IsEnabled = _ff.Available;
        yield return go;
        if (_lastOutput is { } saved)
        {
            var show = Kit.TextButton("show in folder", () => ShowInFolder(saved));
            show.Active = true;
            var row = Kit.Row(Kit.Label(_savedText), show);
            row.Margin = new Thickness(0, 6, 0, 0);
            yield return row;
        }
    }

    private string _savedText = "saved";

    private async Task ExportAsync()
    {
        if (_info == null || _busy || !_ff.Available || _clip is not { } clip) return;
        _busy = true;
        _lastOutput = null;
        (_progress, _progressText) = (0, "starting");
        _since.Restart();
        _settings.Save();
        _exportCts = new CancellationTokenSource();
        var ct = _exportCts.Token;
        CommitEdit();
        ShowPop();
        try
        {
            // A copy, so the video can be edited further while this one is saved.
            var edit = ProjectFile.EditOf(ProjectFile.Parse(ProjectFile.Capture(clip.Parts.Select(p => p.Path), clip.Edit)));
            var segments = edit.Segments;
            var effects = edit.Effects;
            var o = _options.Clone();
            if (!Advanced)
            {
                var only = CurrentSeg ?? new CutSegment(0, _info.Duration);
                (segments, effects) = ([new CutSegment(only.Start, only.End)], []);
                o = new ExportOptions { Mode = o.Mode, Hardware = true, Quality = 18, OutputFolder = o.OutputFolder };
            }
            await _encoders;
            o.Hardware &= _ff.HasHardwareEncoder;
            // One part that runs across several videos is still one file.
            if (segments.Count == 1) o.Merge = true;
            var sources = clip.Parts.Select(p => (p.Info!, p.Offset)).ToList();
            var progress = new Progress<(double f, string t)>(p => { if (!_busy) return; (_progress, _progressText) = p; ShowProgress(); });
            var r = await _ff.ExportAsync(sources, segments, effects, o, progress, ct);
            _busy = false;
            if (!_inFront && !r.Cancelled) Taskbar.Flash(Hwnd);
            if (r.Cancelled) Toast("export canceled");
            else if (r.Error != null) await ShowError("export failed", r.Error);
            else
            {
                _lastOutput = r.Files[0];
                _savedText = r.Files.Count == 1 ? "saved" : $"saved {r.Files.Count} files";
                var path = _lastOutput;
                if (_shownPop != "export") Toast(r.Files.Count == 1 ? "saved " + Path.GetFileName(path) : _savedText, "show in folder", () => ShowInFolder(path));
            }
        }
        catch (Exception ex) { _busy = false; if (!_inFront) Taskbar.Flash(Hwnd); await ShowError("export failed", ex.Message); }
        finally { _busy = false; ShowPop(); }
    }

    private void ShowProgress()
    {
        ExportButton.Label = _busy ? $"{_progress * 100:0}%" : "export";
        Taskbar.Progress(Hwnd, _busy ? _progress : null);
        if (_percent == null || _doing == null || _progressBar == null) return;
        _doing.Text = _progressText;
        // The first moments say little about the rest.
        double passed = _since.Elapsed.TotalSeconds;
        _percent.Text = (passed > 2 && _progress is > 0.02 and < 1 ? Fmt.Short(passed / _progress * (1 - _progress) + 0.99) + " left, " : "") + $"{_progress * 100:0}%";
        _progressBar.Width = Math.Max(0, (Pop.Width - 2 * Pad - 1) * _progress);
    }

    private async void PickFolder()
    {
        var p = new FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(p, Hwnd);
        p.FileTypeFilter.Add("*");
        if (await p.PickSingleFolderAsync() is { } f) SetFolder(f.Path);
    }

    private void SetFolder(string? folder)
    {
        _options.OutputFolder = _settings.OutputFolder = folder;
        _settings.Save();
        ShowPop();
    }

    private async void Snapshot_Click(object s, RoutedEventArgs e) => await SnapshotAsync();

    private async Task SnapshotAsync()
    {
        if (_info == null || !_ff.Available || _clip is not { } clip) return;
        try
        {
            double t = Pos;
            var (idx, local) = clip.Locate(t);
            var part = clip.Parts[idx];
            if (part.Info is not { HasVideo: true } info) { Toast("no picture to save"); return; }
            // The very end has no frame of its own.
            local = Math.Clamp(local, 0, Math.Max(0, part.Duration - 1 / info.Fps));
            var path = await _ff.SnapshotAsync(info, part.Offset, local, Advanced ? Edit.At(t) : null, Advanced ? Edit.Effects.ToList() : [], _options.OutputFolder ?? Path.GetDirectoryName(part.Path)!);
            Toast("saved " + Path.GetFileName(path), "show in folder", () => ShowInFolder(path));
        }
        catch (Exception ex) { await ShowError("can't save the snapshot", ex.Message); }
    }
}
