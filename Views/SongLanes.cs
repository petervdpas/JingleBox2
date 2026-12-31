using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using JingleBox2.Rack.Controls;
using JingleBox2.Rack.Controls.Records;
using JingleBox2.Tracker.Records;
using JingleBox2.UI;
using JingleBox2.UI.Interfaces;
using JingleBox2.ViewModels.Records;

namespace JingleBox2.Views;

/// <summary>
/// The blocks of the song on their tracks.
/// </summary>
/// <remarks>
/// Drag a block to move it, with Control held to leave a copy, and its right end to make it longer
/// or shorter. An audio block is trimmed by its left end as well. Drag over an empty place to pick several, double click one for a new block.
///
/// What is dragged is drawn where it would land and asked for once, when it is let go, so one
/// gesture is one step of undo. Where the song has got to is a layer over this one.
/// </remarks>
public sealed class SongLanes : ThemedControl
{
    /// <summary>How tall a track is, which is what its header beside it is as well.</summary>
    public const double LaneHeight = 54;

    /// <summary>How near its right end a block is taken hold of by that end.</summary>
    private const double Edge = 7;

    /// <summary>How many bars of empty room there are to work in past the end of the song.</summary>
    private const int BarsAfter = 16;

    /// <summary>The blocks drawn.</summary>
    public static readonly StyledProperty<IReadOnlyList<LaneBlock>?> BlocksProperty =
        AvaloniaProperty.Register<SongLanes, IReadOnlyList<LaneBlock>?>(nameof(Blocks));

    /// <summary>The blocks picked out.</summary>
    public static readonly StyledProperty<IReadOnlyList<SongBlock>?> PickedProperty =
        AvaloniaProperty.Register<SongLanes, IReadOnlyList<SongBlock>?>(nameof(Picked));

    /// <summary>How many tracks there are.</summary>
    public static readonly StyledProperty<int> TrackCountProperty =
        AvaloniaProperty.Register<SongLanes, int>(nameof(TrackCount));

    /// <summary>How many lines the whole song is.</summary>
    public static readonly StyledProperty<int> SongLinesProperty =
        AvaloniaProperty.Register<SongLanes, int>(nameof(SongLines));

    /// <summary>The track on the roll.</summary>
    public static readonly StyledProperty<int> TrackProperty =
        AvaloniaProperty.Register<SongLanes, int>(nameof(Track), -1);

    /// <summary>How many lines a bar is.</summary>
    public static readonly StyledProperty<int> BarProperty =
        AvaloniaProperty.Register<SongLanes, int>(nameof(Bar), 16);

    /// <summary>How wide a line of the song is drawn.</summary>
    public static readonly StyledProperty<double> LineWidthProperty =
        AvaloniaProperty.Register<SongLanes, double>(nameof(LineWidth), 1);

    /// <summary>How wide the hole it is seen through is, which it always fills.</summary>
    public static readonly StyledProperty<double> ViewWidthProperty =
        AvaloniaProperty.Register<SongLanes, double>(nameof(ViewWidth));

    /// <summary>Which tracks are audio tracks.</summary>
    public static readonly StyledProperty<IReadOnlyList<bool>?> AudioTracksProperty =
        AvaloniaProperty.Register<SongLanes, IReadOnlyList<bool>?>(nameof(AudioTracks));

    /// <summary>Where a recording being dragged over it would land, or nothing.</summary>
    public static readonly StyledProperty<SongBlock?> LandingProperty =
        AvaloniaProperty.Register<SongLanes, SongBlock?>(nameof(Landing));

    /// <summary>What repaints it, what changes the room it wants, and that it takes the keyboard.</summary>
    static SongLanes()
    {
        AffectsRender<SongLanes>(BlocksProperty, PickedProperty, TrackCountProperty, SongLinesProperty, TrackProperty,
            BarProperty, LineWidthProperty, ViewWidthProperty, AudioTracksProperty, LandingProperty);
        AffectsMeasure<SongLanes>(TrackCountProperty, SongLinesProperty, BarProperty, LineWidthProperty, ViewWidthProperty);
        FocusableProperty.OverrideDefaultValue<SongLanes>(true);
    }

    /// <inheritdoc cref="BlocksProperty"/>
    public IReadOnlyList<LaneBlock>? Blocks { get => GetValue(BlocksProperty); set => SetValue(BlocksProperty, value); }

