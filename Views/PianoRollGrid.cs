using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using JingleBox2.Rack.Controls;
using JingleBox2.Rack.Controls.Records;
using JingleBox2.Tracker;
using JingleBox2.Tracker.Interfaces;
using JingleBox2.Tracker.Records;
using JingleBox2.UI;
using JingleBox2.UI.Interfaces;
using JingleBox2.ViewModels.Enums;
using System.Globalization;
using JingleBox2.Tracker.Commands;
using JingleBox2.ViewModels;

namespace JingleBox2.Views;

/// <summary>
/// One track's notes on a piano roll: keys up the side, bars along, and a bar for every note.
/// </summary>
/// <remarks>
/// Press a note to pick it, with Shift for one more or one less, and drag to move what is picked,
/// with Control held to leave a copy. Either end of a note is where it is stretched from. Over an
/// empty place a drag frames several, and a double click puts a note down. <see cref="Tool"/> is
/// what a plain press does instead: draw on an empty place, or take out what it touches. Shift
/// frames with the drawing tool in the hand too, and so does a press past the end of the pattern,
/// where there is nothing to draw on.
///
/// A second click on a note takes it out when it is let go and never as it lands, since picking a
/// note and at once dragging it is the same two presses.
///
/// **Nothing is written while a hand is still moving.** What is dragged is drawn where it would
/// land and asked for once, when it is let go: a note carried over others would otherwise take
/// them out one after the other on its way past, and one gesture would be a hundred steps of undo.
///
/// Where the song has got to is not drawn here. That is a layer of its own over this one, since it
/// moves many times a second and this is dear to draw.
/// </remarks>
public sealed class PianoRollGrid : ThemedControl
{
    /// <summary>How tall a key is.</summary>
    public const double RowHeight = 14;

    /// <summary>How many keys there are.</summary>
    public const int Keys = Note.MaxSemitone + 1;

    /// <summary>How near its right end a note is taken hold of by that end.</summary>
    private const double Edge = 7;

    /// <summary>The notes drawn.</summary>
    public static readonly StyledProperty<IReadOnlyList<RollNote>?> NotesProperty =
        AvaloniaProperty.Register<PianoRollGrid, IReadOnlyList<RollNote>?>(nameof(Notes));

    /// <summary>The notes picked out.</summary>
    public static readonly StyledProperty<IReadOnlyList<RollNote>?> SelectedProperty =
        AvaloniaProperty.Register<PianoRollGrid, IReadOnlyList<RollNote>?>(nameof(Selected));

    /// <summary>The block being worked in, outside which the roll is darker, or nothing.</summary>
    public static readonly StyledProperty<TrackBlock?> OpenProperty =
        AvaloniaProperty.Register<PianoRollGrid, TrackBlock?>(nameof(Open));

    /// <summary>How long the pattern is.</summary>
    public static readonly StyledProperty<int> LinesProperty =
        AvaloniaProperty.Register<PianoRollGrid, int>(nameof(Lines));

    /// <summary>How many lines a bar is.</summary>
    public static readonly StyledProperty<int> BarProperty =
        AvaloniaProperty.Register<PianoRollGrid, int>(nameof(Bar), 16);

    /// <summary>How many lines a step of the grid is.</summary>
    public static readonly StyledProperty<int> StepProperty =
        AvaloniaProperty.Register<PianoRollGrid, int>(nameof(Step), 1);

    /// <summary>How long a clicked note is.</summary>
    public static readonly StyledProperty<int> UsualLengthProperty =
        AvaloniaProperty.Register<PianoRollGrid, int>(nameof(UsualLength), TrackerTiming.DefaultLinesPerBeat);

    /// <summary>Whether a press on an empty place draws a note rather than starting a frame.</summary>
    public static readonly StyledProperty<RollTool> ToolProperty =
        AvaloniaProperty.Register<PianoRollGrid, RollTool>(nameof(Tool));

    /// <summary>Which track it is, for its colour.</summary>
    public static readonly StyledProperty<int> TrackProperty =
        AvaloniaProperty.Register<PianoRollGrid, int>(nameof(Track));

    /// <summary>How wide a line is drawn.</summary>
    public static readonly StyledProperty<double> LineWidthProperty =
        AvaloniaProperty.Register<PianoRollGrid, double>(nameof(LineWidth), 10);

