using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using JingleBox2.Rack.Controls;
using JingleBox2.Rack.Controls.Records;
using JingleBox2.Tracker.Records;

namespace JingleBox2.Views;

/// <summary>
/// How loud each note is, as a stem under the roll. Drag one up or down; a picked note takes the
/// other picked ones to the same height.
/// </summary>
public sealed class VelocityLane : ThemedControl
{
    /// <summary>How near a stem has to be pressed.</summary>
    private const double Reach = 9;

    /// <summary>The room above full and under nothing, so a head at either end is whole.</summary>
    private const double Head = 5;

    /// <summary>The notes drawn.</summary>
    public static readonly StyledProperty<IReadOnlyList<RollNote>?> NotesProperty =
        AvaloniaProperty.Register<VelocityLane, IReadOnlyList<RollNote>?>(nameof(Notes));

    /// <summary>The notes picked out.</summary>
    public static readonly StyledProperty<IReadOnlyList<RollNote>?> SelectedProperty =
        AvaloniaProperty.Register<VelocityLane, IReadOnlyList<RollNote>?>(nameof(Selected));

    /// <summary>How wide a line is drawn.</summary>
    public static readonly StyledProperty<double> LineWidthProperty =
        AvaloniaProperty.Register<VelocityLane, double>(nameof(LineWidth), 1);

    /// <summary>How far the roll above has been scrolled sideways.</summary>
    public static readonly StyledProperty<double> ScrollOffsetProperty =
        AvaloniaProperty.Register<VelocityLane, double>(nameof(ScrollOffset));

    /// <summary>Which track it is, for its colour.</summary>
    public static readonly StyledProperty<int> TrackProperty =
        AvaloniaProperty.Register<VelocityLane, int>(nameof(Track));

    /// <summary>What repaints it, and that it draws nothing outside itself.</summary>
    static VelocityLane()
    {
        AffectsRender<VelocityLane>(NotesProperty, SelectedProperty, LineWidthProperty, ScrollOffsetProperty, TrackProperty);
        ClipToBoundsProperty.OverrideDefaultValue<VelocityLane>(true);
    }

    /// <inheritdoc cref="NotesProperty"/>
    public IReadOnlyList<RollNote>? Notes { get => GetValue(NotesProperty); set => SetValue(NotesProperty, value); }

    /// <inheritdoc cref="SelectedProperty"/>
    public IReadOnlyList<RollNote>? Selected { get => GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

    /// <inheritdoc cref="LineWidthProperty"/>
    public double LineWidth { get => GetValue(LineWidthProperty); set => SetValue(LineWidthProperty, value); }

    /// <inheritdoc cref="ScrollOffsetProperty"/>
    public double ScrollOffset { get => GetValue(ScrollOffsetProperty); set => SetValue(ScrollOffsetProperty, value); }

    /// <inheritdoc cref="TrackProperty"/>
    public int Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    /// <summary>Notes were made louder by so much, or softer where it is negative.</summary>
    public event Action<IReadOnlyList<RollNote>, int>? Levelled;

    /// <summary>Which track is which colour.</summary>
    private readonly TrackColours _colours = new();

    /// <summary>The notes in the hand.</summary>
    private IReadOnlyList<RollNote> _held = Array.Empty<RollNote>();

    /// <summary>How loud they would be.</summary>
    private int _volume;

    /// <summary>How loud the note was that was taken hold of.</summary>
    private int _was;

    /// <summary>How loud a held note is where the pointer is now.</summary>
    private int Held(RollNote note) => Math.Clamp(Loud(note) + _volume - _was, 0, TrackerCell.MaxVolume);

    /// <summary>How loud a note is, full where nothing says.</summary>
    private static int Loud(RollNote note) => note.Volume == TrackerCell.NoVolume ? TrackerCell.MaxVolume : note.Volume;

    /// <summary>How far down a volume is.</summary>
    private double Down(int volume) => Head + (Bounds.Height - 2 * Head) * (1 - volume / (double)TrackerCell.MaxVolume);

    /// <summary>The volume at a height.</summary>
    private int At(double y) =>
        (int)Math.Round(TrackerCell.MaxVolume * Math.Clamp(1 - (y - Head) / Math.Max(1, Bounds.Height - 2 * Head), 0, 1));

    /// <summary>Where along a note stands.</summary>
    private double Along(RollNote note) => note.Begins * LineWidth - ScrollOffset + 4;

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        var at = e.GetPosition(this);

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || Notes is not { Count: > 0 } notes) return;

        var near = notes.Where(note => Math.Abs(Along(note) - at.X) <= Reach)
            .OrderBy(note => Selected?.Contains(note) == true ? 0 : 1)
            .ThenBy(note => Math.Abs(Along(note) - at.X)).ThenBy(note => Math.Abs(Down(Loud(note)) - at.Y)).ToList();

        if (near.Count == 0) return;

        _held = Selected is { } picked && picked.Contains(near[0]) ? picked : new[] { near[0] };
        _was = Loud(near[0]);
        _volume = At(at.Y);

        e.Pointer.Capture(this);
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (_held.Count == 0) return;

        _volume = At(e.GetPosition(this).Y);
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        var held = _held;

        _held = Array.Empty<RollNote>();
        e.Pointer.Capture(null);
        InvalidateVisual();

        if (held.Count > 0) Levelled?.Invoke(held, _volume - _was);
    }

    /// <inheritdoc/>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);

        _held = Array.Empty<RollNote>();
        InvalidateVisual();
    }

    /// <summary>A stem with a head for every note, the picked ones last so they are on top.</summary>
    /// <param name="context">Where to draw.</param>
    public override void Render(DrawingContext context)
    {
        var palette = ThemePalette.From(this);
        var colour = _colours.Of(Track);
        var half = new Pen(new SolidColorBrush(ThemePalette.Alpha(palette.Muted, 0x30)), 1);

        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        context.DrawLine(half, new Point(0, Bounds.Height / 2), new Point(Bounds.Width, Bounds.Height / 2));

        foreach (var note in (Notes ?? Array.Empty<RollNote>()).OrderBy(note => Selected?.Contains(note) == true ? 1 : 0))
        {
            double x = Along(note);

            if (x < -Head || x > Bounds.Width + Head) continue;

            var ink = Selected?.Contains(note) == true ? palette.TextBrush : new SolidColorBrush(colour);
            double y = Down(_held.Contains(note) ? Held(note) : Loud(note));

            context.DrawLine(new Pen(ink, 2), new Point(x, y), new Point(x, Bounds.Height));
            context.DrawEllipse(ink, null, new Point(x, y), 4, 4);
        }
    }
}
