using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using JingleBox2.Rack.Controls;
using JingleBox2.Rack.Controls.Records;
using JingleBox2.UI;
using JingleBox2.UI.Interfaces;
using JingleBox2.ViewModels.Records;

namespace JingleBox2.Views;

/// <summary>
/// The ruler over the sequencer's tracks: the bars, and under them the patterns the song is made of.
/// </summary>
/// <remarks>
/// Click the bars to put the marker there, drag along them for a loop. Drag a pattern to move it
/// along the song with everything in it, and its right end to make it longer or shorter. What goes
/// round has a band over it: part of a pattern with its count at the end, and a whole pattern with
/// its count after the name.
/// </remarks>
public sealed class SongRuler : ThemedControl
{
    /// <summary>How tall the bars are.</summary>
    private const double BarsHeight = 22;

    /// <summary>How near its right end a pattern is taken hold of by that end.</summary>
    private const double Edge = 6;

    /// <summary>The slots of the order.</summary>
    public static readonly StyledProperty<IReadOnlyList<LaneSlot>?> SlotsProperty =
        AvaloniaProperty.Register<SongRuler, IReadOnlyList<LaneSlot>?>(nameof(Slots));

    /// <summary>The slot on the roll.</summary>
    public static readonly StyledProperty<int> SlotProperty =
        AvaloniaProperty.Register<SongRuler, int>(nameof(Slot), -1);

    /// <summary>How wide a line of the song is drawn.</summary>
    public static readonly StyledProperty<double> LineWidthProperty =
        AvaloniaProperty.Register<SongRuler, double>(nameof(LineWidth), 1);

    /// <summary>How far the tracks below have been scrolled sideways.</summary>
    public static readonly StyledProperty<double> ScrollOffsetProperty =
        AvaloniaProperty.Register<SongRuler, double>(nameof(ScrollOffset));

    /// <summary>How many lines a bar is.</summary>
    public static readonly StyledProperty<int> BarProperty =
        AvaloniaProperty.Register<SongRuler, int>(nameof(Bar), 16);

    /// <summary>What repaints it, and that it draws nothing outside itself.</summary>
    static SongRuler()
    {
        AffectsRender<SongRuler>(SlotsProperty, SlotProperty, LineWidthProperty, ScrollOffsetProperty, BarProperty);
        ClipToBoundsProperty.OverrideDefaultValue<SongRuler>(true);
    }

    /// <inheritdoc cref="SlotsProperty"/>
    public IReadOnlyList<LaneSlot>? Slots { get => GetValue(SlotsProperty); set => SetValue(SlotsProperty, value); }

    /// <inheritdoc cref="SlotProperty"/>
    public int Slot { get => GetValue(SlotProperty); set => SetValue(SlotProperty, value); }

    /// <inheritdoc cref="LineWidthProperty"/>
    public double LineWidth { get => GetValue(LineWidthProperty); set => SetValue(LineWidthProperty, value); }

    /// <inheritdoc cref="ScrollOffsetProperty"/>
    public double ScrollOffset { get => GetValue(ScrollOffsetProperty); set => SetValue(ScrollOffsetProperty, value); }

    /// <inheritdoc cref="BarProperty"/>
    public int Bar { get => GetValue(BarProperty); set => SetValue(BarProperty, value); }

    /// <summary>The bars were clicked, at a line of the song.</summary>
    public event Action<int>? Marked;

    /// <summary>The bars were dragged along, from one slot to another.</summary>
    public event Action<int, int>? Looped;

    /// <summary>A pattern was pressed.</summary>
    public event Action<int>? Picked;

    /// <summary>A menu is asked for on a slot, at a line of its pattern.</summary>
    public event Action<int, int>? Asked;

    /// <summary>A pattern was dragged to the place of another.</summary>
    public event Action<int, int>? Moved;

    /// <summary>A pattern's end was dragged, to so many lines.</summary>
    public event Action<int, int>? Resized;