    /// <summary>What repaints it, what changes the room it wants, and that it takes the keyboard.</summary>
    static PianoRollGrid()
    {
        AffectsRender<PianoRollGrid>(NotesProperty, SelectedProperty, OpenProperty, LinesProperty, BarProperty,
            StepProperty, TrackProperty, LineWidthProperty);
        AffectsMeasure<PianoRollGrid>(LinesProperty, LineWidthProperty);
        FocusableProperty.OverrideDefaultValue<PianoRollGrid>(true);
    }

    /// <inheritdoc cref="NotesProperty"/>
    public IReadOnlyList<RollNote>? Notes { get => GetValue(NotesProperty); set => SetValue(NotesProperty, value); }

    /// <inheritdoc cref="SelectedProperty"/>
    public IReadOnlyList<RollNote>? Selected { get => GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

    /// <inheritdoc cref="OpenProperty"/>
    public TrackBlock? Open { get => GetValue(OpenProperty); set => SetValue(OpenProperty, value); }

    /// <inheritdoc cref="LinesProperty"/>
    public int Lines { get => GetValue(LinesProperty); set => SetValue(LinesProperty, value); }

    /// <inheritdoc cref="BarProperty"/>
    public int Bar { get => GetValue(BarProperty); set => SetValue(BarProperty, value); }

    /// <inheritdoc cref="StepProperty"/>
    public int Step { get => GetValue(StepProperty); set => SetValue(StepProperty, value); }

    /// <inheritdoc cref="UsualLengthProperty"/>
    public int UsualLength { get => GetValue(UsualLengthProperty); set => SetValue(UsualLengthProperty, value); }

    /// <inheritdoc cref="ToolProperty"/>
    public RollTool Tool { get => GetValue(ToolProperty); set => SetValue(ToolProperty, value); }

    /// <inheritdoc cref="TrackProperty"/>
    public int Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    /// <inheritdoc cref="LineWidthProperty"/>
    public double LineWidth { get => GetValue(LineWidthProperty); set => SetValue(LineWidthProperty, value); }

    /// <summary>A new note was drawn: where it starts, how long it is and which key.</summary>
    public event Action<int, int, Note>? Drawn;

    /// <summary>Notes were moved, stretched or copied: as they were, as they should be, and whether the first stay.</summary>
    public event Action<IReadOnlyList<RollNote>, IReadOnlyList<RollNote>, bool>? Changed;

    /// <summary>Notes were rubbed out or double clicked.</summary>
    public event Action<IReadOnlyList<RollNote>>? Removed;

    /// <summary>Which notes are picked was changed.</summary>
    public event Action<IReadOnlyList<RollNote>>? Picked;

    /// <summary>An empty place was pressed, on a line.</summary>
    public event Action<int>? Placed;

    /// <summary>A key is to be heard, at a volume. Said again for a key that is sounding already.</summary>
    public event Action<Note, int>? Struck;

    /// <summary>The hand is off the roll, so nothing is to be heard.</summary>
    public event Action? LetGo;

    /// <summary>What a press took hold of.</summary>
    private enum Hold { Nothing, Notes, Starts, Ends, New, Frame, Gone }

    /// <summary>What a drag comes to in lines.</summary>
    private readonly IRollDrag _drag = new RollDrag();

    /// <summary>When a press has become a drag.</summary>
    private readonly IPointerDrag _begun = new PointerDrag();

    /// <summary>The bars behind the notes.</summary>
    private readonly BarRules _rules = new();

    /// <summary>Which track is which colour.</summary>
    private readonly TrackColours _colours = new();

    /// <summary>What is held.</summary>
    private Hold _hold;

    /// <summary>Where the press landed, and where the pointer is.</summary>
    private Point _from, _at;

    /// <summary>The note the press was on.</summary>
    private RollNote _note;

    /// <summary>The notes in the hand.</summary>
    private IReadOnlyList<RollNote> _held = Array.Empty<RollNote>();

    /// <summary>What letting go now would leave there.</summary>
    private IReadOnlyList<RollNote> _landing = Array.Empty<RollNote>();

    /// <summary>Whether the press has moved far enough to be a drag.</summary>
    private bool _dragging;

    /// <summary>Whether Shift is held, which goes off the grid.</summary>
    private bool _free;

    /// <summary>Whether Control is held, which leaves a copy.</summary>
    private bool _copy;

    /// <summary>Whether the press was Shift or Control on a picked note, which unpicks it if nothing is dragged.</summary>
    private bool _drop;

    /// <summary>Whether the press was the second of two, which takes the note out if nothing is dragged.</summary>
    private bool _again;

    /// <summary>How far round the pointer is kept in view while something is dragged.</summary>
    private const double Near = 24;

    /// <summary>How far apart a sweep is looked at, less than the narrowest note and the height of a key.</summary>
    private const double SweepStep = 2;

    /// <summary>The pointer over a note's end.</summary>
    private static readonly Cursor OverEnd = new(StandardCursorType.SizeWestEast);

    /// <summary>The pointer over a note that can be carried.</summary>
    private static readonly Cursor OverNote = new(StandardCursorType.SizeAll);

    /// <summary>The pointer where a press draws.</summary>
    private static readonly Cursor OverEmpty = new(StandardCursorType.Cross);

    /// <summary>The pointer over a note a press takes out.</summary>
    private static readonly Cursor OverGone = new(StandardCursorType.No);

    /// <summary>Whether a hand has hold of something, in which case the view is to stay still.</summary>
    public bool IsHeld => _hold != Hold.Nothing;

    /// <summary>The key a height is on.</summary>
    /// <param name="y">How far down the roll.</param>
    public static Note KeyAt(double y) =>
        new(Math.Clamp(Keys - 1 - (int)Math.Floor(y / RowHeight), Note.MinSemitone, Note.MaxSemitone));

    /// <summary>How far down a key is drawn.</summary>
    /// <param name="key">The key.</param>
    public static double TopOf(Note key) => (Keys - 1 - key.Semitone) * RowHeight;

    /// <summary>Whether a key is one of the black ones.</summary>
    /// <param name="semitone">The key's number.</param>
    public static bool IsBlack(int semitone) => (semitone % 12) is 1 or 3 or 6 or 8 or 10;

    /// <summary>Whether a note is among the picked ones.</summary>
    private bool IsPicked(RollNote note) => Selected?.Any(note.SamePlace) == true;

    /// <summary>The note under a point, a picked one first where two lie over each other.</summary>
    private RollNote? Under(Point at)
    {
        double line = at.X / LineWidth;
        var key = KeyAt(at.Y);

        return (Notes ?? Array.Empty<RollNote>())
            .Where(note => note.Note == key && line >= note.Begins && line < Math.Max(note.Stops, note.Begins + Least(LineWidth)))
            .OrderBy(note => IsPicked(note) ? 0 : 1).Select(note => (RollNote?)note).FirstOrDefault();
    }

    /// <summary>Whether a place on a note is its left end, which is what changes where it starts.</summary>
    private bool OnStart(RollNote note, Point at) =>
        at.X - note.Begins * LineWidth <= Math.Min(Edge, (note.Stops - note.Begins) * LineWidth / 3);

    /// <summary>What the pointer looks like at a place, which says what a press there would do.</summary>
    private Cursor? Over(Point at)
    {
        if (IsPast(at)) return null;

        var under = Under(at);

        if (Tool == RollTool.Erase) return under is null ? null : OverGone;
        if (under is not { } note) return Tool == RollTool.Draw ? OverEmpty : null;

        return OnEnd(note, at) || OnStart(note, at) ? OverEnd : OverNote;
    }

    /// <summary>Whether a place is past the end of the pattern.</summary>
    private bool IsPast(Point at) => at.X >= Lines * LineWidth;

    /// <summary>Puts the marker on the step a place is in, if the pattern reaches that far.</summary>
    private void Place(Point at)
    {
        if (IsPast(at)) return;

        int step = Math.Max(1, Step);

        Placed?.Invoke((int)(at.X / LineWidth / step) * step);
    }

    /// <summary>Takes hold of every note between two places, so a quick sweep misses none.</summary>
    private void Sweep(Point from, Point to)
    {
        int steps = Math.Max(1, (int)(Point.Distance(from, to) / SweepStep));

        for (int i = 0; i <= steps; i++)
            if (Under(from + (to - from) * (i / (double)steps)) is { } note && !_held.Any(note.SamePlace))
                _held = _held.Append(note).ToList();
    }

    /// <summary>Whether a place on a note is its right end, which is what changes its length.</summary>
    private bool OnEnd(RollNote note, Point at) =>
        note.Stops * LineWidth - at.X <= Math.Min(Edge, (note.Stops - note.Begins) * LineWidth / 3);

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        var at = e.GetPosition(this);
        var buttons = e.GetCurrentPoint(this).Properties;
        bool also = (e.KeyModifiers & (KeyModifiers.Shift | KeyModifiers.Control)) != 0;

        Focus();

        if (Lines <= 0 || IsHeld) return;

        var under = Under(at);

        if (buttons.IsRightButtonPressed)
        {
            if (under is { } about && !IsPicked(about)) Picked?.Invoke(new[] { about });

            Place(at);

            return;
        }

        if (!buttons.IsLeftButtonPressed) return;

        _from = _at = at;
        _dragging = false;
        _copy = _drop = _again = _free = false;

        if (Tool == RollTool.Erase)
        {
            _hold = Hold.Gone;
            _held = Array.Empty<RollNote>();
            Picked?.Invoke(_held);
            Sweep(at, at);
        }
        else if (under is { } note)
        {
            var picked = Selected ?? Array.Empty<RollNote>();

            if (also && !IsPicked(note)) picked = picked.Append(note).ToList();
            else if (!IsPicked(note)) picked = new[] { note };

            _note = note;
            _held = picked;
            _hold = OnEnd(note, at) ? Hold.Ends : OnStart(note, at) ? Hold.Starts : Hold.Notes;
            _drop = also && IsPicked(note);
            _again = !also && e.ClickCount == 2;

            Picked?.Invoke(picked);
            Struck?.Invoke(note.Note, note.Volume);
        }
        else
        {
            _hold = !also && !IsPast(at) && (Tool == RollTool.Draw || e.ClickCount == 2) ? Hold.New : Hold.Frame;

            Place(at);

            if (_hold == Hold.New) Struck?.Invoke(KeyAt(at.Y), TrackerCell.NoVolume);
            if (!also) Picked?.Invoke(Array.Empty<RollNote>());
        }

        Land();

        e.Pointer.Capture(this);
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        var at = e.GetPosition(this);

        if (!IsHeld)
        {
            Cursor = Over(at);

            return;
        }

        if (_hold == Hold.Gone) Sweep(_at, at);

        _at = at;
        _dragging |= _begun.Begun(_from.X, _from.Y, at.X, at.Y);
        _copy = _hold == Hold.Notes && (e.KeyModifiers & KeyModifiers.Control) != 0;
        _free = (e.KeyModifiers & KeyModifiers.Shift) != 0;

        Land();

        if (_dragging) this.BringIntoView(new Rect(at.X - Near, at.Y - Near, 2 * Near, 2 * Near));
    }

