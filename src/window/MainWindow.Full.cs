using zip.Controls;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace zip;

// Full screen, clicks on the video, typing a time, and the menu for what there's no room for.
public sealed partial class MainWindow
{
    private bool Full => AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
    private DispatcherQueueTimer _deckTimer = null!;
    private bool _deckOut, _overDeck, _popWasOpen;
    private Point _pointer;

    private void InitFull()
    {
        _deckTimer = DispatcherQueue.CreateTimer();
        (_deckTimer.Interval, _deckTimer.IsRepeating) = (TimeSpan.FromSeconds(2.5), false);
        _deckTimer.Tick += (_, _) =>
        {
            if (_overDeck || Timeline.Dragging) { _deckTimer.Start(); return; }
            _deckOut = false;
            ApplyLayout();
        };
        AppWindow.Changed += (_, e) => { if (e.DidPresenterChange) ApplyFull(); };
        Root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            if (!Full) return;
            var p = e.GetCurrentPoint(Root).Position;
            // Things moving under a still pointer count as moves too.
            if (Math.Abs(p.X - _pointer.X) + Math.Abs(p.Y - _pointer.Y) < 3) return;
            _pointer = p;
            ShowDeck();
        }), true);
    }

    private void ToggleFull()
    {
        if (!Full && _clip == null) return;
        AppWindow.SetPresenter(Full ? AppWindowPresenterKind.Default : AppWindowPresenterKind.FullScreen);
        ApplyFull();
    }

    // Only the video, and the controls over it for as long as the mouse moves.
    private void ApplyFull()
    {
        bool full = Full;
        TopBar.Visibility = If(!full);
        TopRow.Height = new GridLength(full ? 0 : 48);
        Grid.SetRow(Deck, full ? 1 : 2);
        Deck.VerticalAlignment = full ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
        Notice.VerticalAlignment = full ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        _deckOut = _overDeck = false;
        _deckTimer.Stop();
        if (full) ClosePop();
        ApplyLayout();
        Defocus();
    }

    private void ShowDeck()
    {
        _deckTimer.Stop(); _deckTimer.Start();
        if (_deckOut) return;
        _deckOut = true;
        ApplyLayout();
    }

    private void Deck_PointerEntered(object s, PointerRoutedEventArgs e) => _overDeck = true;
    private void Deck_PointerExited(object s, PointerRoutedEventArgs e) => _overDeck = false;

    // A click plays or pauses, unless it was for something else: a button, a box, or leaving what's selected or open.
    private bool OnVideo(object source) => _clip != null && !Inside<FlatButton>(source, VideoHost) && !Inside<Mark>(source, VideoHost) && !Inside(source, Notice);
    private bool _toggled, _wasPlaying;
    private double _tappedAt;

    private void Video_PointerPressed(object s, PointerRoutedEventArgs e) { if (!Inside(e.OriginalSource, Notice)) Defocus(); }

    private void Video_Tapped(object s, TappedRoutedEventArgs e)
    {
        _toggled = false;
        if (!OnVideo(e.OriginalSource) || _popWasOpen) return;
        if (Timeline.Picked != null) { PickEffect(null); return; }
        (_toggled, _wasPlaying, _tappedAt) = (true, IsPlaying, Pos);
        TogglePlay();
    }

    private void Video_DoubleTapped(object s, DoubleTappedRoutedEventArgs e)
    {
        if (!OnVideo(e.OriginalSource)) return;
        // The first click of the two has already played or paused it.
        if (_toggled && _wasPlaying) { if (!IsPlaying) TogglePlay(); }
        else if (_toggled) { _playWhenReady = false; StopAt(_tappedAt); }
        _toggled = false;
        ToggleFull();
    }

    // Typing a time to go to

    private void Time_Tapped(object s, TappedRoutedEventArgs e)
    {
        if (_info == null) return;
        TimeEdit.Shows = () => TimeText.Text;
        TimeEdit.Sets = t => Jump(Math.Min(t, _info?.Duration ?? 0));
        TimeEdit.Left = () => { TimeEdit.Visibility = Visibility.Collapsed; TimeText.Visibility = Visibility.Visible; };
        TimeEdit.Entered = Defocus;
        TimeEdit.Text = TimeText.Text;
        TimeText.Visibility = Visibility.Collapsed;
        TimeEdit.Visibility = Visibility.Visible;
        TimeEdit.UpdateLayout();
        TimeEdit.Focus(FocusState.Programmatic);
    }

    // What doesn't fit in the bar

    private void More_Click(object s, RoutedEventArgs e)
    {
        var list = new StackPanel();
        var flyout = new Flyout { Content = list };
        void Item(FlatButton button, string label, Action act)
        {
            if (button.Visibility == Visibility.Visible) return;
            var b = Kit.TextButton(label, () => { flyout.Hide(); act(); });
            (b.HorizontalAlignment, b.IsEnabled) = (HorizontalAlignment.Left, button.IsEnabled);
            list.Children.Add(b);
        }
        Item(NewButton, Tip("new"), AddSegment);
        Item(RedoButton, Tip("redo"), () => StepHistory(false));
        Item(PrevKeyButton, Tip("prevkey"), () => JumpKey(-1));
        Item(NextKeyButton, Tip("nextkey"), () => JumpKey(1));
        Item(KeyframesButton, KeyframesButton.Active ? "hide keyframes" : "show keyframes", ToggleKeyframes);
        Item(SnapshotButton, Tip("snapshot"), () => _ = SnapshotAsync());
        if (ZoomGroup.Visibility != Visibility.Visible) list.Children.Add(Kit.Slide("zoom", 92, 0, 100, 0.5, ZoomSlider.Value, v => $"{v:0}%", v => ZoomSlider.Value = v));
        if (VolumeSlider.Visibility != Visibility.Visible) list.Children.Add(Kit.Slide("volume", 92, 0, 100, 1, VolumeSlider.Value, v => $"{v:0}%", v => VolumeSlider.Value = v));
        flyout.ShowAt(MoreButton);
    }
}
