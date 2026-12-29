using zip.Controls;
using zip.Models;
using zip.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using Windows.System;

namespace zip;

// Undo, project files, and bringing back the last session.
public sealed partial class MainWindow
{
    private Microsoft.UI.Dispatching.DispatcherQueueTimer _editTimer = null!;
    private List<SessionTab> _lastSession = [];
    private bool _loading, _offeredRestore;
    private bool Dragging => Timeline.Dragging || _marks.Values.Any(m => m.Held);

    private void InitState()
    {
        _editTimer = DispatcherQueue.CreateTimer();
        _editTimer.Interval = TimeSpan.FromMilliseconds(400);
        _editTimer.IsRepeating = false;
        _editTimer.Tick += (_, _) => { if (Dragging) Touch(); else CommitEdit(); };
        _lastSession = ProjectFile.LoadSession().Where(t => t.State != null).ToList();
        RestoreButton.Visibility = If(_lastSession.Count > 0);
        UpdateUndoButtons();
    }

    // Called after anything changes. A run of quick changes, like dragging a slider, becomes one undo step.
    private void Touch()
    {
        if (_loading || _clip == null || _editTimer == null) return;
        _editTimer.Stop(); _editTimer.Start();
    }

    private void CommitEdit()
    {
        _editTimer.Stop();
        if (_loading || _clip is not { Info: not null } clip) return;
        foreach (var p in clip.Parts) clip.Known[p.Path] = p;
        var now = ProjectFile.Capture(clip.Parts.Select(p => p.Path), clip.Edit);
        int selected = Timeline.Selected is { } s ? clip.Edit.Segments.IndexOf(s) : -1;
        if (now != clip.State)
        {
            if (clip.State != null) { clip.Undo.Push((clip.State, clip.StateSelected)); clip.Redo.Clear(); }
            clip.State = now;
            ShowTitle(clip);
            SaveSession();
            _ = MeasureLoudnessAsync();
        }
        clip.StateSelected = selected;
        UpdateUndoButtons();
    }

    private void UpdateUndoButtons()
    {
        UndoButton.IsEnabled = _clip?.Undo.Count > 0;
        RedoButton.IsEnabled = _clip?.Redo.Count > 0;
    }

    // Makes one change that can be undone.
    private void Do(Action change)
    {
        if (_clip == null || _loading) return;
        CommitEdit();
        change();
        Edit.Sync();
        Edit.Tidy();
        ShowPanel();
        ShowEdit();
        CommitEdit();
    }

    // Called after anything about the cuts or effects changes, to show it everywhere but in the panel, where the change may be coming from.
    private void ShowEdit()
    {
        if (!_ready) return;
        Edit.Sync();
        Timeline.Refresh();
        Timeline.SnapToKeyframes = _options.Mode == CutMode.Lossless && !(Advanced && Encodes);
        ShowPoints();
        if (_info != null) ShowPosition(Pos); else { ShowPicture(0); ShowSound(0); }
        ShowPop();
        Touch();
    }

    private void Undo_Click(object s, RoutedEventArgs e) => StepHistory(true);
    private void Redo_Click(object s, RoutedEventArgs e) => StepHistory(false);

