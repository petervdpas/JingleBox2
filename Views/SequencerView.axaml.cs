using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Reactive;
using JingleBox2.Audio.Records;
using JingleBox2.Shortcuts;
using JingleBox2.Shortcuts.Enums;
using JingleBox2.Shortcuts.Interfaces;
using JingleBox2.Tracker;
using JingleBox2.Tracker.Records;
using JingleBox2.UI;
using JingleBox2.UI.Interfaces;
using JingleBox2.ViewModels;
using JingleBox2.ViewModels.Enums;
using JingleBox2.Views.Interfaces;

namespace JingleBox2.Views;

/// <summary>
/// The sequencer's page: hands what a hand does on the blocks and the roll to
/// <see cref="SequencerViewModel"/>, and keeps the parts outside the scroll areas level with them.
/// </summary>
public partial class SequencerView : UserControl
{
    /// <summary>The key put in the middle where a track has no notes to show: C in the fourth octave.</summary>
    private static readonly Note Middle = Note.C4;

    /// <summary>How much one step of zooming is.</summary>
    private const double ZoomStep = 1.25;

    /// <summary>The keys an octave is.</summary>
    private const int Octave = 12;

    /// <summary>How much louder a press of a key makes a note, a sixteenth of the range.</summary>
    private const int LouderStep = 8;

    /// <summary>The page being followed, or nothing.</summary>
    private SequencerViewModel? _page;

    /// <summary>Which track, slot and block the roll was last centred for.</summary>
    private (int Track, int Slot, TrackBlock? Open)? _centred;

    /// <summary>Joins the controls to each other and to the page.</summary>
    public SequencerView()
    {
        InitializeComponent();

        Lanes.LineWidth = 5;
        Roll.LineWidth = 16;

        Ruler.Marked += line => _page?.Mark(line);
        Ruler.Looped += (from, to) => _page?.Tracker.MarkLoop(from, to);
        Ruler.Picked += slot => _page?.ShowSlot(slot);
        Ruler.Asked += (slot, line) => _page?.PickSlotAt(slot, line);
        Ruler.Moved += (from, to) => _page?.MoveSlot(from, to);
        Ruler.Resized += (slot, length) => _page?.ResizeSlot(slot, length);

        Tempo.Added += line => _page?.Tracker.AddTempo(line);
        Tempo.Moved += (from, to, bpm, begins) => _page?.Tracker.MoveTempo(from, to, bpm, begins) ?? -1;
        Tempo.Removed += line => _page?.Tracker.RemoveTempo(line);

        Lanes.Pressed += (block, also) => _page?.Pick(block, also);
        Lanes.Placed += OnPlaced;
        Lanes.Moved += (by, tracks, copy) => _page?.MoveBlocks(by, tracks, copy);
        Lanes.Resized += (block, length) => _page?.ResizeBlock(block, length);
        Lanes.Trimmed += (block, start) => _page?.TrimBlock(block, start);
        Lanes.Made += OnMade;
        Lanes.Framed += blocks => _page?.PickAll(blocks);
        Lanes.KeyDown += OnLaneKey;

        RollBars.Marked += line =>
        {
            _page?.PickNoLines();
            _page?.Mark(_page.InSong(line));
        };
        RollBars.Swept += (from, to) => _page?.PickLines(from, to);
        RollBars.Asked += line => _page?.PickLinesAt(line);

        Roll.Drawn += (line, length, key) => _page?.Draw(line, length, key);
        Roll.Changed += (from, to, copy) => _page?.Change(from, to, copy);
        Roll.Removed += notes => _page?.Delete(notes);
        Roll.Picked += notes => { if (_page is { } page) page.Selected = notes; };
        Roll.Placed += line => _page?.Place(_page.InSong(line));
        Roll.Struck += (key, volume) => _page?.Strike(key, volume);
        Roll.LetGo += () => _page?.LetGo();
        Roll.KeyDown += OnRollKey;

        Velocity.Levelled += (notes, by) => _page?.Louder(notes, by);

        Keys.Struck += key => _page?.Strike(key);
        Keys.LetGo += () => _page?.LetGo();

        LaneScroll.GetObservable(ScrollViewer.OffsetProperty).Subscribe(new AnonymousObserver<Vector>(offset =>
        {
            Ruler.ScrollOffset = offset.X;
            HeaderScroll.Offset = HeaderScroll.Offset.WithY(offset.Y);
        }));

        HeaderScroll.GetObservable(ScrollViewer.OffsetProperty).Subscribe(new AnonymousObserver<Vector>(offset =>
            LaneScroll.Offset = LaneScroll.Offset.WithY(offset.Y)));

        LaneScroll.GetObservable(ScrollViewer.ViewportProperty)
            .Subscribe(new AnonymousObserver<Size>(size => Lanes.ViewWidth = size.Width));

        RollScroll.GetObservable(ScrollViewer.OffsetProperty).Subscribe(new AnonymousObserver<Vector>(offset =>
        {
            Keys.ScrollOffset = offset.Y;
            RollBars.ScrollOffset = offset.X;
        }));

        RollScroll.GetObservable(ScrollViewer.ViewportProperty)
            .Subscribe(new AnonymousObserver<Size>(_ => Centre()));

        LaneScroll.AddHandler(PointerWheelChangedEvent, OnLaneWheel, RoutingStrategies.Tunnel);
        RollScroll.AddHandler(PointerWheelChangedEvent, OnRollWheel, RoutingStrategies.Tunnel);

        SongMark.GetObservable(TimeMark.LineProperty)
            .Subscribe(new AnonymousObserver<int>(line => Follow(LaneScroll, line, Lanes.LineWidth, Lanes.IsHeld)));
        RollMark.GetObservable(TimeMark.LineProperty)
            .Subscribe(new AnonymousObserver<int>(line => Follow(RollScroll, line, Roll.LineWidth, Roll.IsHeld)));
    }