    /// <summary>What a press took hold of.</summary>
    private enum Hold { Nothing, Bars, Pattern, End }

    /// <summary>When a press has become a drag.</summary>
    private readonly IPointerDrag _begun = new PointerDrag();

    /// <summary>What a stretch that goes round is drawn with.</summary>
    private readonly RepeatBand _band = new();

    /// <summary>The bars.</summary>
    private readonly BarRules _rules = new();

    /// <summary>What is held.</summary>
    private Hold _hold;

    /// <summary>Whether it has moved far enough to be a drag.</summary>
    private bool _dragging;

    /// <summary>The slot the press was on.</summary>
    private LaneSlot? _held;

    /// <summary>The slot the pointer is over now.</summary>
    private int _over = -1;

    /// <summary>The line a pattern's end would land on.</summary>
    private int _end;

    /// <summary>Where the press landed.</summary>
    private Point _from;

    /// <summary>The pointer over a pattern's end.</summary>
    private static readonly Cursor OverEnd = new(StandardCursorType.SizeWestEast);

    /// <summary>The line of the song under a point, with its fraction.</summary>
    private double LineAt(Point at) => (at.X + ScrollOffset) / LineWidth;

    /// <summary>The slot under a point, the last one for a point past the end.</summary>
    private LaneSlot? SlotAt(Point at)
    {
        if (Slots is not { Count: > 0 } slots) return null;

        double line = LineAt(at);

        foreach (var slot in slots)
            if (line < slot.End) return slot;

        return slots[^1];
    }

    /// <summary>The slot whose right end is under a point, or nothing.</summary>
    private LaneSlot? EndAt(Point at)
    {
        if (at.Y < BarsHeight) return null;

        foreach (var slot in Slots ?? Array.Empty<LaneSlot>())
            if (Math.Abs(slot.End * LineWidth - ScrollOffset - at.X) <= Edge) return slot;

        return null;
    }

    /// <summary>How many lines a click or a pull goes by: the finest rule in sight.</summary>
    private int Step => _rules.Finest(LineWidth, Math.Max(1, Bar / 4), Bar);

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        _from = e.GetPosition(this);

        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
        {
            if (SlotAt(_from) is { } asked) Asked?.Invoke(asked.Slot, (int)Math.Floor(LineAt(_from)) - asked.Start);

            return;
        }

        _held = EndAt(_from) ?? SlotAt(_from);
        _over = _held?.Slot ?? -1;
        _dragging = false;

        if (_held is null) return;

        bool left = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed;

        _hold = _from.Y < BarsHeight ? Hold.Bars : EndAt(_from) is not null ? Hold.End : Hold.Pattern;
        _end = _held.End;

        if (_hold == Hold.Pattern && LineAt(_from) < _held.End) Picked?.Invoke(_held.Slot);

        if (left) e.Pointer.Capture(this);
        else _hold = Hold.Nothing;
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        var at = e.GetPosition(this);

        if (_hold == Hold.Nothing)
        {
            Cursor = EndAt(at) is null ? null : OverEnd;
            return;
        }

        _dragging |= _begun.Begun(_from.X, 0, at.X, 0);
        if (!_dragging || _held is null) return;

        int beat = Math.Max(1, Bar / 4);

        _over = SlotAt(at)?.Slot ?? -1;
        _end = Math.Clamp((int)Math.Round((LineAt(at) - _held.Start) / beat) * beat, beat, Tracker.Pattern.MaxLines) + _held.Start;

        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        var (hold, dragged, held, over, end) = (_hold, _dragging, _held, _over, _end);

        Drop();
        e.Pointer.Capture(null);

        if (hold == Hold.Bars && !dragged) Marked?.Invoke((int)Math.Round(LineAt(_from) / Step) * Step);
        if (!dragged || held is null) return;