    private void StepHistory(bool back)
    {
        if (_clip is not { } clip || _loading || Dragging) return;
        if (_busy) { Toast("wait for the export"); return; }
        CommitEdit();
        var (from, to) = back ? (clip.Undo, clip.Redo) : (clip.Redo, clip.Undo);
        if (clip.State == null || !from.TryPop(out var target)) return;
        to.Push((clip.State, clip.StateSelected));

        var state = ProjectFile.Parse(target.state);
        bool partsChanged = !state.Files.SequenceEqual(clip.Parts.Select(p => p.Path));
        if (partsChanged)
            clip.Parts = state.Files.Select(f => clip.Known[f]).Select(k => new Part(k.Path) { Info = k.Info, Keyframes = k.Keyframes, Cache = k.Cache }).ToList();
        var picked = Timeline.Picked;
        int at = picked == null ? -1 : clip.Edit.Effects.IndexOf(picked);
        _loading = true;
        try
        {
            double pos = Pos;
            _info = clip.Relayout();
            clip.Edit = ProjectFile.EditOf(state);
            _playing = null; _playUntil = null;
            Timeline.Picked = null;
            Timeline.Edit = clip.Edit;
            Timeline.Selected = clip.Edit.Segments.ElementAtOrDefault(target.selected) ?? clip.Edit.Segments.FirstOrDefault();
            // The effect that was open stays open if it's still there.
            if (at >= 0 && clip.Edit.Effects.ElementAtOrDefault(at) is { } same && same.Kind == picked!.Kind) Timeline.Picked = same;
            if (partsChanged)
            {
                _mp.Pause();
                pos = Math.Min(pos, _info.Duration);
                var (idx, local) = clip.Locate(pos);
                SetPart(idx, local, false);
                PartsChanged(clip);
            }
            else ShowPanel();
            ShowEdit();
        }
        finally { _loading = false; }
        clip.State = target.state; clip.StateSelected = target.selected;
        ShowTitle(clip);
        UpdateUndoButtons();
        SaveSession();
        _ = MeasureLoudnessAsync();
    }

    private static bool Dirty(Clip c) => c.ProjectPath != null && c.State != null && c.State != c.SavedState;

    private static string ClipName(Clip c) =>
        (c.ProjectPath != null ? Path.GetFileNameWithoutExtension(c.ProjectPath) : Path.GetFileName(c.Path) + (c.IsProject ? $" +{c.Parts.Count - 1}" : "")) + (Dirty(c) ? " •" : "");

    private void ShowTitle(Clip clip)
    {
        var name = ClipName(clip);
        AppWindow.Title = name + " - zip";
        if (Tabs.Children.ElementAtOrDefault(_tabs.IndexOf(clip)) is FlatButton tab) { tab.Label = name; ToolTipService.SetToolTip(tab, clip.ProjectPath ?? clip.Path); }
    }