    /// <inheritdoc cref="PickedProperty"/>
    public IReadOnlyList<SongBlock>? Picked { get => GetValue(PickedProperty); set => SetValue(PickedProperty, value); }

    /// <inheritdoc cref="TrackCountProperty"/>
    public int TrackCount { get => GetValue(TrackCountProperty); set => SetValue(TrackCountProperty, value); }

    /// <inheritdoc cref="SongLinesProperty"/>
    public int SongLines { get => GetValue(SongLinesProperty); set => SetValue(SongLinesProperty, value); }

    /// <inheritdoc cref="TrackProperty"/>
    public int Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    /// <inheritdoc cref="BarProperty"/>
    public int Bar { get => GetValue(BarProperty); set => SetValue(BarProperty, value); }

    /// <inheritdoc cref="LineWidthProperty"/>
    public double LineWidth { get => GetValue(LineWidthProperty); set => SetValue(LineWidthProperty, value); }

    /// <inheritdoc cref="ViewWidthProperty"/>
    public double ViewWidth { get => GetValue(ViewWidthProperty); set => SetValue(ViewWidthProperty, value); }

    /// <inheritdoc cref="AudioTracksProperty"/>
    public IReadOnlyList<bool>? AudioTracks { get => GetValue(AudioTracksProperty); set => SetValue(AudioTracksProperty, value); }

    /// <inheritdoc cref="LandingProperty"/>
    public SongBlock? Landing { get => GetValue(LandingProperty); set => SetValue(LandingProperty, value); }

    /// <summary>A block was pressed, or an empty place was; and whether it joins the picked ones.</summary>
    public event Action<SongBlock?, bool>? Pressed;

    /// <summary>A place was pressed: the track and the line of the song.</summary>
    public event Action<int, int>? Placed;

    /// <summary>The picked blocks were dragged: lines along, tracks down, and whether as a copy.</summary>
    public event Action<int, int, bool>? Moved;

    /// <summary>A block's end was dragged, to so many lines.</summary>
    public event Action<SongBlock, int>? Resized;

    /// <summary>An audio block's left end was dragged, to a line of the song.</summary>
    public event Action<SongBlock, int>? Trimmed;

    /// <summary>An empty place was double clicked, for a block there.</summary>
    public event Action<SongBlock>? Made;

    /// <summary>A frame was drawn round blocks.</summary>
    public event Action<IReadOnlyList<SongBlock>>? Framed;

    /// <summary>What a press took hold of.</summary>
    private enum Hold { Nothing, Block, Start, End, Frame, New }

    /// <summary>When a press has become a drag.</summary>
    private readonly IPointerDrag _begun = new PointerDrag();

    /// <summary>The bars behind the blocks.</summary>
    private readonly BarRules _rules = new();

    /// <summary>Which track is which colour.</summary>
    private readonly TrackColours _colours = new();

    /// <summary>What draws a waveform.</summary>
    private readonly WavePainter _waves = new();

    /// <summary>What is held.</summary>
    private Hold _hold;

    /// <summary>Whether a hand has hold of something, in which case the view is to stay still.</summary>
    public bool IsHeld => _hold != Hold.Nothing;

    /// <summary>The block the press was on.</summary>
    private SongBlock _held;

    /// <summary>Where the press landed, and where the pointer is.</summary>
    private Point _from, _at;

    /// <summary>Whether it has moved far enough to be a drag.</summary>
    private bool _dragging;

    /// <summary>Whether Control is held, which leaves a copy.</summary>
    private bool _copy;

    /// <summary>The pointer over a block's end, and while copying.</summary>
    private static readonly Cursor OverEnd = new(StandardCursorType.SizeWestEast);

    /// <inheritdoc cref="OverEnd"/>
    private static readonly Cursor Copying = new(StandardCursorType.DragCopy);

    /// <summary>
    /// How many lines a drag goes by: whole bars from afar, beats once a beat is wide enough to aim at.
    /// </summary>
    public int Step => LineWidth * Bar >= 140 ? Math.Max(1, Bar / 4) : Math.Max(1, Bar);

    /// <summary>A distance as whole steps, in lines.</summary>
    private int Steps(double pixels) => (int)Math.Round(pixels / LineWidth / Step, MidpointRounding.AwayFromZero) * Step;

    /// <summary>The track under a height, held to the tracks there are.</summary>
    private int TrackAt(double y) => Math.Clamp((int)Math.Floor(y / LaneHeight), 0, Math.Max(0, TrackCount - 1));

