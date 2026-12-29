using System.Diagnostics;
using zip.Controls;
using zip.Models;
using zip.Services;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.VisualBasic.FileIO;
using Windows.Graphics;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using FileSystem = Microsoft.VisualBasic.FileIO.FileSystem;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace zip;

// The window itself: opening files, tabs, projects, playback and keys.
public sealed partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly FfmpegService _ff = new();
    private readonly MediaPlayer _mp = new() { AutoPlay = false };
    private static readonly string[] MediaExts = [".mp4", ".mkv", ".mov", ".avi", ".webm", ".m4v", ".ts", ".mts", ".wmv", ".flv", ".mp3", ".m4a", ".wav", ".flac"];
    private static readonly string[] SongExts = [".mp3", ".m4a", ".wav", ".flac", ".ogg", ".aac"];
    private static readonly Comparer<string> NaturalOrder = Comparer<string>.Create(StrCmpLogicalW);

    [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string a, string b);

    private readonly DispatcherQueueTimer _timer, _batchTimer, _rest, _noticeTimer;
    private readonly List<string> _incoming = [], _askQueue = [];
    private readonly List<Clip> _tabs = [];

    private Clip? _clip;
    private MediaInfo? _info;
    private double[] _keyframes = [];
    private string? _prevFile, _nextFile;
    private double? _pendingSeek;
    private int _activation, _partIdx;
    private bool _started, _ready, _busy, _asking, _userMute, _quitting;
    private CancellationTokenSource? _scanCts;
    // Playing stops here, or goes on to the next segment when this one ends.
    private double? _playUntil;
    private CutSegment? _playing;
    private Action? _noticeAction;
    private readonly Task<bool> _located;
    private Task _encoders = Task.CompletedTask;

    private bool Advanced => _settings.AdvancedMode;
    private nint Hwnd => WinRT.Interop.WindowNative.GetWindowHandle(this);
    private Edit Edit => _clip?.Edit ?? _nothing;
    private readonly Edit _nothing = new();
    private CutSegment? CurrentSeg => Timeline.Selected ?? Edit.Segments.FirstOrDefault();
    private double PlayerOffset => _clip is { } c && _partIdx < c.Parts.Count ? (c.Parts[_partIdx].Cache.Copy ?? c.Parts[_partIdx].Info)?.PlayerOffset ?? 0 : 0;
    private double LocalPos
    {
        get => SeekTarget ?? Math.Max(0, _mp.PlaybackSession.Position.TotalSeconds - PlayerOffset);
        set { _rest.Stop(); _target = value; _retries = 0; if (_noPlayer) ShowStill(); else StartSeek(); }
    }
    private double Pos => _clip is { } c && _partIdx < c.Parts.Count ? c.Parts[_partIdx].Offset + LocalPos : LocalPos;
    private bool IsPlaying => _mp.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;

    public MainWindow(string[] files)
    {
        _incoming.AddRange(files);
        // FFmpeg and the first file can be looked up while the window is still being built.
        _located = Task.Run(() =>
        {
            bool ok = _ff.Locate(_settings.FfmpegPath);
            if (ok && files.Length == 1 && MediaExts.Contains(Path.GetExtension(files[0]), StringComparer.OrdinalIgnoreCase)) _ff.ProbeEarly(files[0]);
            return ok;
        });
        _codecs = FindMissingCodecsAsync();
        _options = _settings.Export;
        _options.OutputFolder = _settings.OutputFolder;
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TopBar);
        var bar = AppWindow.TitleBar;
        bar.PreferredHeightOption = TitleBarHeightOption.Tall;
        Windows.UI.Color Shade(byte r, byte g, byte b) => Windows.UI.Color.FromArgb(255, r, g, b);
        bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = Shade(0x8D, 0x90, 0x98);
        bar.ButtonInactiveForegroundColor = Shade(0x5A, 0x5C, 0x63);
        bar.ButtonHoverBackgroundColor = Shade(0x1A, 0x1B, 0x1F);
        bar.ButtonPressedBackgroundColor = Shade(0x23, 0x24, 0x28);
        bar.ButtonHoverForegroundColor = bar.ButtonPressedForegroundColor = Shade(0xE6, 0xE7, 0xEA);
        AppWindow.Title = "zip";
        try { AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "zip.ico")); } catch { }
        double scale = GetDpiForWindow(Hwnd) / 96.0;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int ww = (int)Math.Min(1360 * scale, area.Width - 80), wh = (int)Math.Min(860 * scale, area.Height - 80);
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - ww) / 2, area.Y + (area.Height - wh) / 2, ww, wh));
        if (AppWindow.Presenter is OverlappedPresenter p) (p.PreferredMinimumWidth, p.PreferredMinimumHeight) = ((int)(620 * scale), (int)(500 * scale));

        Player.SetMediaPlayer(_mp);
        Timeline.SeekRequested += t => { _playing = Advanced && IsPlaying ? Edit.At(t) : null; _playUntil = null; ScrubTo(t); };
        Timeline.SegmentPicked += s => { Timeline.Selected = s; ShowPanel(); };
        Timeline.EffectPicked += e => PickEffect(e);
        Timeline.EffectClicked += ShowIt;
        Timeline.Edited += () => { ShowEdit(); UpdateTimes(); };
        Timeline.EditDone += () => { ShowPanel(); CommitEdit(); };
        Timeline.Zoomed += z => { _zooming = true; ZoomSlider.Value = Math.Log(z) / Math.Log(200) * 100; _zooming = false; };

        DispatcherQueueTimer Timer(double ms, bool repeat, Action act)
        {
            var t = DispatcherQueue.CreateTimer();
            t.Interval = TimeSpan.FromMilliseconds(ms); t.IsRepeating = repeat;
            t.Tick += (_, _) => act();
            return t;
        }
        _timer = Timer(33, true, Tick);
        _batchTimer = Timer(250, false, FlushIncoming);
        _rest = Timer(80, false, StartSeek);
        // Nobody has seen it while another window is in front.
        _noticeTimer = Timer(8000, false, () => { if (_inFront) CloseNotice(); else _noticeTimer!.Start(); });
        Activated += (_, e) => _inFront = e.WindowActivationState != WindowActivationState.Deactivated;
        _mp.PlaybackSession.PlaybackStateChanged += (_, _) => DispatcherQueue.TryEnqueue(OnPlayState);
        _mp.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            // Without the codec the sound still plays, just with no picture.
            if (_mp.Source != null && CurrentPart?.Info is { HasVideo: true } && _mp.PlaybackSession.NaturalVideoWidth == 0) { _ = CheckPictureAsync(); return; }
            if (_pendingSeek is double p) { _pendingSeek = null; _sent = null; LocalPos = _target ?? p; if (_info != null) ShowPosition(Pos); }
            // A new video starts at normal speed.
            _rate = 1;
            ShowSpeed();
        });
        _mp.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(OnEnded);
        _mp.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(CantPlay);
        _mp.VideoFrameAvailable += (_, _) => { _gotFrame = true; OnFrame(); };
        _mp.PlaybackSession.SeekCompleted += (_, _) => DispatcherQueue.TryEnqueue(OnSeekDone);

        InitPicture();
        InitKeys();
        InitFull();
        InitState();
        _ready = true;
        ShowTips();
        ApplyMode();
        Root.SizeChanged += (_, _) => { ApplySize(); DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, UpdateDragArea); };
        Tabs.LayoutUpdated += (_, _) => UpdateDragArea();
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Root_PointerPressed), true);
        Root.Loaded += async (_, _) =>
        {
            ApplySize();
            await InitFfmpegAsync();
            _started = true;
            FlushIncoming();
            _ = CheckForUpdateAsync();
        };
        AppWindow.Closing += (_, e) => { e.Cancel = true; LeaveAsync(); };
    }

    private bool _inFront = true, _leaving;

    private async void LeaveAsync()
    {
        if (_leaving) return;
        _leaving = true;
        try { if (_busy && await Ask("stop the export?", "", "stop", close: "keep going", safe: true) != ContentDialogResult.Primary) return; }
        finally { _leaving = false; }
        Quit();
    }

    // The player can take seconds to shut down, or never finish. Once everything is saved there's nothing to wait for, so end right away
    // and let a new window open in the meantime.
    private async void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        try
        {
            AppWindow.Hide();
            CommitEdit(); SaveSession(); _settings.Save();
            SingleInstance.Release();
            _exportCts?.Cancel();
            for (int i = 0; i < 40 && _busy; i++) await Task.Delay(50);
            FfmpegService.StopAll();
            // Unfinished copies delete themselves once FFmpeg has stopped.
            var unfinished = _tabs.SelectMany(c => c.Parts).Select(p => p.Cache.CopyTask).OfType<Task>().ToList();
            foreach (var clip in _tabs) StopCopies(clip);
            await Task.WhenAny(Task.WhenAll(unfinished), Task.Delay(1000));
        }
        catch { }
        finally { Process.GetCurrentProcess().Kill(); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsIconic(nint hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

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

    // Layout

    private enum Fit { Small, Medium, Wide }
    private Fit _fit = Fit.Wide;
    private double SideWidth => _fit switch { Fit.Small => 236, Fit.Medium => 270, _ => 300 };
    private double Pad => _fit switch { Fit.Small => 12, Fit.Medium => 14, _ => 18 };
    private double SlideWidth => _fit switch { Fit.Small => 52, Fit.Medium => 76, _ => 92 };

    private void ApplySize()
    {
        double w = Root.ActualWidth;
        var fit = w <= 760 ? Fit.Small : w <= 1120 ? Fit.Medium : Fit.Wide;
        Pop.MaxHeight = Math.Max(100, Root.ActualHeight - 48);
        Pop.Width = Math.Min(330, w);
        if (fit != _fit) { _fit = fit; ShowPanel(); }
        ApplyLayout();
    }

    private static Visibility If(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

    // What's shown depends on the mode, on whether a video is open, and on how much room there is.
    private void ApplyLayout()
    {
        bool full = Full, open = _clip != null, adv = Advanced && open, small = _fit == Fit.Small, wide = _fit == Fit.Wide;
        double gap = small ? 11 : 16, nav = small ? 13 : _fit == Fit.Medium ? 18 : 20;
        CutTab.Visibility = EffectsTab.Visibility = If(adv);
        Side.Visibility = If(adv && _tab != "" && !full);
        Side.Width = SideWidth;
        // In a small window the tabs need the room more than this needs to line up with the panel.
        bool lined = Side.Visibility == Visibility.Visible && !small;
        Nav.Width = lined ? SideWidth : double.NaN;
        Nav.BorderThickness = new Thickness(0, 0, lined ? 1 : 0, 0);
        NavItems.Spacing = nav;
        NavItems.Margin = new Thickness(Pad, 0, 0, 0);
        Tabs.Margin = new Thickness(Pad, 0, small ? 4 : 10, 0);
        Tabs.Gap = small ? 11 : 20;
        ExportButton.Visibility = If(open);
        Deck.Visibility = If(open && (!full || _deckOut));
        EmptyState.Visibility = If(!open);
        SidePanel.Padding = new Thickness(Pad, 6, Pad, 18);

        Bar.Padding = new Thickness(Pad, 0, Pad, 0);
        BarLeft.Spacing = BarRight.Spacing = _fit == Fit.Medium ? 11 : gap;
        HistoryButtons.Visibility = NewButton.Visibility = SplitButton.Visibility = If(adv);
        RedoButton.Visibility = PrevKeyButton.Visibility = NextKeyButton.Visibility = ZoomGroup.Visibility = If(adv && !small);
        KeyframesButton.Visibility = If(adv && Root.ActualWidth > 900);
        if (small) NewButton.Visibility = Visibility.Collapsed;
        SnapshotButton.Visibility = If(adv && wide);
        DeleteButton.Visibility = If(open && !Advanced && _clip?.IsProject != true);
        TotalText.Visibility = If(!small);
        VolumeSlider.Visibility = If(!small || !adv);
        MoreButton.Visibility = If(adv && !wide);
        ZoomSlider.Width = VolumeSlider.Width = wide ? 64 : 48;
        Timeline.Narrow = small;
    }

    // Everything in the top row that can be clicked. The rest of it moves the window.
    private List<RectInt32> _clickable = [];
    private void UpdateDragArea()
    {
        if (Root.XamlRoot is not { } root) return;
        double s = root.RasterizationScale;
        CaptionColumn.Width = new GridLength(Math.Max(0, AppWindow.TitleBar.RightInset / s));
        var rects = new List<RectInt32>();
        foreach (var e in NavItems.Children.OfType<FlatButton>().Concat(Tabs.Children).Append(TopRight).OfType<FrameworkElement>())
        {
            if (e.Visibility != Visibility.Visible || e.ActualWidth <= 0) continue;
            var p = e.TransformToVisual(Root).TransformPoint(new(0, 0));
            rects.Add(new((int)(p.X * s), (int)(p.Y * s), (int)Math.Ceiling(e.ActualWidth * s), (int)Math.Ceiling(e.ActualHeight * s)));
        }
        if (rects.SequenceEqual(_clickable)) return;
        _clickable = rects;
        try { InputNonClientPointerSource.GetForWindowId(AppWindow.Id).SetRegionRects(NonClientRegionKind.Passthrough, [.. rects]); } catch { }
    }

    private void ApplyMode()
    {
        if (!Advanced) { Timeline.Picked = null; Timeline.Zoom = 1; ZoomSlider.Value = 0; }
        Timeline.Simple = !Advanced;
        Timeline.ShowKeyframes = Advanced && KeyframesButton.Active;
        _playing = null; _playUntil = null;
        ApplyLayout();
        ShowPanel();
        ShowEdit();
        ShowPop();
        _ = MeasureLoudnessAsync();
    }

    // FFmpeg

    private async Task InitFfmpegAsync()
    {
        if (!await _located && !await Task.Run(() => _ff.Locate(_settings.FfmpegPath)))
        {
            if (await Ask("ffmpeg not found", "to install it, run:\n\nwinget install Gyan.FFmpeg", "choose ffmpeg.exe", close: "later") == ContentDialogResult.Primary)
                await PickFfmpegAsync();
        }
        if (_ff.Available) _encoders = FindEncodersAsync();
    }

    private async Task FindEncodersAsync()
    {
        try { await _ff.DetectEncodersAsync(); } catch { }
        ShowPop();
    }

    private async Task PickFfmpegAsync()
    {
        if (await Pick(new FileOpenPicker(), ".exe") is not { } f) return;
        if (!_ff.Locate(f.Path)) { Toast("not ffmpeg, or ffprobe.exe isn't next to it"); return; }
        _settings.FfmpegPath = f.Path; _settings.Save();
        await (_encoders = FindEncodersAsync());
    }

    private async Task<StorageFile?> Pick(FileOpenPicker p, params string[] exts)
    {
        WinRT.Interop.InitializeWithWindow.Initialize(p, Hwnd);
        foreach (var e in exts) p.FileTypeFilter.Add(e);
        return await p.PickSingleFileAsync();
    }

    // Opening files and tabs

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
        foreach (var ext in MediaExts.Append(ProjectFile.Extension)) picker.FileTypeFilter.Add(ext);
        var files = await picker.PickMultipleFilesAsync();
        if (files.Count > 0) RequestOpen(files.Select(f => f.Path));
    }

    private static bool HasFiles(DragEventArgs e) => e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems);

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        if (!HasFiles(e)) return;
        e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy; e.DragUIOverride.Caption = "open";
    }

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        if (!HasFiles(e)) return;
        RequestOpen((await e.DataView.GetStorageItemsAsync()).OfType<StorageFile>().Select(f => f.Path));
    }

    private async void RequestOpen(IEnumerable<string> paths)
    {
        var files = paths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).Order(NaturalOrder).ToList();
        foreach (var project in files.Where(ProjectFile.Is)) await OpenProjectAsync(project);
        files.RemoveAll(ProjectFile.Is);
        if (files.Count == 0) return;
        if (_clip == null || _tabs.Count == 0 || files.All(f => FindTab(f) != null)) { OpenFiles(files); return; }
        if (_asking) { _askQueue.AddRange(files); return; }

        _asking = true;
        BringToFront();
        try
        {
            var name = files.Count == 1 ? Path.GetFileName(files[0]) : $"{files.Count} videos";
            var result = await Ask("open " + name, "", "new tab", "add to project");
            if (result == ContentDialogResult.Primary) OpenFiles(files);
            else if (result == ContentDialogResult.Secondary) await AddToProjectAsync(files);
        }
        finally { _asking = false; }

        if (_askQueue.Count > 0) { var more = _askQueue.ToList(); _askQueue.Clear(); RequestOpen(more); }
    }

    private Clip? FindTab(string path) => _tabs.FirstOrDefault(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase));

    private void OpenFiles(IEnumerable<string> files)
    {
        Clip? first = null;
        foreach (var path in files)
        {
            var clip = FindTab(path);
            if (clip == null) _tabs.Add(clip = new Clip(path));
            first ??= clip;
        }
        if (first != null) _ = ActivateAsync(first);
    }

    // The row of open files.
    private void ShowTabs()
    {
        Tabs.Children.Clear();
        foreach (var clip in _tabs)
        {
            var tab = new FlatButton { Look = "tab", Label = ClipName(clip), Active = clip == _clip };
            ToolTipService.SetToolTip(tab, clip.ProjectPath ?? clip.Path);
            tab.Click += (_, _) => _ = ActivateAsync(clip);
            tab.Closes(() => CloseTab(clip, true));
            tab.PointerPressed += (_, e) => { if (e.GetCurrentPoint(tab).Properties.IsMiddleButtonPressed) CloseTab(clip, true); };
            var menu = new MenuFlyout();
            void Item(string text, Action act) { var i = new MenuFlyoutItem { Text = text }; i.Click += (_, _) => act(); menu.Items.Add(i); }
            Item("close", () => CloseTab(clip, true));
            Item("show in folder", () => ShowInFolder(clip.ProjectPath ?? clip.Path));
            if (!clip.IsProject) Item("delete video", () => _ = DeleteAsync(clip));
            tab.ContextFlyout = menu;
            Tabs.Children.Add(tab);
        }
        if (_tabs.Count > 0) Tabs.Children.Add(Kit.Button("plus", Tip("open"), () => Open_Click(this, new RoutedEventArgs())));
    }

    private void CloseTab(Clip clip, bool offerUndo = false)
    {
        int at = _tabs.IndexOf(clip);
        if (at < 0) return;
        bool shown = clip == _clip;
        if (shown) { SaveState(); DisposeSource(); _clip = null; }
        StopCopies(clip);
        _tabs.RemoveAt(at);
        if (offerUndo && (clip.Undo.Count > 0 || clip.Edited))
            DispatcherQueue.TryEnqueue(async () =>
            {
                // Showing the next tab clears the notice, so wait for that first.
                while (_loading) await Task.Delay(50);
                Toast("closed " + ClipName(clip).TrimEnd(' ', '•'), "reopen", () => { _tabs.Insert(Math.Min(at, _tabs.Count), clip); _ = ActivateAsync(clip); });
            });
        if (_tabs.Count == 0) { if (Full) ToggleFull(); CloseAll(); }
        else if (shown) _ = ActivateAsync(_tabs[Math.Min(at, _tabs.Count - 1)]);
        else { ShowTabs(); SaveSession(); }
    }

    private void CloseAll()
    {
        _activation++;
        _loading = false;
        _scanCts?.Cancel();
        _clip = null; _info = null; _keyframes = []; _prevFile = _nextFile = null; _playing = null; _playUntil = null;
        _partIdx = 0;
        DisposeSource();
        Timeline.Keyframes = []; Timeline.Selected = null; Timeline.Picked = null; Timeline.Edit = new Edit(); Timeline.Position = 0;
        Timeline.ShowMedia(null, _ff);
        AppWindow.Title = "zip";
        PrevEdge.Visibility = NextEdge.Visibility = Visibility.Collapsed;
        ClosePop();
        ShowTabs();
        UpdateUndoButtons();
        ApplyMode();
    }

    private void DisposeSource()
    {
        EndScrub();
        var old = _mp.Source as IDisposable;
        _mp.Source = null;
        old?.Dispose();
    }

    private void SaveState()
    {
        if (_clip == null || _loading) return;
        CommitEdit();
        _clip.Selected = Math.Max(0, _clip.StateSelected);
        _clip.Keyframes = _keyframes;
        _clip.Position = Pos;
    }

    private async Task ActivateAsync(Clip clip)
    {
        if (clip == _clip) return;
        SaveState();
        _clip = clip;
        _loading = true;
        int token = ++_activation;
        _scanCts?.Cancel();
        _mp.Pause();
        _playUntil = null; _playing = null;
        ShowTabs();
        try
        {
            if (!_ff.Available) { await InitFfmpegAsync(); if (!_ff.Available) { if (token == _activation) { _loading = false; CloseTab(clip); } return; } }
            bool fresh = clip.Info == null;
            var info = fresh ? await ProbeAllAsync(clip) : clip.Info!;
            if (token != _activation) return;
            _info = info;

            var (idx, local) = clip.Locate(Math.Min(clip.Position, info.Duration));
            _partIdx = idx;
            var part = clip.Parts[idx];
            await _codecs;
            if (token != _activation) return;
            bool copy = NeedsCopy(part);
            var source = copy ? null : MediaSource.CreateFromStorageFile(await StorageFile.GetFileFromPathAsync(part.Cache.Copy?.Path ?? part.Path));
            if (token != _activation) { source?.Dispose(); return; }
            DisposeSource();
            if (copy) _ = PlayCopyAsync(part, local, false);
            else { _pendingSeek = local; _mp.Source = source; }

            CloseNotice();
            if (clip.Edit.Segments.Count == 0) clip.Edit.Segments.Add(new CutSegment(0, info.Duration));
            Timeline.Picked = null;
            Timeline.Edit = clip.Edit;
            Timeline.Duration = info.Duration; Timeline.Fps = info.Fps; Timeline.Zoom = 1; ZoomSlider.Value = 0;
            Timeline.Selected = clip.Edit.Segments.ElementAtOrDefault(clip.Selected) ?? clip.Edit.Segments[0];
            _keyframes = clip.Keyframes; Timeline.Keyframes = _keyframes;
            ApplyMode();
            ShowPosition(Math.Min(clip.Position, info.Duration));
            ShowTitle(clip);
            ShowMedia(clip);
            _loading = false;
            if (clip.State == null) CommitEdit();
            UpdateUndoButtons();
            SaveSession();
            OfferRestore();
            if (clip.Parts.Any(p => p.Keyframes.Length == 0)) _ = ScanKeyframesAsync(clip);
            _ = UpdateNavAsync(clip);
            Defocus();
        }
        catch (Exception ex)
        {
            if (token != _activation) return;
            CloseTab(clip);
            await ShowError("can't open " + Path.GetFileName(clip.Path), ex.Message);
        }
        finally { if (token == _activation) _loading = false; }
    }

    private async Task ScanKeyframesAsync(Clip clip)
    {
        var cts = _scanCts = new CancellationTokenSource();
        try
        {
            foreach (var part in clip.Parts.ToList())
            {
                if (part.Keyframes.Length > 0) continue;
                part.Keyframes = await _ff.KeyframesAsync(part.Info!, cts.Token);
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
        var part = _clip.Parts[idx];
        DisposeSource();
        if (NeedsCopy(part)) { _ = PlayCopyAsync(part, local, play); return; }
        _pendingSeek = local;
        _mp.Source = MediaSource.CreateFromUri(new Uri(part.Cache.Copy?.Path ?? part.Path));
        if (play) _mp.Play();
    }

    // Projects

    private async Task AddToProjectAsync(IReadOnlyList<string> files)
    {
        if (_clip is not { } clip || _info == null) return;
        if (_busy) { Toast("wait for the export"); return; }
        double old = clip.Total;
        var added = new List<Part>();
        foreach (var f in files)
        {
            var part = new Part(f);
            try { part.Info = await _ff.ProbeAsync(f); }
            catch (Exception ex) { await ShowError("can't add " + Path.GetFileName(f), ex.Message); continue; }
            if (_clip != clip) return;
            added.Add(part);
        }
        if (added.Count == 0) return;
        CommitEdit();
        clip.Parts.AddRange(added);
        _info = clip.Relayout();
        // What went on to the end still does.
        foreach (var seg in Edit.Segments.Where(s => s.End >= old - 0.01)) seg.End = _info.Duration;
        foreach (var e in Edit.Effects.Where(e => e.Kind == FxKind.Music && e.End >= old - 0.01)) e.End = _info.Duration;
        PartsChanged(clip);
        ShowPosition(Pos);
        CommitEdit();
        Toast("added to project");
    }

    private void MovePart(Clip clip, int index, int dir)
    {
        var order = clip.Parts.ToList();
        (order[index], order[index + dir]) = (order[index + dir], order[index]);
        Rearrange(clip, order);
    }

    private void RemovePart(Clip clip, Part part) { if (clip.Parts.Count > 1) Rearrange(clip, clip.Parts.Where(p => p != part).ToList()); }

    // Cuts and effects go along with the videos they're on.
    private void Rearrange(Clip clip, List<Part> order)
    {
        if (_busy) { Toast("wait for the export"); return; }
        CommitEdit();
        var part = CurrentPart;
        double local = LocalPos, at = 0;
        var now = new Dictionary<Part, double>();
        foreach (var p in order) { now[p] = at; at += p.Duration; }
        Edit.Rearrange(clip.Parts.Select(p => (p.Offset, p.Duration, now.TryGetValue(p, out var to) ? to : (double?)null)).ToList(), at);
        clip.Parts = order;
        _info = clip.Relayout();
        Timeline.Picked = null;
        Timeline.Selected = Edit.Segments.FirstOrDefault();
        PartsChanged(clip);
        _mp.Pause();
        int i = part == null ? -1 : order.IndexOf(part);
        if (i >= 0) _partIdx = i; else SetPart(0, 0, false);
        ShowPosition(i >= 0 ? order[i].Offset + local : 0);
        CommitEdit();
    }

    private void PartsChanged(Clip clip)
    {
        Timeline.Duration = _info!.Duration;
        _keyframes = clip.Keyframes; Timeline.Keyframes = _keyframes;
        ShowTitle(clip);
        ApplyLayout();
        ShowPanel();
        ShowEdit();
        ShowMedia(clip);
        if (clip.Parts.Any(p => p.Keyframes.Length == 0)) _ = ScanKeyframesAsync(clip);
    }

    // The files before and after this one in its folder

    private async Task UpdateNavAsync(Clip clip)
    {
        var (prev, next) = await Task.Run(() => Neighbors(clip.Path));
        if (_clip != clip) return;
        _prevFile = prev; _nextFile = next;
        PrevEdge.Visibility = If(prev != null);
        NextEdge.Visibility = If(next != null);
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
        if (target == null || _clip == null || _loading) return;
        if (FindTab(target) is { } open) { _ = ActivateAsync(open); return; }
        SaveState();
        var clip = new Clip(target);
        int at = _tabs.IndexOf(_clip);
        // A video with edits keeps its tab.
        if (_clip.Undo.Count > 0 || _clip.Edited || _clip.ProjectPath != null) _tabs.Insert(at + 1, clip);
        else { StopCopies(_clip); _tabs[at] = clip; }
        _clip = null;
        _ = ActivateAsync(clip);
    }

    private void Prev_Click(object s, RoutedEventArgs e) => Navigate(_prevFile);
    private void Next_Click(object s, RoutedEventArgs e) => Navigate(_nextFile);
    private void Video_PointerEntered(object s, PointerRoutedEventArgs e) => PrevEdge.Opacity = NextEdge.Opacity = 1;
    private void Video_PointerExited(object s, PointerRoutedEventArgs e) => PrevEdge.Opacity = NextEdge.Opacity = 0;

    private void Delete_Click(object s, RoutedEventArgs e) { if (_clip != null) _ = DeleteAsync(_clip); }

    private async Task DeleteAsync(Clip clip)
    {
        if (_busy) { Toast("wait for the export"); return; }
        if (await Ask($"delete {Path.GetFileName(clip.Path)}?", "moves to the recycle bin", "delete", safe: true) != ContentDialogResult.Primary) return;
        bool shown = clip == _clip;
        var fallback = shown ? _nextFile ?? _prevFile : null;
        if (shown) { _scanCts?.Cancel(); SaveState(); DisposeSource(); }
        StopCopies(clip);
        try { await Task.Run(() => FileSystem.DeleteFile(clip.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin)); }
        catch (Exception ex)
        {
            await ShowError("can't delete " + Path.GetFileName(clip.Path), ex.Message);
            if (shown && _clip == clip) { _clip = null; _ = ActivateAsync(clip); }
            return;
        }
        CloseTab(clip);
        if (_tabs.Count == 0 && fallback != null) OpenFiles([fallback]);
    }

    // Playback

    private void OnPlayState()
    {
        PlayButton.Icon = IsPlaying ? "pause" : "play";
        PlayButton.Tip = Tip(IsPlaying ? "pause" : "play", "play");
        if (IsPlaying) _timer.Start(); else { _timer.Stop(); Tick(); }
    }

    private void Tick()
    {
        if (_info == null) return;
        double pos = Pos;
        if (IsPlaying)
        {
            double soon = pos + 0.02 * _rate;
            if (_playUntil is { } until && soon >= until) { _playUntil = null; StopAt(until); return; }
            if (_playing is { } seg && soon >= seg.End) { NextSegment(seg); return; }
            if (Advanced && _playUntil == null) _playing = Edit.At(pos);
            RecordMarks();
        }
        ShowPosition(pos);
    }

    // Playing leaves out what's cut, the way the finished video does.
    private void NextSegment(CutSegment seg)
    {
        int i = Edit.Segments.IndexOf(seg);
        var next = i >= 0 && i < Edit.Segments.Count - 1 ? Edit.Segments[i + 1] : null;
        _playing = next;
        if (next == null) StopAt(seg.End);
        else if (next.Start > seg.End + 0.001) SeekTo(next.Start, true);
        else ShowPosition(Pos);
    }

    private void OnEnded()
    {
        if (_clip is not { } c || CurrentPart is not { } part) return;
        if (_playing is { } seg && seg.End <= part.Offset + part.Duration + 0.05)
        {
            NextSegment(seg);
            // The next segment may go right on in the next video.
            if (_playing == null || _playing.Start > seg.End + 0.001) return;
        }
        if (_partIdx < c.Parts.Count - 1) SetPart(_partIdx + 1, 0, true);
    }

    private void ShowPosition(double t)
    {
        if (_info == null) return;
        Timeline.Position = t;
        TimeText.Text = Fmt.Short(t, 3);
        TotalText.Text = "/ " + Fmt.Short(_info.Duration);
        ShowSpeed();
        ShowPicture(t);
        ShowSound(t);
        if (Advanced) NewButton.IsEnabled = Edit.CanAdd(t, _info.Duration);
    }

    private double _rate = 1, _boost = 1;

    // Plays, or plays twice as fast as it did. Stopping makes it normal again.
    private void Faster()
    {
        if (!IsPlaying) { TogglePlay(); return; }
        _boost = _boost >= 8 ? 1 : _boost * 2;
        ShowSpeed();
        Toast(Kit.Times(_boost));
    }

    private void ShowSpeed()
    {
        double rate = Advanced ? Edit.SpeedOf(Edit.At(Pos)) : 1;
        rate *= _boost;
        if (rate == _rate || _mp.Source == null) return;
        _mp.PlaybackSession.PlaybackRate = _rate = rate;
    }

    // The picture runs on for a moment after the player has stopped, and going to where the player thinks it is already does nothing.
    // Going a little to the side first puts the picture where the clock is, which is where a cut would be.
    private void StopAt(double t)
    {
        _boost = 1;
        _mp.Pause();
        (_detour, _aside) = (true, 2 / (_info?.Fps ?? 25));
        SeekTo(t, false);
    }

    private void SeekTo(double t, bool? play = null)
    {
        if (_info == null) return;
        t = Math.Clamp(t, 0, _info.Duration);
        var (idx, local) = _clip is { } c ? c.Locate(t) : (0, t);
        if (idx != _partIdx) SetPart(idx, local, play ?? IsPlaying);
        else
        {
            LocalPos = local;
            if (play == true && !IsPlaying) Play();
        }
        ShowPosition(t);
    }

    private void TogglePlay()
    {
        if (_info == null) return;
        if (IsPlaying) { StopAt(Pos); return; }
        _boost = 1;
        if (_noPlayer && _playWhenReady) { _playWhenReady = false; return; }
        _playUntil = null; _playing = null;
        double end = _info.Duration;
        if (!Advanced)
        {
            if (Timeline.Selected is { } s && (s.Start > 0.01 || s.End < end - 0.01))
            {
                if (Pos < s.Start || Pos >= s.End - 0.05) SeekTo(s.Start);
                _playUntil = s.End;
            }
            else if (Pos >= end - 0.05) SeekTo(0);
        }
        else
        {
            if (Pos >= end - 0.05 || Math.Abs(Pos - Edit.End) < 0.05) SeekTo(Edit.Segments.FirstOrDefault()?.Start ?? 0);
            _playing = Edit.At(Pos);
        }
        Play();
    }

    private void Step(int frames)
    {
        if (_info == null) return;
        bool still = !IsPlaying;
        _mp.Pause(); _playUntil = null;
        double t = Math.Max(0, (Math.Round(Pos * _info.Fps) + frames) / _info.Fps + 0.0005);
        if (still && frames == 1 && CanStepForward(t)) { _mp.StepForwardOneFrame(); ShowPosition(t); }
        else SeekTo(t);
    }

    private void JumpKey(int dir)
    {
        if (_info == null || _keyframes.Length == 0) return;
        double p = Pos;
        double? t = dir > 0 ? _keyframes.Cast<double?>().FirstOrDefault(k => k > p + 0.01) : _keyframes.Cast<double?>().LastOrDefault(k => k < p - 0.01);
        Jump(t ?? (dir > 0 ? _info.Duration : 0));
    }

    private void JumpCut(int dir)
    {
        if (_info == null) return;
        double p = Pos;
        var cuts = (Advanced ? Edit.Segments : Timeline.Selected is { } only ? [only] : []).SelectMany(s => new[] { s.Start, s.End }).Concat([0, _info.Duration]);
        double? t = dir > 0 ? cuts.Where(c => c > p + 0.01).Cast<double?>().Min() : cuts.Where(c => c < p - 0.01).Cast<double?>().Max();
        if (t is { } to) Jump(to);
    }

    // Goes somewhere because the user asked to, which starts what's playing over from there.
    private void Jump(double t)
    {
        _playUntil = null;
        _playing = Advanced ? Edit.At(t) : null;
        SeekTo(t);
    }

    private void Play_Click(object s, RoutedEventArgs e) => TogglePlay();
    private void StepBack_Click(object s, RoutedEventArgs e) => Step(-1);
    private void StepFwd_Click(object s, RoutedEventArgs e) => Step(1);
    private void PrevKey_Click(object s, RoutedEventArgs e) => JumpKey(-1);
    private void NextKey_Click(object s, RoutedEventArgs e) => JumpKey(1);
    private void Defocus() => VideoHost.Focus(FocusState.Programmatic);

    // Before what is in a panel is replaced. Otherwise the focus jumps to the first button in the window, with a box around it.
    private void Leave(DependencyObject panel) { if (Root.XamlRoot is { } root && Inside(FocusManager.GetFocusedElement(root), panel)) Defocus(); }

    private bool _zooming;
    private void Zoom_ValueChanged(object s, RangeBaseValueChangedEventArgs e) { if (_ready && !_zooming) Timeline.Zoom = Math.Pow(200, e.NewValue / 100); }
    private void ZoomOut_Click(object s, RoutedEventArgs e) => ZoomSlider.Value = 0;
    private void Keyframes_Click(object s, RoutedEventArgs e) => ToggleKeyframes();
    private void ToggleKeyframes() => Timeline.ShowKeyframes = KeyframesButton.Active = !KeyframesButton.Active;
    private void ZoomBy(int dir) { if (Advanced && _clip != null) ZoomSlider.Value += dir * 8; }

    // Segments

    private double SnapT(double t) => _info == null ? t : Math.Min(_info.Duration, Math.Round(t * _info.Fps) / _info.Fps);

    private void SetIn_Click(object s, RoutedEventArgs e) => SetEdge(true);
    private void SetOut_Click(object s, RoutedEventArgs e) => SetEdge(false);
    private void AddSegment_Click(object s, RoutedEventArgs e) => AddSegment();
    private void Split_Click(object s, RoutedEventArgs e) => Split();

    private void SetEdge(bool start)
    {
        if (_info == null) return;
        double t = SnapT(Pos), last = SnapT(_info.Duration) - Edit.Shortest;
        string wrong = start ? "start must be before end" : "end must be after start";
        if ((Advanced ? Edit.ForEdge(t, start) : CurrentSeg) is not { } seg) { Toast(wrong); return; }
        var (from, to) = Edit.Room(seg, _info.Duration);
        if (start ? t >= seg.End - Edit.Shortest : t <= seg.Start + Edit.Shortest) { Toast(wrong); return; }
        if (start ? t < from - 0.001 : t > to + 0.001) { Toast("another segment is there. see advanced mode"); return; }
        // The last frame can't be reached exactly, so close to the end counts as the end.
        Do(() =>
        {
            if (start) seg.Start = Math.Max(from, t); else seg.End = t >= last ? to : Math.Min(to, t);
            Timeline.Selected = seg;
        });
    }

    private void AddSegment()
    {
        if (_info == null || !Advanced) return;
        double t = SnapT(Pos);
        if (!Edit.CanAdd(t, _info.Duration)) { Toast("already in a segment"); return; }
        Do(() =>
        {
            Timeline.Selected = Edit.Add(t, Math.Max(1, _info.Duration * 0.05), _info.Duration);
            Timeline.Picked = null;
        });
    }

    private void Split()
    {
        if (_info == null || !Advanced) return;
        double t = SnapT(Pos);
        Do(() =>
        {
            if (Edit.Split(t) is { } right) Timeline.Selected = right;
            else Toast("not in a segment");
        });
    }

    private void PlaySegment(CutSegment? seg)
    {
        if (_info == null || seg == null) return;
        _playing = null; _boost = 1;
        SeekTo(seg.Start);
        _playUntil = seg.End;
        Play();
    }

    private void SelectSegment(CutSegment seg)
    {
        Timeline.Selected = seg;
        if (!(Pos >= seg.Start - 0.001 && Pos < seg.End)) Jump(seg.Start);
        ShowPanel();
    }

    private void RemoveSegment(CutSegment? seg)
    {
        if (seg == null || !Advanced) return;
        if (Edit.Segments.Count == 1) { Toast("can't remove the only segment"); return; }
        int i = Edit.Segments.IndexOf(seg);
        Do(() =>
        {
            Edit.Remove(seg);
            if (_playing == seg) _playing = null;
            if (Timeline.Selected == seg) Timeline.Selected = Edit.Segments[Math.Min(i, Edit.Segments.Count - 1)];
        });
    }

    private void DeleteSelected()
    {
        if (!Advanced || _clip == null) return;
        if (Timeline.Picked is { } e) RemoveEffect(e); else RemoveSegment(Timeline.Selected);
    }

    // Notices and questions

    private void Toast(string text, string? action = null, Action? act = null)
    {
        NoticeText.Text = text;
        _noticeAction = act;
        NoticeAction.Label = action ?? "";
        NoticeAction.Visibility = If(act != null);
        Notice.Visibility = Visibility.Visible;
        _noticeTimer.Stop();
        _noticeTimer.Interval = TimeSpan.FromSeconds(act != null ? 20 : 6);
        _noticeTimer.Start();
    }

    private void CloseNotice() { _noticeTimer.Stop(); Notice.Visibility = Visibility.Collapsed; _noticeAction = null; }
    private void NoticeClose_Click(object s, RoutedEventArgs e) => CloseNotice();
    private void NoticeAction_Click(object s, RoutedEventArgs e) { var act = _noticeAction; CloseNotice(); act?.Invoke(); }

    private static void ShowInFolder(string? path) { if (path != null && File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\""); }

    private Task _dialog = Task.CompletedTask;

    // Only one can be open at a time, so they wait for each other.
    private async Task<ContentDialogResult> Ask(string title, object content, string yes, string other = "", string close = "cancel", bool safe = false)
    {
        while (!_dialog.IsCompleted) await _dialog;
        var done = new TaskCompletionSource();
        _dialog = done.Task;
        try
        {
            return await new ContentDialog
            {
                Resources = { ["ContentDialogMinHeight"] = 0.0 },
                XamlRoot = Root.XamlRoot, Title = new TextBlock { Text = title, FontFamily = Kit.Font("PoppinsBold"), FontSize = 15, TextWrapping = TextWrapping.Wrap },
                Content = content is "" ? null : content is string s ? new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap, FontFamily = Kit.Font("PoppinsLight"), IsTextSelectionEnabled = true } : content,
                PrimaryButtonText = yes, SecondaryButtonText = other, CloseButtonText = close, RequestedTheme = ElementTheme.Dark,
                DefaultButton = yes == "" ? ContentDialogButton.Close : safe ? ContentDialogButton.Close : ContentDialogButton.Primary,
            }.ShowAsync();
        }
        finally { done.SetResult(); Defocus(); }
    }

    private Task ShowError(string title, string message)
    {
        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontFamily = Kit.Font("PoppinsLight"), FontSize = 12 };
        return Ask(title, new ScrollViewer { Content = text, MaxHeight = 360 }, "", close: "close");
    }

    private void NextTab(int by) { if (_clip != null && _tabs.Count > 1) _ = ActivateAsync(_tabs[(_tabs.IndexOf(_clip) + by + _tabs.Count) % _tabs.Count]); }

    // Leaves one thing at a time.
    private void Escape()
    {
        if (FocusManager.GetFocusedElement(Root.XamlRoot) is TimeBox box) box.Revert();
        else if (_tile != null) EndTile(false);
        else if (Pop.Visibility == Visibility.Visible) ClosePop();
        else if (Full) ToggleFull();
        else if (Timeline.Picked != null) PickEffect(null);
        Defocus();
    }
}
