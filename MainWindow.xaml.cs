using System.Collections.ObjectModel;
using System.Diagnostics;
using zip.Controls;
using zip.Models;
using zip.Services;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.VisualBasic.FileIO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using FileSystem = Microsoft.VisualBasic.FileIO.FileSystem;

namespace zip;

public sealed partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly FfmpegService _ff = new();
    private readonly MediaPlayer _mp = new() { AutoPlay = false };
    private readonly ObservableCollection<CutSegment> _segs = new();
    private static readonly string[] MediaExts = [".mp4", ".mkv", ".mov", ".avi", ".webm", ".m4v", ".ts", ".mts", ".wmv", ".flv", ".mp3", ".m4a", ".wav", ".flac"];
    private static readonly Comparer<string> NaturalOrder = Comparer<string>.Create(StrCmpLogicalW);

    [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string a, string b);

    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _timer, _batchTimer;
    private readonly List<string> _incoming = [];

    private Clip? _clip;
    private MediaInfo? _info;
    private double[] _keyframes = [];
    private string? _prevFile, _nextFile;
    private double? _pendingSeek;
    private int _activation;
    private bool _started;
    private CancellationTokenSource? _scanCts, _exportCts;
    private double? _playUntil;
    private string? _lastOutput, _musicPath, _outputFolder;
    private CutMode _mode = CutMode.Lossless;
    private bool _ready, _busy, _syncingSelection;
    private bool _userMute, _look, _dragging, _asking, _loadingFx;
    private CutSegment? _activeSeg;
    private int _partIdx;
    private readonly List<string> _askQueue = [];
    private readonly Region _blur = new(), _pixel = new();
    private RegionBox _blurBox = null!, _pixelBox = null!;
    private double _overlayX = 0.5, _overlayY = 0.88;
    private Extras? _fx;
    private CanvasRenderTarget? _frame, _small;
    private GaussianBlurEffect? _blurFx;
    private ScaleEffect? _pixDown, _pixUp;
    private float _pixelFactor;
    private readonly object _frameLock = new();
    private Windows.Foundation.Point _grab;

    private bool Advanced => _settings.AdvancedMode;
    private nint Hwnd => WinRT.Interop.WindowNative.GetWindowHandle(this);
    private string SaveLabel => _mode == CutMode.Lossless ? "Save a copy" : "Save a copy (exact)";
    private double LocalPos => _mp.PlaybackSession.Position.TotalSeconds;
    private double Pos => _clip is { } c && _partIdx < c.Parts.Count ? c.Parts[_partIdx].Offset + LocalPos : LocalPos;
    private bool IsPlaying => _mp.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;

    public MainWindow(string[] files)
    {
        _incoming.AddRange(files);
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        SystemBackdrop = new Microsoft.UI.Xaml.Media.MicaBackdrop();
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int ww = Math.Min(1360, area.Width - 80), wh = Math.Min(860, area.Height - 80);
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - ww) / 2, area.Y + (area.Height - wh) / 2, ww, wh));
        AppWindow.TitleBar.ButtonBackgroundColor = AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.Title = "zip";
        try { AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "zip.ico")); } catch { }

        Player.SetMediaPlayer(_mp);
        _blurBox = new RegionBox(_blur, OverlayLayer, Windows.UI.Color.FromArgb(255, 0x4C, 0xC2, 0xFF), OnRegionChanged);
        _pixelBox = new RegionBox(_pixel, OverlayLayer, Windows.UI.Color.FromArgb(255, 0xFF, 0x86, 0x45), OnRegionChanged);
        OverlayLayer.Children.Insert(0, _blurBox);
        OverlayLayer.Children.Insert(0, _pixelBox);
        Timeline.Segments = _segs;
        SegmentList.ItemsSource = _segs;
        if ((_outputFolder = _settings.OutputFolder) != null) FolderText.Text = _outputFolder;

        Timeline.SeekRequested += SeekTo;
        Timeline.SelectionChanged += s => { _syncingSelection = true; SegmentList.SelectedItem = s; _syncingSelection = false; LoadFx(s); };
        Timeline.SegmentEdited += UpdateExportState;
        _segs.CollectionChanged += (_, _) => { SegmentsHeader.Text = $"Segments ({_segs.Count})"; UpdateExportState(); };

        var queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        _timer = queue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(33);
        _timer.Tick += (_, _) => Tick();
        _batchTimer = queue.CreateTimer();
        _batchTimer.Interval = TimeSpan.FromMilliseconds(250);
        _batchTimer.IsRepeating = false;
        _batchTimer.Tick += (_, _) => FlushIncoming();
        _mp.PlaybackSession.PlaybackStateChanged += (_, _) => DispatcherQueue.TryEnqueue(OnPlayState);
        _mp.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (_pendingSeek is double p) { _pendingSeek = null; _mp.PlaybackSession.Position = TimeSpan.FromSeconds(p); if (_info != null) ShowPosition(Pos); }
        });
        _mp.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (_clip is { } c && _partIdx < c.Parts.Count - 1) SetPart(_partIdx + 1, 0, true);
        });
        _mp.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(() => Toast(InfoBarSeverity.Warning, "This video can't be previewed, but you can still cut it."));

        _mp.VideoFrameAvailable += (_, _) => OnFrame();
        Player.SizeChanged += (_, _) => { if (_ready) RefreshPreviewEffects(); };
        WireExtras();
        RegisterAccelerators();
        FillFormats();
        _ready = true;
        ApplyMode();
        UpdateExtras();
        Root.Loaded += async (_, _) =>
        {
            await InitFfmpegAsync();
            _started = true;
            FlushIncoming();
        };
        AppWindow.Closing += (_, _) => AppWindow.Hide();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _exportCts?.Cancel(); _scanCts?.Cancel();
            try { _mp.Pause(); } catch { }
            Player.SetMediaPlayer(null);
            var mp = _mp;
            Task.Run(() => { try { mp.Source = null; mp.Dispose(); } catch { } Environment.Exit(0); });
            Task.Run(() => { Thread.Sleep(3000); Environment.Exit(0); });
        };
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsIconic(nint hwnd);

    private void BringToFront()
    {
        AppWindow.Show();
        if (IsIconic(Hwnd)) (AppWindow.Presenter as OverlappedPresenter)?.Restore();
        Activate();
        SetForegroundWindow(Hwnd);
    }

    public void Receive(string[] paths)
    {
        BringToFront();
        _incoming.AddRange(paths);
        _batchTimer.Stop();
        _batchTimer.Start();
    }

    private void FlushIncoming()
    {
        if (!_started || _incoming.Count == 0) return;
        var files = _incoming.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).Order(NaturalOrder).ToList();
        _incoming.Clear();
        RequestOpen(files);
    }

    private async Task InitFfmpegAsync()
    {
        if (!await Task.Run(() => _ff.Locate(_settings.FfmpegPath)))
        {
            var dlg = new ContentDialog
            {
                XamlRoot = Root.XamlRoot, Title = "FFmpeg not found",
                Content = "zip needs FFmpeg to cut videos. You can install it by running:\n\n    winget install Gyan.FFmpeg\n\nor choose an existing ffmpeg.exe.",
                PrimaryButtonText = "Locate ffmpeg.exe…", CloseButtonText = "Later", DefaultButton = ContentDialogButton.Primary
            };
            if (await dlg.ShowAsync() == ContentDialogResult.Primary) await PickFfmpegAsync();
        }
        if (!_ff.Available) { HwSwitch.IsEnabled = false; return; }
        await _ff.DetectEncodersAsync();
        HwSwitch.IsEnabled = HwSwitch.IsOn = _ff.HasHardwareEncoder;
    }

    private async Task PickFfmpegAsync()
    {
        var f = await Pick(new FileOpenPicker(), ".exe");
        if (f == null) return;
        _settings.FfmpegPath = f.Path; _settings.Save();
        if (_ff.Locate(f.Path)) { await _ff.DetectEncodersAsync(); HwSwitch.IsEnabled = _ff.HasHardwareEncoder; }
    }

    private Task<StorageFile?> Pick(FileOpenPicker p, params string[] exts)
    {
        WinRT.Interop.InitializeWithWindow.Initialize(p, Hwnd);
        foreach (var e in exts) p.FileTypeFilter.Add(e);
        return p.PickSingleFileAsync().AsTask()!;
    }

    private void ApplyMode()
    {
        var adv = Advanced;
        var v = adv ? Visibility.Visible : Visibility.Collapsed;
        AdvancedCommands.Visibility = Inspector.Visibility = FrameControls.Visibility = ZoomPanel.Visibility = v;
        SimpleSave.Visibility = adv || _info == null ? Visibility.Collapsed : Visibility.Visible;
        DeleteButton.Visibility = _info == null || _clip?.IsProject == true ? Visibility.Collapsed : Visibility.Visible;
        InspectorColumn.Width = adv ? GridLength.Auto : new GridLength(0);
        Timeline.Compact = !adv;
        Timeline.ShowKeyframes = adv && KeyframesToggle.IsChecked == true;
        if (!adv)
        {
            Timeline.Zoom = 1;
            if (_segs.Count > 1)
            {
                var keep = Timeline.Selected ?? _segs[0];
                for (int i = _segs.Count - 1; i >= 0; i--) if (_segs[i] != keep) _segs.RemoveAt(i);
                Timeline.Selected = keep;
            }
            SimpleFast.IsChecked = _mode == CutMode.Lossless; SimpleExact.IsChecked = _mode == CutMode.FrameAccurate;
            Timeline.SnapToKeyframes = false;
            RefreshPreviewEffects();
            UpdateExportState();
        }
        else
        {
            ModeBar.SelectedItem = _mode == CutMode.Lossless ? ModeLossless : ModeExact;
            UpdateExtras();
        }
    }

    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        var adv = new ToggleSwitch { IsOn = _settings.AdvancedMode, OnContent = "On", OffContent = "Off", Header = "Advanced mode" };
        var desc = new TextBlock
        {
            Text = "Adds multiple segments, a keyframe timeline and export extras.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"]
        };
        var ffPath = new TextBox { IsReadOnly = true, Text = _ff.FfmpegPath ?? "Not found", Header = "FFmpeg" };
        var browse = new Button { Content = "Browse…", VerticalAlignment = VerticalAlignment.Bottom };
        browse.Click += async (_, _) => { await PickFfmpegAsync(); ffPath.Text = _ff.FfmpegPath ?? "Not found"; };
        var row = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
        Grid.SetColumn(browse, 1);
        row.Children.Add(ffPath); row.Children.Add(browse);
        var modes = new TextBlock { Text = "Fast: instant and lossless, but cuts snap to keyframes.\nExact: re-encodes for frame-accurate cuts.", TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Style = desc.Style };
        var panel = new StackPanel { Spacing = 14, MinWidth = 420, Children = { adv, desc, row, modes } };
        await new ContentDialog { XamlRoot = Root.XamlRoot, Title = "Settings", Content = panel, PrimaryButtonText = "Done", DefaultButton = ContentDialogButton.Primary }.ShowAsync();
        if (adv.IsOn != _settings.AdvancedMode) { _settings.AdvancedMode = adv.IsOn; _settings.Save(); ApplyMode(); }
    }

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        foreach (var ext in MediaExts) picker.FileTypeFilter.Add(ext);
        var files = await picker.PickMultipleFilesAsync();
        if (files.Count > 0) RequestOpen(files.Select(f => f.Path));
    }

    private static bool HasFiles(DragEventArgs e) => e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems);

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        if (!HasFiles(e)) return;
        e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy; e.DragUIOverride.Caption = "Open";
    }

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        if (!HasFiles(e)) return;
        RequestOpen((await e.DataView.GetStorageItemsAsync()).OfType<StorageFile>().Select(f => f.Path));
    }

    private async void RequestOpen(IEnumerable<string> paths)
    {
        var files = paths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).Order(NaturalOrder).ToList();
        if (files.Count == 0) return;
        if (_clip == null || Tabs.TabItems.Count == 0) { OpenFiles(files); return; }
        if (files.All(f => FindTab(f) != null)) { OpenFiles(files); return; }
        if (_asking) { _askQueue.AddRange(files); return; }

        _asking = true;
        BringToFront();
        try
        {
            var name = files.Count == 1 ? Path.GetFileName(files[0]) : $"{files.Count} videos";
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot, Title = "Open " + name,
                Content = $"Open in a new tab, or add to {Path.GetFileName(_clip.Path)} as one project?",
                PrimaryButtonText = "New tab", SecondaryButtonText = "Add to project", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary
            };
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary) OpenFiles(files);
            else if (result == ContentDialogResult.Secondary) await AddToProjectAsync(files);
        }
        finally { _asking = false; }

        if (_askQueue.Count > 0) { var more = _askQueue.ToList(); _askQueue.Clear(); RequestOpen(more); }
    }

    private IEnumerable<TabViewItem> TabList => Tabs.TabItems.Cast<TabViewItem>();

    private TabViewItem? FindTab(string path) => TabList.FirstOrDefault(t => string.Equals(((Clip)t.Tag).Path, path, StringComparison.OrdinalIgnoreCase));

    private void OpenFiles(IEnumerable<string> files)
    {
        TabViewItem? first = null;
        foreach (var path in files)
        {
            var tab = FindTab(path);
            if (tab == null)
            {
                tab = new TabViewItem { Header = Path.GetFileName(path), Tag = new Clip(path) };
                ToolTipService.SetToolTip(tab, path);
                Tabs.TabItems.Add(tab);
            }
            first ??= tab;
        }
        Tabs.Visibility = Tabs.TabItems.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (first == null) return;
        Tabs.SelectedItem = first;
        _ = ActivateAsync((Clip)first.Tag);
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Tabs.SelectedItem is TabViewItem { Tag: Clip clip }) _ = ActivateAsync(clip);
        DispatcherQueue.TryEnqueue(Defocus);
    }

    private void Tabs_TabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args) => RemoveTab((TabViewItem)args.Tab);

    private void RemoveTab(TabViewItem tab)
    {
        Tabs.TabItems.Remove(tab);
        Tabs.Visibility = Tabs.TabItems.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (Tabs.TabItems.Count == 0) { CloseAll(); return; }
        var selected = Tabs.SelectedItem as TabViewItem ?? TabList.First();
        Tabs.SelectedItem = selected;
        _ = ActivateAsync((Clip)selected.Tag);
    }

    private void CloseAll()
    {
        _activation++;
        _scanCts?.Cancel();
        _clip = null; _info = null; _keyframes = []; _prevFile = _nextFile = null;
        DisposeSource();
        _segs.Clear();
        Timeline.Keyframes = []; Timeline.Selected = null; Timeline.Position = 0;
        EmptyState.Visibility = Visibility.Visible;
        ProjectCard.Visibility = Visibility.Collapsed;
        _partIdx = 0;
        TitleText.Text = AppWindow.Title = "zip";
        TimeText.Text = "00:00:00.000 / 00:00:00.000";
        PrevEdge.Visibility = NextEdge.Visibility = Visibility.Collapsed;
        ApplyMode();
    }

    private void DisposeSource()
    {
        var old = _mp.Source as IDisposable;
        _mp.Source = null;
        old?.Dispose();
    }

    private void SaveState()
    {
        if (_clip == null) return;
        _clip.Segments = _segs.ToList();
        _clip.Selected = Timeline.Selected;
        _clip.Keyframes = _keyframes;
        _clip.Position = Pos;
    }

    private async Task ActivateAsync(Clip clip)
    {
        if (clip == _clip) return;
        SaveState();
        _clip = clip;
        int token = ++_activation;
        _scanCts?.Cancel();
        _mp.Pause();
        _playUntil = null;
        try
        {
            if (!_ff.Available) { await InitFfmpegAsync(); if (!_ff.Available) return; }
            bool fresh = clip.Info == null;
            var info = fresh ? await ProbeAllAsync(clip) : clip.Info!;
            if (token != _activation) return;
            _info = info;

            var (idx, local) = clip.Locate(clip.Position);
            _partIdx = idx;
            var old = _mp.Source as IDisposable;
            _pendingSeek = local;
            _mp.Source = MediaSource.CreateFromStorageFile(await StorageFile.GetFileFromPathAsync(clip.Parts[idx].Path));
            old?.Dispose();
            if (token != _activation) return;

            EmptyState.Visibility = Visibility.Collapsed;
            Notice.IsOpen = false;
            Timeline.Duration = info.Duration; Timeline.Fps = info.Fps; Timeline.Zoom = 1; ZoomSlider.Value = 1;
            _segs.Clear();
            if (fresh) clip.Segments = [new CutSegment(0, info.Duration)];
            foreach (var seg in clip.Segments) _segs.Add(seg);
            Timeline.Selected = clip.Selected ?? _segs.FirstOrDefault();
            _keyframes = clip.Keyframes; Timeline.Keyframes = _keyframes;
            LoadFx(Timeline.Selected);
            ShowPosition(clip.Position);
            ShowClipTitle(clip);
            ApplyMode();
            if (clip.Parts.Any(p => p.Keyframes.Length == 0)) _ = ScanKeyframesAsync(clip);
            _ = UpdateNavAsync(clip);
            Defocus();
        }
        catch (Exception ex)
        {
            if (token != _activation) return;
            var tab = TabList.FirstOrDefault(t => t.Tag == clip);
            if (tab != null) RemoveTab(tab);
            await ShowError("Couldn't open that file", ex.Message);
        }
    }

    private async Task ScanKeyframesAsync(Clip clip)
    {
        var cts = _scanCts = new CancellationTokenSource();
        try
        {
            foreach (var part in clip.Parts.ToList())
            {
                if (part.Keyframes.Length > 0) continue;
                part.Keyframes = await _ff.KeyframesAsync(part.Path, cts.Token);
                if (!clip.Parts.Contains(part)) continue;
                clip.Relayout();
                if (_clip != clip) return;
                _keyframes = clip.Keyframes; Timeline.Keyframes = _keyframes;
            }
        }
        catch { }
    }

    private async Task<MediaInfo> ProbeAllAsync(Clip clip)
    {
        foreach (var part in clip.Parts.Where(p => p.Info == null).ToList()) part.Info = await _ff.ProbeAsync(part.Path);
        return clip.Relayout();
    }

    private void SetPart(int idx, double local, bool play)
    {
        if (_clip == null) return;
        _partIdx = idx;
        var old = _mp.Source as IDisposable;
        _pendingSeek = local;
        _mp.Source = MediaSource.CreateFromUri(new Uri(_clip.Parts[idx].Path));
        old?.Dispose();
        if (play) _mp.Play();
    }

    private void ShowClipTitle(Clip clip)
    {
        var name = Path.GetFileName(clip.Path) + (clip.IsProject ? $" +{clip.Parts.Count - 1}" : "");
        TitleText.Text = name;
        AppWindow.Title = name + " - zip";
        if (TabList.FirstOrDefault(t => t.Tag == clip) is { } tab) tab.Header = name;
        DeleteButton.Visibility = clip.IsProject ? Visibility.Collapsed : Visibility.Visible;
        RebuildProject(clip);
    }

    private void RebuildProject(Clip clip)
    {
        ProjectCard.Visibility = clip.IsProject ? Visibility.Visible : Visibility.Collapsed;
        ProjectList.Children.Clear();
        for (int i = 0; i < clip.Parts.Count; i++)
        {
            var part = clip.Parts[i];
            var row = new Grid { ColumnSpacing = 4, Padding = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            for (int c = 0; c < 3; c++) row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = Path.GetFileName(part.Path), TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = Fmt.Time(part.Duration, false), Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], Opacity = 0.7 });
            row.Children.Add(text);
            Button B(string glyph, int col, string tip, bool enabled, Action act)
            {
                var b = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 12 }, Style = (Style)Application.Current.Resources["SubtleButtonStyle"], IsEnabled = enabled };
                ToolTipService.SetToolTip(b, tip);
                b.Click += (_, _) => act();
                Grid.SetColumn(b, col); row.Children.Add(b);
                return b;
            }
            int at = i;
            B("\uE70E", 1, "Move up", i > 0, () => MovePart(clip, at, -1));
            B("\uE70D", 2, "Move down", i < clip.Parts.Count - 1, () => MovePart(clip, at, 1));
            B("\uE74D", 3, "Remove from project", true, () => RemovePart(clip, part));
            ProjectList.Children.Add(row);
        }
    }

    private async Task AddToProjectAsync(IReadOnlyList<string> files)
    {
        if (_clip is not { } clip || _info == null) return;
        if (_busy) { Toast(InfoBarSeverity.Warning, "Wait for the export to finish first"); return; }
        double old = clip.Total;
        var added = new List<Part>();
        foreach (var f in files)
        {
            var part = new Part(f);
            try { part.Info = await _ff.ProbeAsync(f); }
            catch (Exception ex) { await ShowError("Couldn't add " + Path.GetFileName(f), ex.Message); continue; }
            if (_clip != clip) return;
            added.Add(part);
        }
        if (added.Count == 0) return;
        clip.Parts.AddRange(added);
        _info = clip.Relayout();
        foreach (var seg in _segs.Where(s => s.End >= old - 0.01)) seg.End = _info.Duration;
        Timeline.Duration = _info.Duration;
        _keyframes = clip.Keyframes; Timeline.Keyframes = _keyframes;
        Timeline.Redraw();
        ShowClipTitle(clip);
        ShowPosition(Pos);
        UpdateExtras();
        _ = ScanKeyframesAsync(clip);
        Toast(InfoBarSeverity.Success, $"Added to project. {clip.Parts.Count} videos, {Fmt.Time(clip.Total, false)}");
    }

    private void MovePart(Clip clip, int index, int dir)
    {
        (clip.Parts[index], clip.Parts[index + dir]) = (clip.Parts[index + dir], clip.Parts[index]);
        ProjectChanged(clip);
    }

    private void RemovePart(Clip clip, Part part)
    {
        if (clip.Parts.Count < 2) return;
        clip.Parts.Remove(part);
        ProjectChanged(clip);
    }

    private void ProjectChanged(Clip clip)
    {
        _info = clip.Relayout();
        _segs.Clear();
        _segs.Add(new CutSegment(0, _info.Duration));
        Timeline.Selected = _segs[0];
        LoadFx(_segs[0]);
        Timeline.Duration = _info.Duration;
        _keyframes = clip.Keyframes; Timeline.Keyframes = _keyframes;
        _mp.Pause();
        SetPart(0, 0, false);
        ShowClipTitle(clip);
        ShowPosition(0);
        UpdateExtras();
    }

    private async Task UpdateNavAsync(Clip clip)
    {
        var (prev, next) = await Task.Run(() => Neighbors(clip.Path));
        if (_clip != clip) return;
        _prevFile = prev; _nextFile = next;
        PrevEdge.Visibility = prev != null ? Visibility.Visible : Visibility.Collapsed;
        NextEdge.Visibility = next != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private static (string? prev, string? next) Neighbors(string path)
    {
        try
        {
            var files = Directory.EnumerateFiles(Path.GetDirectoryName(path)!)
                .Where(f => MediaExts.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)).Order(NaturalOrder).ToList();
            int i = files.FindIndex(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));
            return i < 0 ? (null, null) : (i > 0 ? files[i - 1] : null, i < files.Count - 1 ? files[i + 1] : null);
        }
        catch { return (null, null); }
    }

    private void Navigate(string? target)
    {
        if (target == null || _clip == null) return;
        if (FindTab(target) is { } open) { Tabs.SelectedItem = open; _ = ActivateAsync((Clip)open.Tag); return; }
        var tab = TabList.First(t => t.Tag == _clip);
        var clip = new Clip(target);
        tab.Tag = clip; tab.Header = Path.GetFileName(target);
        ToolTipService.SetToolTip(tab, target);
        _clip = null;
        _ = ActivateAsync(clip);
    }

    private void Prev_Click(object s, RoutedEventArgs e) { Navigate(_prevFile); Defocus(); }
    private void Next_Click(object s, RoutedEventArgs e) { Navigate(_nextFile); Defocus(); }
    private void Edge_PointerEntered(object s, PointerRoutedEventArgs e) => ((Grid)s).Children[0].Opacity = 1;
    private void Edge_PointerExited(object s, PointerRoutedEventArgs e) => ((Grid)s).Children[0].Opacity = 0;

    private async void Delete_Click(object s, RoutedEventArgs e)
    {
        if (_clip == null) return;
        if (_busy) { Toast(InfoBarSeverity.Warning, "Wait for the export to finish first"); return; }
        var clip = _clip;
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = "Delete this video?", Content = $"{Path.GetFileName(clip.Path)} will be moved to the Recycle Bin.",
            PrimaryButtonText = "Delete", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) { Defocus(); return; }

        var fallback = _nextFile ?? _prevFile;
        _scanCts?.Cancel();
        DisposeSource();
        try { await Task.Run(() => FileSystem.DeleteFile(clip.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin)); }
        catch (Exception ex)
        {
            await ShowError("Couldn't delete that file", ex.Message);
            _clip = null;
            _ = ActivateAsync(clip);
            return;
        }
        RemoveTab(TabList.First(t => t.Tag == clip));
        if (Tabs.TabItems.Count == 0 && fallback != null) OpenFiles([fallback]);
    }
    private void OnPlayState()
    {
        PlayIcon.Glyph = IsPlaying ? "" : "";
        if (IsPlaying) _timer.Start(); else { _timer.Stop(); Tick(); }
    }

    private void Tick()
    {
        if (_info == null) return;
        double pos = Pos;
        if (IsPlaying && _playUntil is double until && pos >= until - 0.02)
        {
            _mp.Pause(); _playUntil = null; SeekTo(until); pos = until;
        }
        ShowPosition(pos);
    }

    private void ShowPosition(double t)
    {
        Timeline.Position = t;
        TimeText.Text = $"{Fmt.Time(t)} / {Fmt.Time(_info!.Duration, false)}";
        if (Advanced && _info != null && _segs.LastOrDefault(s => t >= s.Start && t <= s.End) != _activeSeg) RefreshPreviewEffects();
        UpdateFade(t);
        if (_look && !IsPlaying) LookCanvas.Invalidate();
    }

    private void UpdateFade(double t)
    {
        double o = 0;
        if (Advanced && _fx is { HasFade: true } f && (_segs.FirstOrDefault(s => t >= s.Start && t <= s.End) ?? CurrentSeg) is { } seg)
        {
            double sp = f.HasSpeed ? f.Speed : 1, at = (t - seg.Start) / sp, dur = seg.Length / sp;
            if (f.FadeIn > 0) o = Math.Max(o, 1 - at / f.FadeIn);
            if (f.FadeOut > 0) o = Math.Max(o, 1 - (dur - at) / f.FadeOut);
        }
        FadeShade.Opacity = Math.Clamp(o, 0, 1);
    }

    private void SeekTo(double t)
    {
        if (_info == null) return;
        t = Math.Clamp(t, 0, _info.Duration);
        var (idx, local) = _clip is { } c ? c.Locate(t) : (0, t);
        if (idx != _partIdx) SetPart(idx, local, IsPlaying);
        else _mp.PlaybackSession.Position = TimeSpan.FromSeconds(local);
        ShowPosition(t);
    }

    private void TogglePlay()
    {
        if (_info == null) return;
        if (IsPlaying) { _mp.Pause(); return; }
        _playUntil = null;
        if (!Advanced && Timeline.Selected is { } s && (s.Start > 0.01 || s.End < _info.Duration - 0.01))
        {
            if (Pos < s.Start || Pos >= s.End - 0.05) SeekTo(s.Start);
            _playUntil = s.End;
        }
        else if (Pos >= _info.Duration - 0.05) SeekTo(0);
        _mp.Play();
    }

    private void Step(int frames)
    {
        if (_info == null) return;
        _mp.Pause(); _playUntil = null;
        SeekTo(Math.Max(0, (Math.Round(Pos * _info.Fps) + frames) / _info.Fps + 0.0005));
    }

    private void JumpKey(int dir)
    {
        if (_info == null || _keyframes.Length == 0) return;
        double p = Pos;
        double? t = dir > 0 ? _keyframes.Cast<double?>().FirstOrDefault(k => k > p + 0.01) : _keyframes.Cast<double?>().LastOrDefault(k => k < p - 0.01);
        SeekTo(t ?? (dir > 0 ? _info.Duration : 0));
    }

    private void Play_Click(object s, RoutedEventArgs e) { TogglePlay(); Defocus(); }
    private void StepBack_Click(object s, RoutedEventArgs e) { Step(-1); Defocus(); }
    private void StepFwd_Click(object s, RoutedEventArgs e) { Step(1); Defocus(); }
    private void PrevKey_Click(object s, RoutedEventArgs e) { JumpKey(-1); Defocus(); }
    private void NextKey_Click(object s, RoutedEventArgs e) { JumpKey(1); Defocus(); }
    private void Video_PointerPressed(object s, PointerRoutedEventArgs e) => Defocus();
    private void Video_DoubleTapped(object s, DoubleTappedRoutedEventArgs e) =>
        AppWindow.SetPresenter(AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen ? AppWindowPresenterKind.Default : AppWindowPresenterKind.FullScreen);
    private void Defocus() => VideoHost.Focus(FocusState.Programmatic);

    private void Volume_ValueChanged(object s, RangeBaseValueChangedEventArgs e)
    {
        if (!_ready) return;
        _mp.Volume = e.NewValue / 100; _userMute = e.NewValue <= 0; ApplyMute();
        MuteIcon.Glyph = e.NewValue <= 0 ? "" : "";
    }
    private void Mute_Click(object s, RoutedEventArgs e)
    {
        _userMute = !_userMute; ApplyMute();
        MuteIcon.Glyph = _userMute ? "" : "";
        Defocus();
    }
    private void ApplyMute() => _mp.IsMuted = _userMute || (Advanced && _fx?.Mute == true);
    private void Zoom_ValueChanged(object s, RangeBaseValueChangedEventArgs e) { if (_ready) Timeline.Zoom = e.NewValue; }

    private CutSegment? CurrentSeg => Timeline.Selected ?? _segs.FirstOrDefault();
    private double SnapT(double t) => _info == null ? t : Math.Round(t * _info.Fps) / _info.Fps;

    private void SetIn_Click(object s, RoutedEventArgs e) { SetIn(); Defocus(); }
    private void SetOut_Click(object s, RoutedEventArgs e) { SetOut(); Defocus(); }
    private void AddSegment_Click(object s, RoutedEventArgs e) { AddSegment(); Defocus(); }
    private void Split_Click(object s, RoutedEventArgs e) { Split(); Defocus(); }
    private void PlaySegment_Click(object s, RoutedEventArgs e) { PlaySegment(); Defocus(); }
    private async void Snapshot_Click(object s, RoutedEventArgs e) { await SnapshotAsync(); Defocus(); }

    private void SetIn() => SetEdge(true);
    private void SetOut() => SetEdge(false);
    private void SetEdge(bool start)
    {
        if (_info == null) return;
        var seg = CurrentSeg; if (seg == null) { AddSegment(); return; }
        var t = SnapT(Pos);
        if (start ? t < seg.End - 0.02 : t > seg.Start + 0.02) { if (start) seg.Start = t; else seg.End = t; }
        else Toast(InfoBarSeverity.Warning, start ? "Start must be before the end" : "End must be after the start");
    }
    private void AddSegment()
    {
        if (_info == null || !Advanced) return;
        double s = SnapT(Pos), e = Math.Min(_info.Duration, s + Math.Max(1, _info.Duration * 0.05));
        if (e - s < 0.05) s = Math.Max(0, e - 1);
        var seg = new CutSegment(s, e); _segs.Add(seg); Timeline.Selected = seg;
    }
    private void Split()
    {
        if (_info == null || !Advanced) return;
        double t = SnapT(Pos);
        var seg = _segs.LastOrDefault(x => t > x.Start + 0.05 && t < x.End - 0.05);
        if (seg == null) { Toast(InfoBarSeverity.Informational, "Move the playhead inside a segment to split it"); return; }
        var right = new CutSegment(t, seg.End) { Fx = seg.Fx?.Clone() }; seg.End = t;
        _segs.Insert(_segs.IndexOf(seg) + 1, right); Timeline.Selected = right;
    }
    private void PlaySegment()
    {
        if (_info == null || CurrentSeg is not { } seg) return;
        SeekTo(seg.Start); _playUntil = seg.End; _mp.Play();
    }

    private void SegmentList_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        if (!_syncingSelection && SegmentList.SelectedItem is CutSegment c) Timeline.Selected = c;
    }
    private void SegmentList_DoubleTapped(object s, DoubleTappedRoutedEventArgs e) { if (SegmentList.SelectedItem is CutSegment c) SeekTo(c.Start); }
    private void DeleteSegment_Click(object s, RoutedEventArgs e)
    {
        if (((FrameworkElement)s).DataContext is not CutSegment c) return;
        _segs.Remove(c);
        if (Timeline.Selected == c) Timeline.Selected = _segs.FirstOrDefault();
        Timeline.Redraw();
    }

    private async Task SnapshotAsync()
    {
        if (_info == null || !_ff.Available) return;
        try
        {
            var (idx, local) = _clip is { } c ? c.Locate(Pos) : (0, Pos);
            var src = _clip?.Parts[idx].Path ?? _info.Path;
            var p = await _ff.SnapshotAsync(src, local, _outputFolder ?? Path.GetDirectoryName(src)!);
            ShowResult("Snapshot saved", Path.GetFileName(p), p);
        }
        catch (Exception ex) { await ShowError("Snapshot failed", ex.Message); }
    }

    private void KeyframesToggle_Click(object s, RoutedEventArgs e) { Timeline.ShowKeyframes = KeyframesToggle.IsChecked == true; Defocus(); }

    private void SimpleMode_Click(object s, RoutedEventArgs e)
    {
        _mode = SimpleExact.IsChecked ? CutMode.FrameAccurate : CutMode.Lossless;
        SimpleSaveText.Text = SaveLabel;
        UpdateExportState();
    }

    private void ModeBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (!_ready) return;
        _mode = sender.SelectedItem == ModeExact ? CutMode.FrameAccurate : CutMode.Lossless;
        UpdateExtras();
    }

    private ExportOptions BuildOptions(Extras? extras = null)
    {
        var o = BuildBaseOptions(extras);
        if (_clip is { IsProject: true, Info: { } f } c && !c.Compatible)
        {
            o.Mode = CutMode.FrameAccurate;
            o.FitWidth = f.Width; o.FitHeight = f.Height; o.FitFps = f.Fps;
        }
        return o;
    }

    private ExportOptions BuildBaseOptions(Extras? extras)
    {
        if (!Advanced)
            return new ExportOptions { Mode = _mode, Kind = OutputKind.Video, Codec = VideoCodecChoice.MatchSource, Hardware = _ff.HasHardwareEncoder, Quality = 18, OutputFolder = _outputFolder };

        var kind = (OutputKind)Math.Max(0, KindBox.SelectedIndex);
        var o = new ExportOptions
        {
            Mode = _mode, Kind = kind, Merge = MergeSwitch.IsOn, OutputFolder = _outputFolder,
            Codec = (VideoCodecChoice)Math.Max(0, CodecBox.SelectedIndex), Hardware = HwSwitch.IsOn && HwSwitch.IsEnabled, Quality = (int)QualitySlider.Value,
            Extras = extras ?? ReadExtras()
        };
        var fmt = (FormatBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "same";
        if (kind == OutputKind.Video) o.VideoContainer = fmt; else if (kind == OutputKind.Audio) o.AudioFormat = fmt;
        return o;
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_info == null || _busy || !_ff.Available) return;
        var segs = Advanced ? _segs.ToList() : [CurrentSeg is { } c0 ? new CutSegment(c0.Start, c0.End) : new CutSegment(0, _info.Duration)];
        if (segs.Count == 0) { Toast(InfoBarSeverity.Warning, "Add a segment to export"); return; }
        var opts = BuildOptions();

        _busy = true; _exportCts = new CancellationTokenSource();
        SetBusy(true);
        var prog = new Progress<(double f, string t)>(p => { ExportProgress.Value = p.f; ExportStatus.Text = p.t; SimpleSaveText.Text = $"Saving… {p.f:P0}"; });
        try
        {
            var sources = _clip!.Parts.Select(p => (p.Info!, p.Offset)).ToList();
            var r = await _ff.ExportAsync(sources, segs, opts, prog, _exportCts.Token);
            if (r.Cancelled) Toast(InfoBarSeverity.Informational, "Export canceled");
            else if (r.Error != null) await ShowError("Export failed", r.Error);
            else ShowResult(r.Files.Count == 1 ? "Saved" : $"Saved {r.Files.Count} files", string.Join(", ", r.Files.Select(Path.GetFileName)), r.Files[0]);
        }
        catch (Exception ex) { await ShowError("Export failed", ex.Message); }
        finally { _busy = false; SetBusy(false); }
    }

    private void SetBusy(bool busy)
    {
        var v = busy ? Visibility.Visible : Visibility.Collapsed;
        ExportProgress.Visibility = ExportStatus.Visibility = CancelButton.Visibility = v;
        ExportProgress.Value = 0; ExportStatus.Text = "Starting…";
        ExportButton.IsEnabled = !busy && _info != null;
        if (!busy) SimpleSaveText.Text = SaveLabel;
    }

    private void Cancel_Click(object s, RoutedEventArgs e) => _exportCts?.Cancel();

    private void UpdateExportState()
    {
        ExportButton.IsEnabled = _info != null && !_busy && _segs.Count > 0;
        if (_info == null || _segs.Count == 0) return;
        var total = Fmt.Time(_segs.Sum(x => x.Length), false);
        ExportButtonText.Text = _segs.Count > 1 ? $"Export {_segs.Count} segments ({total})" : $"Export ({total})";
    }

    private async void PickFolder_Click(object s, RoutedEventArgs e)
    {
        var p = new FolderPicker(); WinRT.Interop.InitializeWithWindow.Initialize(p, Hwnd); p.FileTypeFilter.Add("*");
        var f = await p.PickSingleFolderAsync();
        if (f != null) SetFolder(f.Path, f.Path);
    }
    private void ClearFolder_Click(object s, RoutedEventArgs e) => SetFolder(null, "Saving next to the source");
    private void SetFolder(string? folder, string text)
    {
        _outputFolder = _settings.OutputFolder = folder; _settings.Save(); FolderText.Text = text;
    }

    private void Toast(InfoBarSeverity sev, string msg)
    {
        Notice.Severity = sev; Notice.Title = msg; Notice.Message = ""; NoticeAction.Visibility = Visibility.Collapsed; Notice.IsOpen = true;
    }
    private void ShowResult(string title, string msg, string path)
    {
        _lastOutput = path;
        Notice.Severity = InfoBarSeverity.Success; Notice.Title = title; Notice.Message = msg;
        NoticeAction.Visibility = Visibility.Visible; Notice.IsOpen = true;
    }
    private void NoticeAction_Click(object s, RoutedEventArgs e)
    {
        if (_lastOutput != null && File.Exists(_lastOutput)) Process.Start("explorer.exe", $"/select,\"{_lastOutput}\"");
    }
    private async Task ShowError(string title, string message)
    {
        var tb = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 12 };
        await new ContentDialog { XamlRoot = Root.XamlRoot, Title = title, Content = new ScrollViewer { Content = tb, MaxHeight = 360 }, CloseButtonText = "Close" }.ShowAsync();
    }

    private void FillFormats()
    {
        (string, string)[] items = KindBox.SelectedIndex switch
        {
            1 => [("MP3", "mp3"), ("AAC (.m4a)", "m4a"), ("FLAC", "flac"), ("WAV", "wav")],
            2 => [("GIF", "gif")],
            _ => [("Same as source", "same"), ("MP4", "mp4"), ("MKV", "mkv"), ("MOV", "mov")],
        };
        FormatBox.Items.Clear();
        foreach (var (n, t) in items) FormatBox.Items.Add(new ComboBoxItem { Content = n, Tag = t });
        FormatBox.SelectedIndex = 0;
    }

    private void Kind_SelectionChanged(object s, SelectionChangedEventArgs e) { if (!_ready) return; FillFormats(); UpdateExtras(); }

    private static string QualityLabel(int q) => q <= 17 ? $"CRF {q}: near-transparent, large files" : q <= 22 ? $"CRF {q}: high quality" : q <= 26 ? $"CRF {q}: balanced" : $"CRF {q}: small files";

    private void WireExtras()
    {
        foreach (RangeBase x in new[] { BlurStrength, PixelStrength, SpeedSlider, BrightSlider, ContrastSlider, SatSlider, FadeInSlider, FadeOutSlider, ExportVolume, MusicVolume, OverlaySize, QualitySlider })
            x.ValueChanged += (_, _) => UpdateExtras();
        OverlayText.TextChanged += (_, _) => UpdateExtras();
        foreach (var c in new[] { RotateBox, CodecBox, FormatBox }) c.SelectionChanged += (_, _) => UpdateExtras();
        OverlayColor.ColorChanged += (_, _) => UpdateExtras();
        foreach (var t in new[] { BlurOn, BlurFull, PixelOn, PixelFull, GraySwitch, MuteSwitch, NormalizeSwitch, MergeSwitch, HwSwitch }) t.Toggled += (_, _) => UpdateExtras();
        foreach (var t in new ToggleButton[] { FlipH, FlipV, OverlayBox, ReplaceAudio }) { t.Checked += (_, _) => UpdateExtras(); t.Unchecked += (_, _) => UpdateExtras(); }
    }

    private Extras ReadExtras() => new()
    {
        OverlayText = OverlayText.Text, OverlayX = _overlayX, OverlayY = _overlayY,
        OverlaySizePercent = OverlaySize.Value, OverlayColor = $"{OverlayColor.Color.R:X2}{OverlayColor.Color.G:X2}{OverlayColor.Color.B:X2}",
        OverlayBox = OverlayBox.IsChecked == true,
        Blur = SyncRegion(_blur, BlurOn, BlurFull, BlurStrength).Clone(), Pixelate = SyncRegion(_pixel, PixelOn, PixelFull, PixelStrength).Clone(),
        Speed = SpeedSlider.Value, Brightness = BrightSlider.Value, Contrast = ContrastSlider.Value, Saturation = SatSlider.Value,
        Grayscale = GraySwitch.IsOn, Rotate = Math.Max(0, RotateBox.SelectedIndex) * 90, FlipH = FlipH.IsChecked == true, FlipV = FlipV.IsChecked == true,
        FadeIn = FadeInSlider.Value, FadeOut = FadeOutSlider.Value, Mute = MuteSwitch.IsOn, Volume = ExportVolume.Value,
        Normalize = NormalizeSwitch.IsOn, MusicPath = _musicPath, MusicVolume = MusicVolume.Value, ReplaceAudio = ReplaceAudio.IsChecked == true,
    };

    private static Region SyncRegion(Region r, ToggleSwitch on, ToggleSwitch full, Slider strength)
    {
        r.On = on.IsOn; r.Full = full.IsOn; r.Strength = strength.Value;
        return r;
    }

    private static Windows.UI.Color ParseColor(string hex) =>
        Windows.UI.Color.FromArgb(255, Convert.ToByte(hex[0..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16));

    private void LoadFx(CutSegment? seg)
    {
        var x = seg?.Fx ?? new Extras();
        bool was = _ready;
        _ready = false;
        _loadingFx = true;
        try
        {
            OverlayText.Text = x.OverlayText ?? ""; _overlayX = x.OverlayX; _overlayY = x.OverlayY;
            OverlayColor.Color = ParseColor(x.OverlayColor); OverlaySize.Value = x.OverlaySizePercent; OverlayBox.IsChecked = x.OverlayBox;
            foreach (var (r, src, on, full, str) in new[] { (_blur, x.Blur, BlurOn, BlurFull, BlurStrength), (_pixel, x.Pixelate, PixelOn, PixelFull, PixelStrength) })
            {
                (r.X, r.Y, r.W, r.H) = (src.X, src.Y, src.W, src.H);
                on.IsOn = src.On; full.IsOn = src.Full; str.Value = src.Strength;
            }
            SpeedSlider.Value = x.Speed; BrightSlider.Value = x.Brightness; ContrastSlider.Value = x.Contrast; SatSlider.Value = x.Saturation; GraySwitch.IsOn = x.Grayscale;
            RotateBox.SelectedIndex = x.Rotate / 90; FlipH.IsChecked = x.FlipH; FlipV.IsChecked = x.FlipV;
            FadeInSlider.Value = x.FadeIn; FadeOutSlider.Value = x.FadeOut;
            MuteSwitch.IsOn = x.Mute; ExportVolume.Value = x.Volume; NormalizeSwitch.IsOn = x.Normalize;
            _musicPath = x.MusicPath; MusicVolume.Value = x.MusicVolume; ReplaceAudio.IsChecked = x.ReplaceAudio;
        }
        finally { _loadingFx = false; _ready = was; }
        if (_ready) UpdateExtras();
    }

    private Extras? FxAt(double t)
    {
        var seg = _segs.LastOrDefault(s => t >= s.Start && t <= s.End);
        return seg == null ? null : seg == Timeline.Selected ? (seg.Fx ?? new Extras()) : seg.Fx;
    }

    private void SaveFx(Extras x)
    {
        if (!_loadingFx && Timeline.Selected is { } seg) seg.Fx = x;
    }

    private void OnRegionChanged()
    {
        if (_ready && Timeline.Selected != null) { var x = ReadExtras(); SaveFx(x); _fx = x; }
        LookCanvas.Invalidate();
    }

    private void UpdateExtras()
    {
        if (!_ready) return;
        SaveFx(ReadExtras());
        double scroll = Inspector.VerticalOffset;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Inspector.ChangeView(null, scroll, null, true));
        var x = ReadExtras();
        var o = BuildOptions(x);
        SpeedText.Text = x.HasSpeed ? $"{x.Speed:0.##}× speed. The output will be {100 / x.Speed:0}% of the original length." : "Normal speed";
        QualityText.Text = QualityLabel((int)QualitySlider.Value);
        ModeHint.Text = _mode == CutMode.Lossless
            ? "Instant and lossless, but cuts snap to keyframes."
            : "Re-encodes for frame-accurate cuts. Slower.";
        var names = x.ActiveNames().ToList();
        EncodeInfo.IsOpen = o.NeedsEncode && _mode == CutMode.Lossless;
        bool mismatch = _clip is { IsProject: true } pc && !pc.Compatible;
        EncodeInfo.Title = names.Count > 0 ? "Extras need re-encoding" : "This output needs re-encoding";
        EncodeInfo.Message = (names.Count > 0 ? $"{string.Join(", ", names)} will be applied, so cuts are frame-accurate." : "Cuts will be frame-accurate.")
            + (mismatch ? " The videos in this project differ in format, so they are matched to the first one." : "");
        EncodePanel.Visibility = o.NeedsEncode && o.Kind == OutputKind.Video ? Visibility.Visible : Visibility.Collapsed;
        Timeline.SnapToKeyframes = Advanced && !o.NeedsEncode;
        MusicText.Text = _musicPath == null ? "No track" : Path.GetFileName(_musicPath);
        RefreshPreviewEffects(x);
        UpdateExportState();
    }

    private Extras ActiveFx()
    {
        if (_info == null) { _activeSeg = null; return ReadExtras(); }
        double t = Pos;
        _activeSeg = _segs.LastOrDefault(s => t >= s.Start && t <= s.End);
        return _activeSeg?.Fx ?? new Extras();
    }

    private void RefreshPreviewEffects(Extras? unused = null)
    {
        if (!Advanced)
        {
            _fx = null;
            PreviewTransform.Rotation = LookTransform.Rotation = 0;
            PreviewTransform.ScaleX = PreviewTransform.ScaleY = LookTransform.ScaleX = LookTransform.ScaleY = 1;
            OverlayLayer.Visibility = Visibility.Collapsed;
            _blurBox.Sync(false); _pixelBox.Sync(false);
            SetLook(false);
            ApplyMute();
            if (_mp.Source != null) _mp.PlaybackSession.PlaybackRate = 1;
            if (_info != null) UpdateFade(Pos);
            return;
        }
        var x = ActiveFx();
        double s = 1;
        if (x.Rotate is 90 or 270 && Player.ActualWidth > 0 && Player.ActualHeight > 0)
            s = Math.Min(Player.ActualWidth / Player.ActualHeight, Player.ActualHeight / Player.ActualWidth);
        PreviewTransform.Rotation = LookTransform.Rotation = x.Rotate;
        PreviewTransform.ScaleX = LookTransform.ScaleX = (x.FlipH ? -1 : 1) * s;
        PreviewTransform.ScaleY = LookTransform.ScaleY = (x.FlipV ? -1 : 1) * s;
        _fx = x;
        ApplyMute();
        SetLook(_segs.Any(g => g.Fx is { } f && (f.HasLook || f.HasObscure)));
        LookCanvas.Invalidate();
        BlurHint.Visibility = BlurOn.IsOn && !BlurFull.IsOn ? Visibility.Visible : Visibility.Collapsed;
        PixelHint.Visibility = PixelOn.IsOn && !PixelFull.IsOn ? Visibility.Visible : Visibility.Collapsed;

        bool editing = _activeSeg != null && _activeSeg == Timeline.Selected;
        bool showBlur = editing && BlurHint.Visibility == Visibility.Visible, showPixel = editing && PixelHint.Visibility == Visibility.Visible;
        OverlayLayer.Visibility = x.HasText || showBlur || showPixel ? Visibility.Visible : Visibility.Collapsed;
        OverlayBorder.IsHitTestVisible = editing;
        if (_info is { Width: > 0, Height: > 0 } && Player.ActualWidth > 0 && Player.ActualHeight > 0)
        {
            bool turned = x.Rotate is 90 or 270;
            double vw = turned ? _info.Height : _info.Width, vh = turned ? _info.Width : _info.Height;
            double fit = Math.Min(Player.ActualWidth / vw, Player.ActualHeight / vh);
            OverlayLayer.Width = vw * fit; OverlayLayer.Height = vh * fit;
            double size = Math.Max(8, vh * fit * x.OverlaySizePercent / 100);
            OverlayPreview.FontSize = size;
            OverlayBorder.Padding = new Thickness(x.OverlayBox ? size / 3 : 0);
            OverlayBorder.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(x.OverlayBox ? Windows.UI.Color.FromArgb(0x80, 0, 0, 0) : Colors.Transparent);
        }
        OverlayBorder.Visibility = x.HasText ? Visibility.Visible : Visibility.Collapsed;
        _blurBox.Sync(showBlur);
        _pixelBox.Sync(showPixel);
        OverlayPreview.Text = x.OverlayText ?? "";
        OverlayPreview.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(ParseColor(x.OverlayColor));
        var editColor = OverlayColor.Color;
        OverlaySwatch.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(editColor);
        OverlayColorText.Text = $"#{editColor.R:X2}{editColor.G:X2}{editColor.B:X2}";
        PlaceOverlay();
        if (_mp.Source != null) _mp.PlaybackSession.PlaybackRate = x.Speed;
        if (_info != null) UpdateFade(Pos);
    }

    private void PlaceOverlay()
    {
        double w = OverlayBorder.ActualWidth, h = OverlayBorder.ActualHeight;
        double ox = _fx?.OverlayX ?? _overlayX, oy = _fx?.OverlayY ?? _overlayY;
        Canvas.SetLeft(OverlayBorder, Math.Clamp(ox * OverlayLayer.Width - w / 2, 0, Math.Max(0, OverlayLayer.Width - w)));
        Canvas.SetTop(OverlayBorder, Math.Clamp(oy * OverlayLayer.Height - h / 2, 0, Math.Max(0, OverlayLayer.Height - h)));
    }

    private void OverlayBorder_SizeChanged(object s, SizeChangedEventArgs e) => PlaceOverlay();

    private void Overlay_PointerPressed(object s, PointerRoutedEventArgs e)
    {
        _dragging = OverlayBorder.CapturePointer(e.Pointer);
        var p = e.GetCurrentPoint(OverlayBorder).Position;
        _grab = new(p.X - OverlayBorder.ActualWidth / 2, p.Y - OverlayBorder.ActualHeight / 2);
        e.Handled = true;
    }

    private void Overlay_PointerMoved(object s, PointerRoutedEventArgs e)
    {
        if (!_dragging || OverlayLayer.Width <= 0 || OverlayLayer.Height <= 0) return;
        var p = e.GetCurrentPoint(OverlayLayer).Position;
        _overlayX = Math.Clamp((p.X - _grab.X) / OverlayLayer.Width, 0, 1);
        _overlayY = Math.Clamp((p.Y - _grab.Y) / OverlayLayer.Height, 0, 1);
        if (_fx != null) { _fx.OverlayX = _overlayX; _fx.OverlayY = _overlayY; }
        PlaceOverlay();
    }

    private void Overlay_PointerReleased(object s, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        OverlayBorder.ReleasePointerCapture(e.Pointer);
        OnRegionChanged();
    }

    private void SetLook(bool on)
    {
        if (_look == on) return;
        _look = on;
        if (on) { Player.SetMediaPlayer(null); _mp.IsVideoFrameServerEnabled = true; }
        else { _mp.IsVideoFrameServerEnabled = false; Player.SetMediaPlayer(_mp); }
        LookCanvas.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (_mp.Source != null && !IsPlaying) _mp.PlaybackSession.Position = _mp.PlaybackSession.Position;
    }

    private void OnFrame()
    {
        if (_look) DispatcherQueue.TryEnqueue(LookCanvas.Invalidate);
    }

    private void LookCanvas_Draw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (_fx is not { } x) return;
        lock (_frameLock)
        {
            int w = (int)_mp.PlaybackSession.NaturalVideoWidth, h = (int)_mp.PlaybackSession.NaturalVideoHeight;
            if (w > 0 && h > 0)
            {
                if (_frame == null || (int)_frame.SizeInPixels.Width != w || (int)_frame.SizeInPixels.Height != h)
                {
                    _frame?.Dispose();
                    _frame = new CanvasRenderTarget(CanvasDevice.GetSharedDevice(), w, h, 96);
                }
                try { _mp.CopyFrameToVideoSurface(_frame); } catch { }
            }
            if (_frame == null) return;
            double fw = _frame.Size.Width, fh = _frame.Size.Height;
            double sat = x.Grayscale ? 0 : x.Saturation, c = x.Contrast, off = 0.5 - 0.5 * c + x.Brightness;
            float[] l = [0.299f, 0.587f, 0.114f];
            float M(int i, int j) => (float)(c * ((i == j ? sat : 0) + (1 - sat) * l[i]));
            using var fx = new ColorMatrixEffect
            {
                Source = _frame,
                ColorMatrix = new Matrix5x4
                {
                    M11 = M(0, 0), M12 = M(0, 1), M13 = M(0, 2), M14 = 0,
                    M21 = M(1, 0), M22 = M(1, 1), M23 = M(1, 2), M24 = 0,
                    M31 = M(2, 0), M32 = M(2, 1), M33 = M(2, 2), M34 = 0,
                    M41 = 0, M42 = 0, M43 = 0, M44 = 1,
                    M51 = (float)off, M52 = (float)off, M53 = (float)off, M54 = 0,
                },
            };
            ICanvasImage baseImage = x.HasLook ? fx : _frame;
            double dpi = sender.DpiScale, scale = Math.Min(sender.ActualWidth / fw, sender.ActualHeight / fh), dw = fw * scale, dh = fh * scale;
            double dx = (sender.ActualWidth - dw) / 2, dy = (sender.ActualHeight - dh) / 2;
            int sw = Math.Max(1, (int)Math.Round(Math.Min(fw, dw * dpi))), sh = Math.Max(1, (int)Math.Round(sw * fh / fw));
            if (_small == null || (int)_small.SizeInPixels.Width != sw || (int)_small.SizeInPixels.Height != sh)
            {
                DisposeEffects();
                _small?.Dispose();
                _small = new CanvasRenderTarget(CanvasDevice.GetSharedDevice(), sw, sh, 96);
            }
            using (var sds = _small.CreateDrawingSession())
                sds.DrawImage(baseImage, new Windows.Foundation.Rect(0, 0, sw, sh), new Windows.Foundation.Rect(0, 0, fw, fh), 1f, CanvasImageInterpolation.Linear);

            var ds = args.DrawingSession;
            ds.DrawImage(_small, new Windows.Foundation.Rect(dx, dy, dw, dh), new Windows.Foundation.Rect(0, 0, sw, sh));
            if (!x.HasObscure) return;

            double ks = sw / fw, outH = x.Rotate is 90 or 270 ? fw : fh;
            ds.Transform = System.Numerics.Matrix3x2.CreateScale((float)(dw / sw)) * System.Numerics.Matrix3x2.CreateTranslation((float)dx, (float)dy);
            if (x.Blur.On)
            {
                float sigma = (float)Math.Max(0.5, x.Blur.Strength / 100 * outH * 0.03 * ks);
                if (_blurFx == null || Math.Abs(_blurFx.BlurAmount - sigma) > 0.01)
                {
                    _blurFx?.Dispose();
                    _blurFx = new GaussianBlurEffect { Source = _small, BlurAmount = sigma, BorderMode = EffectBorderMode.Hard };
                }
                DrawRegion(ds, x.Blur, x, sw, sh, _blurFx);
            }
            if (x.Pixelate.On)
            {
                float f = Math.Max(1f, (float)Math.Round(x.Pixelate.Strength / 100 * outH * 0.06) * (float)ks);
                if (_pixDown == null || Math.Abs(_pixelFactor - f) > 0.01)
                {
                    _pixDown?.Dispose(); _pixUp?.Dispose();
                    _pixDown = new ScaleEffect { Source = _small, Scale = new System.Numerics.Vector2(1f / f), InterpolationMode = CanvasImageInterpolation.Linear, BorderMode = EffectBorderMode.Hard };
                    _pixUp = new ScaleEffect { Source = _pixDown, Scale = new System.Numerics.Vector2(f), InterpolationMode = CanvasImageInterpolation.NearestNeighbor };
                    _pixelFactor = f;
                }
                DrawRegion(ds, x.Pixelate, x, sw, sh, _pixUp!);
            }
            ds.Transform = System.Numerics.Matrix3x2.Identity;
        }
    }

    private void DisposeEffects()
    {
        _blurFx?.Dispose(); _pixDown?.Dispose(); _pixUp?.Dispose();
        _blurFx = null; _pixDown = null; _pixUp = null;
    }

    private static void DrawRegion(CanvasDrawingSession ds, Region r, Extras x, double fw, double fh, ICanvasImage effect)
    {
        double u0 = 0, v0 = 0, du = 1, dv = 1;
        if (!r.Full)
        {
            switch (x.Rotate)
            {
                case 90: (u0, v0, du, dv) = (r.Y, 1 - r.X - r.W, r.H, r.W); break;
                case 180: (u0, v0, du, dv) = (1 - r.X - r.W, 1 - r.Y - r.H, r.W, r.H); break;
                case 270: (u0, v0, du, dv) = (1 - r.Y - r.H, r.X, r.H, r.W); break;
                default: (u0, v0, du, dv) = (r.X, r.Y, r.W, r.H); break;
            }
            if (x.FlipH) u0 = 1 - u0 - du;
            if (x.FlipV) v0 = 1 - v0 - dv;
        }
        using var layer = ds.CreateLayer(1f, new Windows.Foundation.Rect(u0 * fw, v0 * fh, du * fw, dv * fh));
        ds.DrawImage(effect);
    }

    private async void PickMusic_Click(object s, RoutedEventArgs e)
    {
        var f = await Pick(new FileOpenPicker(), ".mp3", ".m4a", ".wav", ".flac", ".ogg", ".aac");
        if (f != null) { _musicPath = f.Path; UpdateExtras(); }
    }
    private void ClearMusic_Click(object s, RoutedEventArgs e) { _musicPath = null; UpdateExtras(); }

    private void ResetExtras_Click(object s, RoutedEventArgs e)
    {
        _ready = false;
        _blur.Reset(); _pixel.Reset();
        BlurOn.IsOn = PixelOn.IsOn = false; BlurFull.IsOn = PixelFull.IsOn = true; BlurStrength.Value = PixelStrength.Value = 40;
        OverlayText.Text = ""; _overlayX = 0.5; _overlayY = 0.88; OverlayColor.Color = Colors.White; OverlaySize.Value = 6; OverlayBox.IsChecked = true;
        SpeedSlider.Value = 1; BrightSlider.Value = 0; ContrastSlider.Value = 1; SatSlider.Value = 1; GraySwitch.IsOn = false;
        RotateBox.SelectedIndex = 0; FlipH.IsChecked = FlipV.IsChecked = false; FadeInSlider.Value = FadeOutSlider.Value = 0;
        MuteSwitch.IsOn = false; ExportVolume.Value = 1; NormalizeSwitch.IsOn = false; _musicPath = null; MusicVolume.Value = 0.5; ReplaceAudio.IsChecked = false;
        _ready = true; UpdateExtras();
    }

    private bool TypingFocused() => FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox or NumberBox or ComboBox or Slider or ListViewItem
        or ToggleSwitch or ButtonBase or SelectorBarItem or Expander;

    private void Acc(VirtualKey key, VirtualKeyModifiers mod, Action a, bool guard = true)
    {
        var ka = new KeyboardAccelerator { Key = key, Modifiers = mod };
        ka.Invoked += (_, args) => { if (guard && TypingFocused()) return; args.Handled = true; a(); };
        Root.KeyboardAccelerators.Add(ka);
    }

    private void RegisterAccelerators()
    {
        const VirtualKeyModifiers N = VirtualKeyModifiers.None, Shift = VirtualKeyModifiers.Shift, Ctrl = VirtualKeyModifiers.Control;
        Acc(VirtualKey.Space, N, TogglePlay);
        Acc(VirtualKey.Left, N, () => Step(-1));
        Acc(VirtualKey.Right, N, () => Step(1));
        Acc(VirtualKey.Left, Shift, () => { if (Advanced) JumpKey(-1); else SeekTo(Pos - 5); });
        Acc(VirtualKey.Right, Shift, () => { if (Advanced) JumpKey(1); else SeekTo(Pos + 5); });
        Acc(VirtualKey.Left, Ctrl, () => Navigate(_prevFile));
        Acc(VirtualKey.Right, Ctrl, () => Navigate(_nextFile));
        Acc(VirtualKey.I, N, SetIn);
        Acc(VirtualKey.O, N, SetOut);
        Acc(VirtualKey.S, N, Split);
        Acc(VirtualKey.N, N, AddSegment);
        Acc(VirtualKey.P, N, PlaySegment);
        Acc(VirtualKey.C, N, async () => await SnapshotAsync());
        Acc(VirtualKey.Escape, N, () => AppWindow.SetPresenter(AppWindowPresenterKind.Default));
        Acc(VirtualKey.O, Ctrl, () => Open_Click(this, new RoutedEventArgs()), false);
        Acc(VirtualKey.E, Ctrl, () => Export_Click(this, new RoutedEventArgs()), false);
    }
}