    /// <summary>Whether a track is an audio track.</summary>
    private bool IsAudio(int track) => AudioTracks is { } audio && track >= 0 && track < audio.Count && audio[track];

    /// <summary>The place under a point: its track, and its line on the step a drag goes by. Nothing below the tracks.</summary>
    /// <param name="at">The point.</param>
    public (int Track, int Line)? PlaceAt(Point at) => at.X < 0 || at.Y < 0 || at.Y >= TrackCount * LaneHeight
        ? null
        : (TrackAt(at.Y), (int)(at.X / LineWidth / Step) * Step);

    /// <summary>The block under a point, or nothing.</summary>
    private SongBlock? Under(Point at)
    {
        double line = at.X / LineWidth;

        if (at.Y < 0 || at.Y >= TrackCount * LaneHeight) return null;

        foreach (var one in Blocks ?? Array.Empty<LaneBlock>())
            if (one.Block.Track == TrackAt(at.Y) && line >= one.Block.Start && line < one.Block.End) return one.Block;

        return null;
    }

    /// <summary>Whether a point is on the left end of an audio block.</summary>
    private bool OnStart(SongBlock block, Point at) =>
        IsAudio(block.Track) && at.X - block.Start * LineWidth <= Math.Min(Edge, block.Length * LineWidth / 3);

    /// <summary>Whether a point is on a block's right end.</summary>
    private bool OnEnd(SongBlock block, Point at) =>
        block.End * LineWidth - at.X <= Math.Min(Edge, block.Length * LineWidth / 3);

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        Focus();

        var at = e.GetPosition(this);
        var point = e.GetCurrentPoint(this).Properties;

        if (_hold != Hold.Nothing || at.Y >= TrackCount * LaneHeight) return;

        var block = Under(at);
        bool also = (e.KeyModifiers & (KeyModifiers.Shift | KeyModifiers.Control)) != 0;

        if (point.IsRightButtonPressed)
        {
            Placed?.Invoke(TrackAt(at.Y), (int)(at.X / LineWidth / Step) * Step);
            if (block is { } right && Picked?.Contains(right) != true) Pressed?.Invoke(right, false);
            if (block is null) Pressed?.Invoke(null, false);

            return;
        }

        if (!point.IsLeftButtonPressed) return;

        _from = _at = at;
        _dragging = false;
        _copy = false;

        if (block is { } held)
        {
            _held = held;
            _hold = OnEnd(held, at) ? Hold.End : OnStart(held, at) ? Hold.Start : Hold.Block;

            if (!(also && Picked?.Contains(held) == true)) Pressed?.Invoke(held, also);
        }
        else
        {
            int bar = Math.Max(1, Bar);

            _held = new SongBlock(TrackAt(at.Y), (int)(at.X / LineWidth / bar) * bar, bar);
            _hold = e.ClickCount == 2 ? Hold.New : Hold.Frame;

            if (!also) Pressed?.Invoke(null, false);
        }

        Placed?.Invoke(TrackAt(at.Y), (int)(at.X / LineWidth / Step) * Step);

        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        var at = e.GetPosition(this);

        if (_hold == Hold.Nothing)
        {
            Cursor = Under(at) is { } block && (OnEnd(block, at) || OnStart(block, at)) ? OverEnd : null;
            return;
        }

        _at = at;
        _dragging |= _begun.Begun(_from.X, _from.Y, at.X, at.Y);
        _copy = _hold == Hold.Block && (e.KeyModifiers & KeyModifiers.Control) != 0;
        Cursor = _hold is Hold.End or Hold.Start ? OverEnd : _copy ? Copying : null;