    /// <summary>Works out what letting go here would leave, and sounds the key it is on.</summary>
    private void Land()
    {
        double by = (_at.X - _from.X) / LineWidth;

        if (_hold == Hold.New)
        {
            var (line, length) = _dragging
                ? _drag.Drawn(_from.X / LineWidth, _at.X / LineWidth, Step, Lines)
                : _drag.Clicked(_from.X / LineWidth, UsualLength, Step, Lines);

            _landing = new[]
            {
                new RollNote(line, length, 0, TrackerCell.Empty with { Note = KeyAt(_from.Y) },
                    TrackerCell.NoInstrument, TrackerCell.NoVolume, false)
            };
        }
        else if (_dragging && _free && _hold == Hold.Ends)
            _landing = _held.Select(note => _drag.Ended(note, by, Lines)).ToList();
        else if (_dragging && _free && _hold == Hold.Starts)
            _landing = _held.Select(note => _drag.Started(note, by, Lines)).ToList();
        else if (_dragging && _hold == Hold.Ends)
        {
            _landing = _held.Select(note =>
            {
                var (line, length) = _drag.Stretched(note.Line, note.Length, by, Step, Lines);

                return length == note.Length ? note : note with { Line = line, Length = length, EndDelay = 0 };
            }).ToList();
        }
        else if (_dragging && _hold == Hold.Starts)
        {
            _landing = _held.Select(note =>
            {
                var (line, length) = _drag.Trimmed(note.Line, note.Length, by, Step);

                return line == note.Line ? note : note with { Line = line, Length = length, Cell = note.Cell with { Delay = 0 } };
            }).ToList();
        }
        else if (_dragging && _hold == Hold.Notes)
        {
            int along = _drag.Moved(_note.Line, _note.Length, _note.Open, by, Step, Lines).Line - _note.Line;

            int keys = KeyAt(_at.Y).Semitone - KeyAt(_from.Y).Semitone;

            _landing = _free ? _drag.Carried(_held, by, keys, Lines) : _drag.Shifted(_held, along, keys, Lines);

            Struck?.Invoke(_landing[Math.Max(0, _held.ToList().FindIndex(_note.SamePlace))].Note, _note.Volume);
        }

        InvalidateVisual();
    }