    private async Task SaveProjectAsync(bool pickName)
    {
        if (_clip is not { } clip || _loading) return;
        CommitEdit();
        if (clip.State is not { } state) return;
        var path = clip.ProjectPath;
        if (pickName || path == null)
        {
            var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.VideosLibrary, SuggestedFileName = Path.GetFileNameWithoutExtension(path ?? clip.Path) };
            WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);
            picker.FileTypeChoices.Add("zip project", [ProjectFile.Extension]);
            if (await picker.PickSaveFileAsync() is not { } file) return;
            path = file.Path;
        }
        try
        {
            ProjectFile.Save(path, state);
            clip.ProjectPath = path; clip.SavedState = state;
            ShowTitle(clip);
            SaveSession();
            Toast("project saved");
        }
        catch (Exception ex) { await ShowError("can't save the project", ex.Message); }
    }

    private async Task OpenProjectAsync(string path)
    {
        if (_tabs.FirstOrDefault(c => string.Equals(c.ProjectPath, path, StringComparison.OrdinalIgnoreCase)) is { } open) { _ = ActivateAsync(open); return; }
        try
        {
            var state = ProjectFile.Load(path);
            async Task<string?> Find(string file, string what, string skip)
            {
                if (await Ask("can't find " + Path.GetFileName(file), file, "find it", close: skip) != ContentDialogResult.Primary) return null;
                return (await Pick(new FileOpenPicker(), what == "song" ? SongExts : MediaExts))?.Path;
            }
            for (int i = 0; i < state.Files.Count; i++)
                if (!File.Exists(state.Files[i]))
                {
                    if (await Find(state.Files[i], "video", "cancel") is not { } found) return;
                    state.Files[i] = found;
                }
            foreach (var lost in state.Effects.Where(e => !string.IsNullOrEmpty(e.Track) && !File.Exists(e.Track)).GroupBy(e => e.Track!, StringComparer.OrdinalIgnoreCase).ToList())
                if (await Find(lost.Key, "song", "skip") is { } song)
                    foreach (var e in lost) e.Track = song;
            var clip = ClipFrom(state, path, 0, 0);
            clip.SavedState = clip.State;
            _tabs.Add(clip);
            await ActivateAsync(clip);
        }
        catch (Exception ex) { await ShowError("can't open " + Path.GetFileName(path), ex.Message); }
    }

    private static Clip ClipFrom(ProjectState state, string? projectPath, int selected, double position)
    {
        var edit = ProjectFile.EditOf(state);
        return new Clip(state.Files[0])
        {
            Parts = state.Files.Select(f => new Part(f)).ToList(), Edit = edit, Selected = Math.Max(0, selected), Position = position, ProjectPath = projectPath,
            State = ProjectFile.Capture(state.Files, edit), StateSelected = Math.Max(0, selected),
        };
    }

    // The same edits always have to give the same text, also when an older version wrote it.
    private static string? Renew(string? text)
    {
        if (text == null) return null;
        try { var state = ProjectFile.Parse(text); return ProjectFile.Capture(state.Files, ProjectFile.EditOf(state)); }
        catch { return text; }
    }

    private void SaveSession()
    {
        if (!_started) return;
        var tabs = new List<SessionTab>();
        foreach (var c in _tabs)
        {
            bool shown = c == _clip && !_loading;
            if (c.State is not { } state) continue;
            tabs.Add(new SessionTab
            {
                State = state, SavedState = c.SavedState, ProjectPath = c.ProjectPath, Edited = c.Undo.Count > 0 || c.Edited,
                Selected = c.StateSelected, Position = shown ? Pos : c.Position,
            });
        }
        // Closing everything keeps the last session, so it can still be brought back.
        if (tabs.Count == 0) return;
        // So do edits from before that nobody asked for yet.
        foreach (var t in _lastSession.Where(t => t.Edited && (t.ProjectPath == null || t.State != t.SavedState) && tabs.All(o => o.State != t.State)).Take(5).ToList())
            tabs.Add(new SessionTab { State = t.State, SavedState = t.SavedState, ProjectPath = t.ProjectPath, Edited = true, Old = true, Selected = t.Selected, Position = t.Position });
        ProjectFile.SaveSession(tabs);
    }

    private void Restore_Click(object s, RoutedEventArgs e) => RestoreSession();

    private void RestoreSession()
    {
        var session = _lastSession;
        // What can't be found now may only be on a drive that isn't connected.
        var missing = new List<SessionTab>();
        Clip? first = null;
        foreach (var t in session)
        {
            try
            {
                var state = ProjectFile.Parse(t.State!);
                if (!state.Files.All(File.Exists)) { t.Old = true; missing.Add(t); continue; }
                var clip = ClipFrom(state, t.ProjectPath, t.Selected, t.Position);
                if (_tabs.Any(c => c.State == clip.State)) continue;
                clip.Edited = t.Edited; clip.SavedState = Renew(t.SavedState);
                _tabs.Add(clip);
                first ??= clip;
            }
            catch { }
        }
        _lastSession = missing;
        RestoreButton.Visibility = If(missing.Count > 0);
        ShowPop();
        if (first != null) _ = ActivateAsync(first);
        if (missing.Count > 0) Toast(missing.Count == 1 ? "1 video not found" : $"{missing.Count} videos not found");
    }

    private void OfferRestore()
    {
        if (_offeredRestore) return;
        _offeredRestore = true;
        if (_lastSession.Any(t => t.Edited && !t.Old)) Toast("last session had edits", "restore", RestoreSession);
    }

    private async Task CheckForUpdateAsync()
    {
        if (!_settings.CheckForUpdates || DateTime.UtcNow - _settings.LastUpdateCheck < TimeSpan.FromDays(1)) return;
        try
        {
            var found = await UpdateCheck.FindNewerAsync();
            _settings.LastUpdateCheck = DateTime.UtcNow; _settings.Save();
            if (found == null) return;
            while (Notice.Visibility == Visibility.Visible || _busy) await Task.Delay(2000);
            Toast($"zip {found} is out", "get", OpenReleases);
        }
        catch { }
    }

    private static async void OpenReleases() => await Launcher.LaunchUriAsync(new Uri(UpdateCheck.ReleasesPage));
}