        InvalidateVisual();
    }

    /// <summary>
    /// How far the picked blocks would go: lines along and tracks down, held inside the song. Down
    /// only where every one of them lands on a track of its own kind.
    /// </summary>
    private (int Lines, int Tracks) Carried()
    {
        var picked = Picked is { Count: > 0 } several ? several : new[] { _held };

        int tracks = Math.Clamp(TrackAt(_at.Y) - TrackAt(_from.Y), -picked.Min(block => block.Track),
                                Math.Max(0, TrackCount - 1 - picked.Max(block => block.Track)));

        if (picked.Any(block => IsAudio(block.Track) != IsAudio(block.Track + tracks))) tracks = 0;

        return (Math.Max(Steps(_at.X - _from.X), -picked.Min(block => block.Start)), tracks);
    }

    /// <summary>How long the held block would be.</summary>
    private int Stretched()
    {
        int end = (int)Math.Round(_at.X / LineWidth / Step, MidpointRounding.AwayFromZero) * Step;

        return Math.Max(Math.Min(Step, _held.Length), end - _held.Start);
    }

    /// <summary>Where the held audio block would start.</summary>
    /// <remarks>No further back than the beginning of its recording.</remarks>
    private int Trimming()
    {
        int start = (int)Math.Round(_at.X / LineWidth / Step, MidpointRounding.AwayFromZero) * Step;
        int first = 0;

        if ((Blocks ?? Array.Empty<LaneBlock>()).FirstOrDefault(one => one.Block == _held)?.Audio is { } audio)
            first = _held.Start - (int)Math.Floor(audio.Clip.At(0, audio.SecondsPerLine) / audio.Clip.PerLine(audio.SecondsPerLine) + 1e-6);

        return Math.Clamp(start, Math.Max(0, first), Math.Max(0, _held.End - Math.Min(Step, _held.Length)));
    }

    /// <summary>The frame being drawn.</summary>
    private Rect Frame => new(new Point(Math.Min(_from.X, _at.X), Math.Min(_from.Y, _at.Y)),
                              new Point(Math.Max(_from.X, _at.X), Math.Max(_from.Y, _at.Y)));

    /// <summary>The blocks a frame touches.</summary>
    private IReadOnlyList<SongBlock> Inside(Rect frame) => (Blocks ?? Array.Empty<LaneBlock>())
        .Select(one => one.Block).Where(block => Where(block).Intersects(frame)).ToList();

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (_hold == Hold.Nothing) return;

        var (hold, dragged, copy, held, carried, length, start, frame) =
            (_hold, _dragging, _copy, _held, Carried(), Stretched(), Trimming(), Frame);

        Drop();
        e.Pointer.Capture(null);
        e.Handled = true;

        if (hold == Hold.New) Made?.Invoke(dragged ? held with { Length = length } : held);
        if (!dragged) return;

        if (hold == Hold.Block) Moved?.Invoke(carried.Lines, carried.Tracks, copy);
        if (hold == Hold.End) Resized?.Invoke(held, length);
        if (hold == Hold.Start) Trimmed?.Invoke(held, start);
        if (hold == Hold.Frame) Framed?.Invoke(Inside(frame));
    }

    /// <inheritdoc/>
    /// <remarks>A drag taken away by something else changes nothing.</remarks>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);

        Drop();
    }

    /// <summary>Puts down whatever was in the hand.</summary>
    private void Drop()
    {
        _hold = Hold.Nothing;
        _dragging = false;
        Cursor = null;
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override Size MeasureOverride(Size availableSize) =>
        new(Math.Max(ViewWidth, (SongLines + BarsAfter * Bar) * LineWidth), TrackCount * LaneHeight);

    /// <summary>Where a block is drawn.</summary>
    private Rect Where(SongBlock block) =>
        new(block.Start * LineWidth + 1, block.Track * LaneHeight + 2, Math.Max(3, block.Length * LineWidth - 1), LaneHeight - 5);

    /// <summary>The tracks, the bars, the blocks, and what is in the hand.</summary>
    /// <param name="context">Where to draw.</param>
    public override void Render(DrawingContext context)
    {
        var palette = ThemePalette.From(this);
        double height = TrackCount * LaneHeight;
        var between = new Pen(new SolidColorBrush(ThemePalette.Alpha(palette.Muted, 0x38)), 1);

        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

        for (int track = 0; track < TrackCount; track++)
        {
            double y = track * LaneHeight;

            if (track == Track) context.FillRectangle(palette.RowShade(14), new Rect(0, y, Bounds.Width, LaneHeight));

            context.DrawLine(between, new Point(0, y + LaneHeight - 0.5), new Point(Bounds.Width, y + LaneHeight - 0.5));
        }

        _rules.Draw(context, palette, LineWidth, (int)(Bounds.Width / LineWidth), Math.Max(1, Bar / 4), Math.Max(1, Bar),
                    height, 0, Bounds.Width);

        double end = SongLines * LineWidth;
        if (end < Bounds.Width) context.FillRectangle(palette.RowShade(16), new Rect(end, 0, Bounds.Width - end, height));

        var going = _hold == Hold.Block && _dragging ? Picked ?? Array.Empty<SongBlock>() : Array.Empty<SongBlock>();
        var framed = _hold == Hold.Frame && _dragging ? Inside(Frame) : Array.Empty<SongBlock>();

        foreach (var one in Blocks ?? Array.Empty<LaneBlock>())
        {
            var block = one.Block;

            if (_hold == Hold.End && _dragging && block == _held) block = block with { Length = Stretched() };

            int from = _hold == Hold.Start && _dragging && block == _held ? Trimming() - block.Start : 0;

            block = block with { Start = block.Start + from, Length = block.Length - from };

            Paint(context, palette, block, one.Notes, one.Audio, from, Picked?.Contains(one.Block) == true || framed.Contains(one.Block),
                  !_copy && going.Contains(one.Block) ? 0.3 : 1);
        }

        if (going.Count > 0)
        {
            var (lines, tracks) = Carried();

            foreach (var one in (Blocks ?? Array.Empty<LaneBlock>()).Where(one => going.Contains(one.Block)))
                Paint(context, palette, new SongBlock(one.Block.Track + tracks, one.Block.Start + lines, one.Block.Length),
                      one.Notes, one.Audio, 0, true, 0.9);
        }

        if (_hold == Hold.New && !IsAudio(_held.Track))
            Paint(context, palette, _dragging ? _held with { Length = Stretched() } : _held, Array.Empty<RollNote>(), null, 0, true, 1);

        if (Landing is { } landing) Paint(context, palette, landing, Array.Empty<RollNote>(), null, 0, true, 0.6);

        if (_hold == Hold.Frame && _dragging)
            context.DrawRectangle(palette.AccentTint(40), new Pen(palette.AccentBrush, 1), Frame);
    }

    /// <summary>
    /// One block: its track's colour, a darker head to take hold of, and its notes, spread by how high
    /// they are, or its waveform with the recording's name over it.
    /// </summary>
    /// <remarks>
    /// Over the range the block's own notes cover, held to an octave at the least so a part on one
    /// note is a line through the middle rather than something at the top.
    /// </remarks>
    private void Paint(DrawingContext context, ThemePalette palette, SongBlock block, IReadOnlyList<RollNote> notes,
                       LaneAudio? audio, int into, bool picked, double solid)
    {
        var colour = _colours.Of(block.Track);
        var where = Where(block);

        using var faded = context.PushOpacity(solid);

        context.DrawRectangle(new SolidColorBrush(ThemePalette.Alpha(colour, palette.IsLightBackground ? (byte)0x78 : (byte)0x5C)),
            null, where, 4, 4);

        using (context.PushClip(new RoundedRect(where, 4)))
        {
            context.FillRectangle(new SolidColorBrush(ThemePalette.Alpha(colour, picked ? (byte)0xFF : (byte)0xB0)),
                new Rect(where.X, where.Y, where.Width, 9));

            if (audio is not null)
            {
                var ink = new SolidColorBrush(ThemePalette.Shade(colour, palette.IsLightBackground ? -0.55 : 0.55));

                _waves.Draw(context, ink, new Rect(where.X, where.Y + 21, where.Width, where.Height - 23), audio, into, block.Length, LineWidth);

                var name = new FormattedText(audio.Name, System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, Typeface.Default, 10, palette.TextBrush)
                {
                    MaxTextWidth = Math.Max(1, where.Width - 8), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis
                };

                if (where.Width > 20) context.DrawText(name, new Point(where.X + 5, where.Y + 9));
            }

            if (notes.Count > 0)
            {
                int low = notes.Min(note => note.Note.Semitone), high = notes.Max(note => note.Note.Semitone);
                double span = Math.Max(12, high - low), middle = (low + high) / 2.0;
                double room = where.Height - 9 - 10, centre = where.Y + 9 + (where.Height - 9) / 2;
                var ink = palette.IsLightBackground
                    ? new SolidColorBrush(ThemePalette.Shade(colour, -0.55))
                    : new SolidColorBrush(ThemePalette.Shade(colour, 0.55));

                foreach (var note in notes)
                    context.FillRectangle(ink, new Rect(where.X + note.Begins * LineWidth,
                        centre - (note.Note.Semitone - middle) / span * room - 1.5,
                        Math.Max(1.5, (note.Stops - note.Begins) * LineWidth - 1), 3));
            }
        }

        context.DrawRectangle(null, picked ? new Pen(palette.TextBrush, 1.5) : new Pen(new SolidColorBrush(colour), 1), where, 4, 4);
    }
}