        if (hold == Hold.Bars) Looped?.Invoke(held.Slot, over);
        if (hold == Hold.End) Resized?.Invoke(held.Slot, end - held.Start);
        if (hold == Hold.Pattern && over >= 0 && over != held.Slot) Moved?.Invoke(held.Slot, over);
    }

    /// <inheritdoc/>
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
        InvalidateVisual();
    }

    /// <summary>The bars with the loop over them, then the patterns.</summary>
    /// <param name="context">Where to draw.</param>
    public override void Render(DrawingContext context)
    {
        var palette = ThemePalette.From(this);

        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        context.FillRectangle(palette.RowShade(10), new Rect(0, 0, Bounds.Width, BarsHeight));

        bool looping = _hold == Hold.Bars && _dragging && _held is not null;
        int first = looping ? Math.Min(_held!.Slot, _over) : 0, last = looping ? Math.Max(_held!.Slot, _over) : 0;

        foreach (var slot in Slots ?? Array.Empty<LaneSlot>())
        {
            if (!(looping ? slot.Slot >= first && slot.Slot <= last : slot.Loops)) continue;

            var part = new Rect(slot.Start * LineWidth - ScrollOffset, 0, slot.Lines * LineWidth, BarsHeight);

            context.FillRectangle(palette.AccentTint(60), part);
            context.FillRectangle(palette.AccentBrush, new Rect(part.X, 0, part.Width, 3));
        }

        _rules.Number(context, palette, LineWidth, Math.Max(1, Bar / 4), Bar, BarsHeight, ScrollOffset, Bounds.Width);

        var frame = new Pen(palette.BorderBrush, 1);
        var target = new Pen(palette.AccentBrush, 2);

        foreach (var slot in Slots ?? Array.Empty<LaneSlot>())
        {
            int end = _hold == Hold.End && _dragging && _held?.Slot == slot.Slot ? _end : slot.End;
            var cell = new Rect(slot.Start * LineWidth - ScrollOffset + 1, BarsHeight + 2,
                                Math.Max(2, (end - slot.Start) * LineWidth - 2), Bounds.Height - BarsHeight - 4);

            if (cell.Right < 0 || cell.X > Bounds.Width) continue;

            bool wanted = _hold == Hold.Pattern && _dragging && slot.Slot == _over && _over != _held?.Slot;

            context.DrawRectangle(palette.RowShade(slot.Slot == Slot ? (byte)48 : (byte)20), wanted ? target : frame, cell, 3, 3);

            if (slot.Repeat.Times > 1) context.FillRectangle(palette.AccentTint(70), cell, 3);

            if (slot.Repeat.Last >= 0)
            {
                double from = (slot.Start + slot.Repeat.Last + 1) * LineWidth - ScrollOffset;

                context.FillRectangle(new SolidColorBrush(ThemePalette.Alpha(palette.Surface, 0xB0)), new Rect(from, cell.Y, Math.Max(0, cell.Right - from), cell.Height));
            }

            double room = cell.Right;

            foreach (var loop in slot.Repeat.Lines())
            {
                var part = new Rect((slot.Start + loop.From) * LineWidth - ScrollOffset + 1, cell.Y,
                                    Math.Max(2, (loop.To + 1 - loop.From) * LineWidth - 2), cell.Height);

                _band.Draw(context, palette, part);
                room = Math.Min(room, _band.Count(context, palette, part, loop.Times));
            }

            if (room - cell.X < 16) continue;

            string words = slot.Pattern
                + (slot.Repeat.Times > 1 ? "  \u00d7" + slot.Repeat.Times.ToString(CultureInfo.InvariantCulture) : "")
                + (slot.Repeat.Last >= 0 ? "  to " + slot.Repeat.Last.ToString("00", CultureInfo.InvariantCulture) : "");

            var said = new FormattedText(words,
                CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10,
                slot.Repeat.Times > 1 ? palette.TextBrush : palette.MutedBrush)
            {
                MaxTextWidth = room - cell.X - 8, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis
            };

            context.DrawText(said, new Point(cell.X + 5, cell.Y + (cell.Height - said.Height) / 2));
        }
    }
}