    /// <summary>The frame being drawn.</summary>
    private Rect Frame => new(new Point(Math.Min(_from.X, _at.X), Math.Min(_from.Y, _at.Y)),
                              new Point(Math.Max(_from.X, _at.X), Math.Max(_from.Y, _at.Y)));

    /// <summary>The notes a frame touches, with the ones already picked.</summary>
    private IReadOnlyList<RollNote> Inside(Rect frame) => (Notes ?? Array.Empty<RollNote>())
        .Where(note => IsPicked(note) || Where(note).Intersects(frame)).ToList();

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (!IsHeld) return;

        var (hold, dragged, copy, held, landing, frame) = (_hold, _dragging, _copy, _held, _landing, Frame);
        var (note, drop, again) = (_note, _drop, _again);

        End();
        e.Pointer.Capture(null);
        e.Handled = true;

        if (hold == Hold.New && landing.Count == 1) Drawn?.Invoke(landing[0].Line, landing[0].Length, landing[0].Note);
        if (hold == Hold.Gone && held.Count > 0) Removed?.Invoke(held);

        if (!dragged)
        {
            if (hold is not (Hold.Notes or Hold.Starts or Hold.Ends)) return;

            if (again) Removed?.Invoke(new[] { note });
            else if (drop) Picked?.Invoke(held.Where(other => !other.SamePlace(note)).ToList());
            else if (e.KeyModifiers == KeyModifiers.None) Picked?.Invoke(new[] { note });

            return;
        }