    /// <inheritdoc/>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_page is not null)
        {
            _page.PropertyChanged -= OnPage;
            _page.TrackAdded -= OnTrackAdded;
        }

        _page = DataContext as SequencerViewModel;

        if (_page is not null)
        {
            _page.PropertyChanged += OnPage;
            _page.TrackAdded += OnTrackAdded;
        }
    }

    /// <summary>
    /// Another block is centred on its notes; other notes end whatever is being drawn.
    /// </summary>
    private void OnPage(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SequencerViewModel.Notes)) Roll.End();
        if (e.PropertyName is nameof(SequencerViewModel.Slot) or nameof(SequencerViewModel.IsShown)) Centre();
    }

    /// <summary>
    /// Brings the open block into sight, up the keyboard and along: its notes, or the middle of the
    /// keyboard where it has none.
    /// </summary>
    /// <remarks>Once for each block, so an edit leaves the view where the hand is working.</remarks>
    private void Centre()
    {
        if (_page is not { IsShown: true } page || RollScroll.Viewport.Height <= 0 || Roll.IsHeld) return;

        var now = (page.Track, page.Slot, page.Open);

        if (_centred == now) return;

        bool same = _centred is { } was && was.Track == page.Track && was.Slot == page.Slot && page.Open is null;

        _centred = now;

        if (same) return;

        var there = page.Open is { } open ? page.Notes.Where(note => note.Line >= open.Line && note.Line < open.End) : page.Notes;
        var keys = there.Select(note => note.Note.Semitone).ToList();
        var key = keys.Count == 0 ? Middle : new Note((keys.Min() + keys.Max()) / 2);
        double top = PianoRollGrid.TopOf(key) - (RollScroll.Viewport.Height - PianoRollGrid.RowHeight) / 2;
        double left = RollScroll.Offset.X;

        if (page.Open is { } block)
        {
            double from = block.Line * Roll.LineWidth, to = block.End * Roll.LineWidth;

            if (from < left || to > left + RollScroll.Viewport.Width) left = Math.Max(0, from - Roll.LineWidth);
        }

        Roll.UpdateLayout();
        RollScroll.Offset = new Vector(left, Math.Max(0, top));
    }

    /// <summary>
    /// Turns a view over to where the song has got to.
    /// </summary>
    /// <remarks>Left alone while a hand has hold of something, or it would move under it.</remarks>
    private static void Follow(ScrollViewer scroll, int line, double lineWidth, bool held)
    {
        double wide = scroll.Viewport.Width, x = line * lineWidth;

        if (line < 0 || wide <= 0 || held) return;

        if (x < scroll.Offset.X || x >= scroll.Offset.X + wide) scroll.Offset = scroll.Offset.WithX(x);
    }

    /// <summary>A place among the blocks was pressed: the marker goes there and the track with it.</summary>
    private void OnPlaced(int track, int line)
    {
        if (_page is not { } page) return;

        page.Place(line);
        page.Show(track, line);
    }

    /// <summary>
    /// An empty place was double clicked: a block of notes there, or on an audio track the choice of
    /// a recording.
    /// </summary>
    private void OnMade(SongBlock block)
    {
        if (_page is not { } page) return;

        if (!page.Tracker.Song.IsAudio(block.Track))
        {
            page.Make(block);
            return;
        }

        var lines = Takes(page, block.Track, page.Marker);

        if (lines.Count == 0) page.Tracker.Status = "No recordings yet. Make one on RECORD first";
        else new MenuFlyout { ItemsSource = lines }.ShowAt(Lanes, showAtPointer: true);
    }

    /// <summary>A line of a menu for every recording there is, which puts it on a track.</summary>
    private static List<object> Takes(SequencerViewModel page, int track, int line) =>
        page.Tracker.Shelf.Select(take => (object)Line(take.Name, () => page.PutRecording(track, take, line))).ToList();

    /// <summary>Offers the recordings on the menu over an audio track, and nothing about them over any other.</summary>
    private void OnLaneMenu(object? sender, CancelEventArgs e)
    {
        bool audio = _page?.IsAudio == true;

        PutHere.IsVisible = AfterPutHere.IsVisible = audio;
        PutHere.ItemsSource = audio ? Takes(_page!, _page!.Track, _page.Marker) : null;
        PutHere.IsEnabled = PutHere.ItemCount > 0;
    }

    /// <summary>Brings the track that was just added into view, once there is room made for it.</summary>
    private void OnTrackAdded() =>
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () => LaneScroll.Offset = LaneScroll.Offset.WithY(LaneScroll.ScrollBarMaximum.Y),
            Avalonia.Threading.DispatcherPriority.Background);

    /// <summary>When a press on a recording has become a drag.</summary>
    private readonly IPointerDrag _begun = new PointerDrag();

    /// <summary>The recording in the hand, or nothing.</summary>
    private Recording? _take;

    /// <summary>Where it was picked up, in the page's own coordinates.</summary>
    private Point _takenAt;

    /// <summary>Whether it is being dragged.</summary>
    private bool _dragged;

    /// <summary>The pointer while a recording is over a place it can go, and over one it cannot.</summary>
    private static readonly Cursor Lands = new(StandardCursorType.DragCopy);

    /// <inheritdoc cref="Lands"/>
    private static readonly Cursor Refused = new(StandardCursorType.No);

    /// <summary>The pointer over a recording.</summary>
    private static readonly Cursor OverTake = new(StandardCursorType.Hand);

    /// <summary>A recording was taken hold of.</summary>
    private void OnTakePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: Recording take } row || !e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;

        _take = take;
        _takenAt = e.GetPosition(this);
        _dragged = false;

        e.Pointer.Capture(row);
        e.Handled = true;
    }

    /// <summary>It is being carried: the block it would be is shown where it would land.</summary>
    private void OnTakeMoved(object? sender, PointerEventArgs e)
    {
        if (_take is not { } take || _page is not { } page || sender is not Control row) return;

        var at = e.GetPosition(this);

        _dragged |= _begun.Begun(_takenAt.X, _takenAt.Y, at.X, at.Y);

        if (!_dragged) return;

        bool inside = new Rect(LaneScroll.Bounds.Size).Contains(e.GetPosition(LaneScroll));

        Lanes.Landing = inside && Lanes.PlaceAt(e.GetPosition(Lanes)) is { } place && page.Tracker.Song.IsAudio(place.Track)
            ? new SongBlock(place.Track, place.Line, page.LinesOf(take))
            : null;

        row.Cursor = Lanes.Landing is null ? Refused : Lands;
    }

    /// <summary>It was let go, on an audio track or on nothing.</summary>
    private void OnTakeReleased(object? sender, PointerReleasedEventArgs e)
    {
        var (take, landing, dragged) = (_take, Lanes.Landing, _dragged);

        LetTakeGo(sender);
        e.Pointer.Capture(null);

        if (take is null || !dragged || _page is not { } page) return;

        if (landing is { } there) page.PutRecording(there.Track, take, there.Start);
        else page.Tracker.Status = "Recordings go on an audio track: add one with + Audio";
    }

    /// <summary>It was taken away by something else, which puts it nowhere.</summary>
    private void OnTakeLost(object? sender, PointerCaptureLostEventArgs e) => LetTakeGo(sender);

    /// <summary>Puts down whatever recording was in the hand.</summary>
    private void LetTakeGo(object? row)
    {
        _take = null;
        _dragged = false;
        Lanes.Landing = null;

        if (row is Control there) there.Cursor = OverTake;
    }

    /// <summary>The letters, played on the track being worked on.</summary>
    private readonly ITypedNotes _typed = new TypedNotes();

    /// <summary>The pattern's keys, of which the octave's are answered here too.</summary>
    private static readonly IPatternKeys Pattern = new PatternKeys();

    /// <summary>The window whose keys are being heard while this page is on screen.</summary>
    private TopLevel? _window;

    /// <inheritdoc/>
    /// <remarks>
    /// The keys are heard on the window, since the letters play whatever on this page was clicked
    /// last, and right after the page is opened nothing on it has the keyboard yet.
    /// </remarks>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        _window = TopLevel.GetTopLevel(this);
        _window?.AddHandler(KeyDownEvent, OnLetterDown, RoutingStrategies.Bubble);
        _window?.AddHandler(KeyUpEvent, OnLetterUp, RoutingStrategies.Tunnel, handledEventsToo: true);

        if (_window is Window window) window.Deactivated += OnLettersLost;
    }

    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        _window?.RemoveHandler(KeyDownEvent, OnLetterDown);
        _window?.RemoveHandler(KeyUpEvent, OnLetterUp);

        if (_window is Window window) window.Deactivated -= OnLettersLost;

        _window = null;
        OnLettersLost(null, EventArgs.Empty);
    }

    /// <summary>A letter plays the track being worked on, and the octave's keys move the letters.</summary>
    /// <remarks>
    /// Not while something is being typed. A held key counts once here: on a page with no lines to
    /// step down, its repeats would only write the same note over and over while record is armed.
    /// </remarks>
    private void OnLetterDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _page is not { IsShown: true } page || _window is null || DeckKeys.Focused(_window)) return;

        switch (Pattern.Find(e.Key, e.KeyModifiers))
        {
            case PatternAction.OctaveUp: StepOctave(page, 1); e.Handled = true; return;
            case PatternAction.OctaveDown: StepOctave(page, -1); e.Handled = true; return;
        }

        if (e.KeyModifiers == KeyModifiers.None && _typed.Press(e.Key, page.Tracker, repeats: false)) e.Handled = true;
    }

    /// <summary>Moves the letters an octave and says which one they are in, since this page does not show it.</summary>
    private static void StepOctave(SequencerViewModel page, int by)
    {
        page.Tracker.StepOctave(by);
        page.Tracker.Status = "The letters play from octave " + page.Tracker.Octave;
    }

    /// <summary>The key came up, wherever the keyboard went since.</summary>
    private void OnLetterUp(object? sender, KeyEventArgs e)
    {
        if (_page is { } page) _typed.Let(e.Key, page.Tracker);
    }

    /// <summary>The page or the window went, and with it the keys coming up.</summary>
    private void OnLettersLost(object? sender, EventArgs e)
    {
        if (_page is { } page) _typed.LetAll(page.Tracker);
    }

    /// <summary>What the keys do while the blocks have the keyboard.</summary>
    private void OnLaneKey(object? sender, KeyEventArgs e)
    {
        if (_page is not { } page) return;

        int step = Lanes.Step;

        Action? wanted = (e.Key, e.KeyModifiers) switch
        {
            (Key.Delete or Key.Back, KeyModifiers.None) => page.DeleteBlocks,
            (Key.C, KeyModifiers.Control) => page.CopyBlocks,
            (Key.X, KeyModifiers.Control) => page.CutBlocks,
            (Key.V, KeyModifiers.Control) => page.PasteBlocks,
            (Key.D, KeyModifiers.Control) => page.RepeatBlocks,
            (Key.E, KeyModifiers.Control) => page.SplitBlocks,
            (Key.A, KeyModifiers.Control) => () => page.PickAll(page.Blocks.Select(one => one.Block).ToList()),
            (Key.Escape, KeyModifiers.None) => () => page.Pick(null),
            (Key.Left, KeyModifiers.None) => () => page.MoveBlocks(-step, 0, copy: false),
            (Key.Right, KeyModifiers.None) => () => page.MoveBlocks(step, 0, copy: false),
            (Key.Up, KeyModifiers.None) => () => page.MoveBlocks(0, -1, copy: false),
            (Key.Down, KeyModifiers.None) => () => page.MoveBlocks(0, 1, copy: false),
            (Key.Up, KeyModifiers.Shift) => () => page.TransposeBlocks(Octave),
            (Key.Down, KeyModifiers.Shift) => () => page.TransposeBlocks(-Octave),
            _ => null
        };

        Answer(e, wanted);
    }

    /// <summary>How far Alt and an arrow move a note off the grid, in lines.</summary>
    private const double DriftStep = 1.0 / 16;

    /// <summary>What the keys do while the roll has the keyboard.</summary>
    /// <remarks>The tools go with shift, because a letter on its own is a note.</remarks>
    private void OnRollKey(object? sender, KeyEventArgs e)
    {
        if (_page is not { } page) return;

        Action? wanted = (e.Key, e.KeyModifiers) switch
        {
            (Key.Delete or Key.Back, KeyModifiers.None) => () => page.Delete(page.Selected),
            (Key.C, KeyModifiers.Control) => page.CopyNotes,
            (Key.X, KeyModifiers.Control) => page.CutNotes,
            (Key.V, KeyModifiers.Control) => page.PasteNotes,
            (Key.D, KeyModifiers.Control) => page.RepeatNotes,
            (Key.A, KeyModifiers.Control) => page.SelectAll,
            (Key.E, KeyModifiers.Control) => page.SplitNotes,
            (Key.J, KeyModifiers.Control) => page.JoinNotes,
            (Key.L, KeyModifiers.Shift) => page.Legato,
            (Key.Q, KeyModifiers.Shift) => () => page.QuantizeCommand.Execute(null),
            (Key.B, KeyModifiers.Shift) => () => page.Turn(RollTool.Draw),
            (Key.E, KeyModifiers.Shift) => () => page.Turn(RollTool.Erase),
            (Key.V, KeyModifiers.Shift) => () => page.Tool = RollTool.Select,
            (Key.Escape, KeyModifiers.None) => () =>
            {
                page.Tool = RollTool.Select;
                page.Selected = Array.Empty<RollNote>();
            },
            (Key.Left, KeyModifiers.Alt) => () => page.Drift(-DriftStep),
            (Key.Right, KeyModifiers.Alt) => () => page.Drift(DriftStep),
            (Key.Left, KeyModifiers.Shift) => () => page.Lengthen(-1),
            (Key.Right, KeyModifiers.Shift) => () => page.Lengthen(1),
            (Key.Up, KeyModifiers.Control) => () => page.Louder(page.Selected, LouderStep),
            (Key.Down, KeyModifiers.Control) => () => page.Louder(page.Selected, -LouderStep),
            (Key.Left, KeyModifiers.None) => () => page.Nudge(-1, 0),
            (Key.Right, KeyModifiers.None) => () => page.Nudge(1, 0),
            (Key.Up, KeyModifiers.None) => () => page.Nudge(0, 1),
            (Key.Down, KeyModifiers.None) => () => page.Nudge(0, -1),
            (Key.Up, KeyModifiers.Shift) => () => page.Nudge(0, Octave),
            (Key.Down, KeyModifiers.Shift) => () => page.Nudge(0, -Octave),
            _ => null
        };

        Answer(e, wanted);
    }

    /// <summary>Does what a key asks for and keeps the key from the scroll area behind.</summary>
    private static void Answer(KeyEventArgs e, Action? wanted)
    {
        if (wanted is null) return;

        wanted();
        e.Handled = true;
    }

    /// <summary>Control and the wheel zoom the blocks round the pointer.</summary>
    private void OnLaneWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Control) return;

        ZoomLanes(Math.Pow(ZoomStep, Math.Sign(e.Delta.Y)), e.GetPosition(LaneScroll).X);
        e.Handled = true;
    }

    /// <summary>And the notes on the roll.</summary>
    private void OnRollWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Control) return;

        ZoomRoll(Math.Pow(ZoomStep, Math.Sign(e.Delta.Y)), e.GetPosition(RollScroll).X);
        e.Handled = true;
    }

    /// <summary>Draws the blocks wider or narrower, the line at a place in the view staying there.</summary>
    private void ZoomLanes(double by, double at)
    {
        double line = (LaneScroll.Offset.X + at) / Lanes.LineWidth;

        Lanes.LineWidth = Math.Clamp(Lanes.LineWidth * by, 0.5, 40);
        Lanes.UpdateLayout();
        LaneScroll.Offset = LaneScroll.Offset.WithX(Math.Max(0, line * Lanes.LineWidth - at));
    }

    /// <summary>The same for the roll.</summary>
    private void ZoomRoll(double by, double at)
    {
        double line = (RollScroll.Offset.X + at) / Roll.LineWidth;

        Roll.LineWidth = Math.Clamp(Roll.LineWidth * by, 3, 80);
        Roll.UpdateLayout();
        RollScroll.Offset = RollScroll.Offset.WithX(Math.Max(0, line * Roll.LineWidth - at));
    }

    /// <summary>The buttons over the blocks.</summary>
    private void OnLanesIn(object? sender, RoutedEventArgs e) => ZoomLanes(ZoomStep, 0);

    /// <inheritdoc cref="OnLanesIn"/>
    private void OnLanesOut(object? sender, RoutedEventArgs e) => ZoomLanes(1 / ZoomStep, 0);

    /// <summary>The buttons over the roll.</summary>
    private void OnRollIn(object? sender, RoutedEventArgs e) => ZoomRoll(ZoomStep, 0);

    /// <inheritdoc cref="OnRollIn"/>
    private void OnRollOut(object? sender, RoutedEventArgs e) => ZoomRoll(1 / ZoomStep, 0);

    /// <summary>The lines of the menu over the blocks.</summary>
    private void OnRepeatBlocks(object? sender, RoutedEventArgs e) => _page?.RepeatBlocks();

    /// <inheritdoc cref="OnRepeatBlocks"/>
    private void OnSplitBlocks(object? sender, RoutedEventArgs e) => _page?.SplitBlocks();

    /// <inheritdoc cref="OnRepeatBlocks"/>
    private void OnCutBlocks(object? sender, RoutedEventArgs e) => _page?.CutBlocks();

    /// <inheritdoc cref="OnRepeatBlocks"/>
    private void OnCopyBlocks(object? sender, RoutedEventArgs e) => _page?.CopyBlocks();

    /// <inheritdoc cref="OnRepeatBlocks"/>
    private void OnPasteBlocks(object? sender, RoutedEventArgs e) => _page?.PasteBlocks();

    /// <inheritdoc cref="OnRepeatBlocks"/>
    private void OnDeleteBlocks(object? sender, RoutedEventArgs e) => _page?.DeleteBlocks();

    /// <inheritdoc cref="OnRepeatBlocks"/>
    private void OnBlocksUp(object? sender, RoutedEventArgs e) => _page?.TransposeBlocks(1);

    /// <inheritdoc cref="OnRepeatBlocks"/>
    private void OnBlocksDown(object? sender, RoutedEventArgs e) => _page?.TransposeBlocks(-1);

    /// <inheritdoc cref="OnRepeatBlocks"/>
    private void OnBlocksOctaveUp(object? sender, RoutedEventArgs e) => _page?.TransposeBlocks(Octave);

    /// <inheritdoc cref="OnRepeatBlocks"/>
    private void OnBlocksOctaveDown(object? sender, RoutedEventArgs e) => _page?.TransposeBlocks(-Octave);

    /// <summary>Cuts the picked notes.</summary>
    private void OnCutNotes(object? sender, RoutedEventArgs e) => _page?.CutNotes();

    /// <summary>Copies the picked notes.</summary>
    private void OnCopyNotes(object? sender, RoutedEventArgs e) => _page?.CopyNotes();

    /// <summary>Puts the copied notes down at the marker.</summary>
    private void OnPasteNotes(object? sender, RoutedEventArgs e) => _page?.PasteNotes();

    /// <summary>Repeats the picked notes after themselves.</summary>
    private void OnRepeatNotes(object? sender, RoutedEventArgs e) => _page?.RepeatNotes();

    /// <summary>Takes the picked notes out.</summary>
    private void OnDeleteNotes(object? sender, RoutedEventArgs e) => _page?.Delete(_page.Selected);

    /// <summary>Picks every note.</summary>
    private void OnAllNotes(object? sender, RoutedEventArgs e) => _page?.SelectAll();

    /// <summary>Holds each note until the next.</summary>
    private void OnLegato(object? sender, RoutedEventArgs e) => _page?.Legato();

    /// <summary>Cuts notes in two at the marker.</summary>
    private void OnSplitNotes(object? sender, RoutedEventArgs e) => _page?.SplitNotes();

    /// <summary>Makes notes on one key into one.</summary>
    private void OnJoinNotes(object? sender, RoutedEventArgs e) => _page?.JoinNotes();

    /// <summary>Moves the picked notes an octave up.</summary>
    private void OnOctaveUp(object? sender, RoutedEventArgs e) => _page?.Nudge(0, Octave);

    /// <summary>Moves the picked notes an octave down.</summary>
    private void OnOctaveDown(object? sender, RoutedEventArgs e) => _page?.Nudge(0, -Octave);

    /// <summary>A header was pressed, which picks its track.</summary>
    private void OnTrackPicked(object? sender, EventArgs e)
    {
        if (sender is Control { DataContext: TrackStripViewModel strip }) _page?.Tracker.PickTrack(strip.Track);
    }

    /// <summary>
    /// A track's instrument was pressed: opening it and the effects after it, what is in the song, what can be added to it, and taking
    /// the instrument or the whole track away.
    /// </summary>
    private void OnInstrument(object? sender, EventArgs e)
    {
        if (_page is not { } page || sender is not Control { DataContext: TrackStripViewModel strip } header) return;

        int track = strip.Track;
        var lines = new List<object>();

        page.Tracker.PickTrack(track);
        lines.AddRange(Opening(page.Tracker.TrackEffect));

        if (lines.Count > 0) lines.Add(new Separator());

        if (page.Tracker.Song.IsAudio(track))
        {
            lines.Add(Line("Remove track", () => page.Tracker.RemoveTrack(track), enabled: page.Tracker.TrackCount > Song.MinTrackCount));

            new MenuFlyout { ItemsSource = lines }.ShowAt(header);

            return;
        }

        foreach (var slot in page.Tracker.Instruments)
            lines.Add(Line(slot.Instrument.Name, () => _ = page.Tracker.AssignInstrumentToTrack(track, slot.Index),
                           ReferenceEquals(page.Tracker.InstrumentOn(track), slot.Instrument)));

        if (page.Offers?.Invoke() is { Count: > 0 } offered)
        {
            if (page.Tracker.Instruments.Count > 0) lines.Add(new Separator());

            lines.Add(new MenuItem
            {
                Header = "Add to the song",
                ItemsSource = offered.Select(choice => Line(choice.Said, () => page.Give(track, choice))).ToList()
            });
        }

        if (lines.Count > 0 && lines[^1] is not Separator) lines.Add(new Separator());

        lines.Add(Line("No instrument", () => page.Tracker.ClearTrackInstrument(track), enabled: page.Tracker.InstrumentOn(track) is not null));
        lines.Add(Line("Remove track", () => page.Tracker.RemoveTrack(track), enabled: page.Tracker.TrackCount > Song.MinTrackCount));

        new MenuFlyout { ItemsSource = lines }.ShowAt(header);
    }

    /// <summary>The lines that open what a track plays and each effect after it, in the order of its chain.</summary>
    /// <param name="chain">The track's chain.</param>
    private IEnumerable<MenuItem> Opening(PluginChainViewModel chain)
    {
        if (_window is not Window owner) yield break;

        if (chain.Instrument is { } instrument)
            yield return Line("Open " + instrument.Instrument.Name, () => PluginStrip.Open(instrument, owner));

        foreach (var device in chain.Devices)
            yield return Line("Open " + device.Name, () => PluginStrip.Open(device, owner), enabled: !device.IsBypassed);
    }

    /// <summary>One line of that menu, ticked where it is the one in force.</summary>
    private static MenuItem Line(string words, Action does, bool ticked = false, bool enabled = true)
    {
        var line = new MenuItem
        {
            Header = new TextBlock { Text = words },
            IsEnabled = enabled,
            ToggleType = ticked ? MenuItemToggleType.Radio : MenuItemToggleType.None,
            IsChecked = ticked
        };

        line.Click += (_, _) => does();

        return line;
    }
}