        if (hold is Hold.Notes or Hold.Starts or Hold.Ends && landing.Count == held.Count) Changed?.Invoke(held, landing, copy);
        if (hold == Hold.Frame) Picked?.Invoke(Inside(frame));
    }

    /// <inheritdoc/>
    /// <remarks>A drag taken away by something else writes nothing.</remarks>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);

        End();
    }

    /// <summary>
    /// Gives a gesture up without writing it, for a roll that is now about other notes.
    /// </summary>
    public void End()
    {
        if (!IsHeld) return;

        _hold = Hold.Nothing;
        _held = _landing = Array.Empty<RollNote>();
        _dragging = false;

        LetGo?.Invoke();
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override Size MeasureOverride(Size availableSize) => new(Math.Max(0, Lines) * LineWidth, Keys * RowHeight);

    /// <summary>The narrowest a note is drawn, which is still something to take hold of.</summary>
    private const double Narrowest = 3;

    /// <summary>That as a length in lines.</summary>
    private static double Least(double lineWidth) => Narrowest / Math.Max(1, lineWidth);

    /// <summary>Where a note is drawn, which is where it is heard, its delay counted.</summary>
    private Rect Where(RollNote note) => new(note.Begins * LineWidth + 1, TopOf(note.Note) + 1,
        Math.Max(Narrowest, (note.Stops - note.Begins) * LineWidth - (note.Open ? 1 : 2)), RowHeight - 2);

    /// <summary>The keys as rows, the bars, the notes, and what is in the hand.</summary>
    /// <param name="context">Where to draw.</param>
    public override void Render(DrawingContext context)
    {
        var palette = ThemePalette.From(this);
        double width = Lines * LineWidth, height = Keys * RowHeight;

        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

        if (Lines <= 0) return;

        var dark = palette.RowShade(16);
        var octave = new Pen(new SolidColorBrush(ThemePalette.Alpha(palette.Muted, 0x40)), 1);

        for (int key = 0; key < Keys; key++)
        {
            double y = TopOf(new Note(key));

            if (IsBlack(key)) context.FillRectangle(dark, new Rect(0, y, width, RowHeight));
            if (key % 12 == 0) context.DrawLine(octave, new Point(0, y + RowHeight - 0.5), new Point(width, y + RowHeight - 0.5));
        }

        _rules.Draw(context, palette, LineWidth, Lines, Math.Max(1, Bar / 4), Math.Max(1, Bar), height, 0, width + 1);

        if (Open is { } open)
        {
            var outside = new SolidColorBrush(palette.IsLightBackground ? Color.FromArgb(0x1C, 0, 0, 0) : Color.FromArgb(0x58, 0, 0, 0));

            context.FillRectangle(outside, new Rect(0, 0, open.Line * LineWidth, height));
            context.FillRectangle(outside, new Rect(open.End * LineWidth, 0, Math.Max(0, width - open.End * LineWidth), height));
        }

        var colour = _colours.Of(Track);
        var edge = new Pen(new SolidColorBrush(ThemePalette.Shade(colour, -0.35)), 1);
        var picked = new Pen(palette.TextBrush, 1.5);
        var lit = ThemePalette.Shade(colour, palette.IsLightBackground ? -0.3 : 0.5);
        bool going = _landing.Count > 0 && !_copy && _hold is Hold.Notes or Hold.Starts or Hold.Ends;
        var framed = _hold == Hold.Frame && _dragging ? Inside(Frame) : null;

        foreach (var note in Notes ?? Array.Empty<RollNote>())
        {
            if (going && _dragging && _held.Any(note.SamePlace))
            {
                Paint(context, note, new SolidColorBrush(ThemePalette.Alpha(colour, 0x30)), null);
                continue;
            }

            if (_hold == Hold.Gone && _held.Any(note.SamePlace))
            {
                Paint(context, note, new SolidColorBrush(ThemePalette.Alpha(colour, 0x30)), null);
                continue;
            }

            bool chosen = framed?.Contains(note) ?? IsPicked(note);

            Paint(context, note, new SolidColorBrush(ThemePalette.Alpha(chosen ? lit : colour, Strength(note.Volume))),
                chosen ? picked : edge);
            PaintCommand(context, note, colour);
        }

        foreach (var note in _landing)
            Paint(context, note with { Open = false }, new SolidColorBrush(ThemePalette.Alpha(colour, 0xD8)), picked);

        if (framed is not null) context.DrawRectangle(palette.AccentTint(40), new Pen(palette.AccentBrush, 1), Frame);
    }

    /// <summary>The least room between two hits of a retrigger that are drawn apart.</summary>
    private const double Hits = 3;

    /// <summary>
    /// What a note's command does, on the note: its name, or its letter where that is all there is
    /// room for, and after it a line at every hit of a retrigger.
    /// </summary>
    private void PaintCommand(DrawingContext context, RollNote note, Color colour)
    {
        var command = note.Cell.Effect;

        if (command.IsNone) return;

        var where = Where(note);
        var ink = ThemePalette.Shade(colour, -0.75);

        string name = CommandEditorViewModel.Offered.FirstOrDefault(one => one.Letter == command.Command)?.Label ?? command.ToString();

        double after = where.X;

        foreach (string words in new[] { name, command.Command.ToString() })
        {
            var said = new FormattedText(words, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), 8.5, new SolidColorBrush(ink));

            if (said.Width + 4 > where.Width) continue;

            context.DrawText(said, new Point(where.X + 3, where.Y + (where.Height - said.Height) / 2));
            after = where.X + said.Width + 5;

            break;
        }

        if (command.Command == TrackerCommand.Retrigger)
        {
            int every = Math.Max(1, command.Parameter & 0x0F);
            double tick = LineWidth / LineCommands.DefaultTicks;
            var hit = new Pen(new SolidColorBrush(ThemePalette.Alpha(ink, 0x80)), 1);

            for (int line = 0; every * tick >= Hits && line < (note.Lasts ? note.Length : 1); line++)
            for (int at = line == 0 ? every : 0; at < LineCommands.DefaultTicks; at += every)
            {
                double x = Math.Round((note.Begins + line) * LineWidth + at * tick) + 0.5;

                if (x > after && x < where.Right) context.DrawLine(hit, new Point(x, where.Top + 1), new Point(x, where.Bottom - 1));
            }
        }
    }

    /// <summary>How solid a note is drawn, which is how loud it is.</summary>
    private static byte Strength(int volume) => volume == TrackerCell.NoVolume
        ? (byte)255
        : (byte)(95 + 160 * Math.Clamp(volume, 0, TrackerCell.MaxVolume) / TrackerCell.MaxVolume);

    /// <summary>
    /// One note as a bar. One that nothing ends has no right side, so it reads as going on.
    /// </summary>
    private void Paint(DrawingContext context, RollNote note, IBrush fill, IPen? edge)
    {
        var where = Where(note);

        if (!note.Open)
        {
            context.DrawRectangle(fill, edge, where, 2, 2);

            return;
        }

        context.FillRectangle(fill, where);

        if (edge is null) return;

        context.DrawLine(edge, where.TopLeft, where.TopRight);
        context.DrawLine(edge, where.BottomLeft, where.BottomRight);
        context.DrawLine(edge, where.TopLeft, where.BottomLeft);
    }
}
