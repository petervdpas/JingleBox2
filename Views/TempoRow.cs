using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using JingleBox2.Rack.Controls;
using JingleBox2.Rack.Controls.Records;
using JingleBox2.Tracker.Records;

namespace JingleBox2.Views;

/// <summary>
/// The song's tempo as a line along the sequencer's bars, with the points it goes through.
/// </summary>
/// <remarks>
/// Take hold of the line anywhere and drag it: that puts a point there, which follows the hand up
/// and down for its tempo and sideways for its place. Double click a place off the line for a point,
/// or a point to take it out; the right button takes one out as well.
///
/// The height covers the tempos the song has with some room round them, rather than all a song
/// allows, or a speedup of a few beats would be a line nobody can see. It stays put while a point
/// is in the hand, and a point pulled past the edge goes on.
/// </remarks>
public sealed class TempoRow : ThemedControl
{
    /// <summary>How near a point the pointer takes hold of it.</summary>
    private const double Grab = 9;

    /// <summary>Half the side of the square on a point.</summary>
    private const double PointSize = 3.5;

    /// <summary>The room kept above the highest tempo, where the numbers go, and under the lowest.</summary>
    private const double Above = 17, Below = 6;

    /// <summary>The least the height covers, in beats a minute, so one point still has a way to go.</summary>
    private const double LeastSpan = 40;

    /// <summary>The song's tempo points.</summary>
    public static readonly StyledProperty<IReadOnlyList<TempoPoint>?> PointsProperty =
        AvaloniaProperty.Register<TempoRow, IReadOnlyList<TempoPoint>?>(nameof(Points));

    /// <summary>Whether the tempo stays at each point until the next.</summary>
    public static readonly StyledProperty<bool> HoldsProperty =
        AvaloniaProperty.Register<TempoRow, bool>(nameof(Holds));

    /// <summary>The song's own tempo, which it plays at while there are no points.</summary>
    public static readonly StyledProperty<double> BpmProperty =
        AvaloniaProperty.Register<TempoRow, double>(nameof(Bpm), TrackerTiming.DefaultBpm);

    /// <summary>How many lines the song is.</summary>
    public static readonly StyledProperty<int> SongLinesProperty =
        AvaloniaProperty.Register<TempoRow, int>(nameof(SongLines));

    /// <summary>How wide a line of the song is drawn.</summary>
    public static readonly StyledProperty<double> LineWidthProperty =
        AvaloniaProperty.Register<TempoRow, double>(nameof(LineWidth), 1);

    /// <summary>How far the tracks below have been scrolled sideways.</summary>
    public static readonly StyledProperty<double> ScrollOffsetProperty =
        AvaloniaProperty.Register<TempoRow, double>(nameof(ScrollOffset));

    /// <summary>How many lines a bar is.</summary>
    public static readonly StyledProperty<int> BarProperty =
        AvaloniaProperty.Register<TempoRow, int>(nameof(Bar), 16);

    /// <summary>What repaints it, and that it draws nothing outside itself.</summary>
    static TempoRow()
    {
        AffectsRender<TempoRow>(PointsProperty, HoldsProperty, BpmProperty, SongLinesProperty, LineWidthProperty,
            ScrollOffsetProperty, BarProperty);
        ClipToBoundsProperty.OverrideDefaultValue<TempoRow>(true);
    }

    /// <inheritdoc cref="PointsProperty"/>
    public IReadOnlyList<TempoPoint>? Points { get => GetValue(PointsProperty); set => SetValue(PointsProperty, value); }

    /// <inheritdoc cref="HoldsProperty"/>
    public bool Holds { get => GetValue(HoldsProperty); set => SetValue(HoldsProperty, value); }

    /// <inheritdoc cref="BpmProperty"/>
    public double Bpm { get => GetValue(BpmProperty); set => SetValue(BpmProperty, value); }

    /// <inheritdoc cref="SongLinesProperty"/>
    public int SongLines { get => GetValue(SongLinesProperty); set => SetValue(SongLinesProperty, value); }

    /// <inheritdoc cref="LineWidthProperty"/>
    public double LineWidth { get => GetValue(LineWidthProperty); set => SetValue(LineWidthProperty, value); }

    /// <inheritdoc cref="ScrollOffsetProperty"/>
    public double ScrollOffset { get => GetValue(ScrollOffsetProperty); set => SetValue(ScrollOffsetProperty, value); }

    /// <inheritdoc cref="BarProperty"/>
    public int Bar { get => GetValue(BarProperty); set => SetValue(BarProperty, value); }

    /// <summary>A point is wanted on a line, at the tempo the song has there.</summary>
    public event Action<int>? Added;

    /// <summary>
    /// A point is dragged: the line it is on, the line and the tempo it goes to, and whether this
    /// is the start of the drag. The answer is the line it is on now.
    /// </summary>
    public event Func<int, int, double, bool, int>? Moved;

    /// <summary>The point on a line is wanted out.</summary>
    public event Action<int>? Removed;

    /// <summary>The bars behind it.</summary>
    private readonly BarRules _rules = new();

    /// <summary>When a press has become a drag.</summary>
    private readonly UI.Interfaces.IPointerDrag _begun = new UI.PointerDrag();

    /// <summary>The pointer over the line between two points.</summary>
    private static readonly Cursor OverLine = new(StandardCursorType.SizeNorthSouth);

    /// <summary>The pointer over a point.</summary>
    private static readonly Cursor OverPoint = new(StandardCursorType.SizeAll);

    /// <summary>The line of the point in the hand, or -1.</summary>
    private int _held = -1;

    /// <summary>What that point was as it was taken hold of.</summary>
    private TempoPoint _was;

    /// <summary>Where the press landed.</summary>
    private Point _from;

    /// <summary>Whether that press put the point there, which makes the drag part of the same step.</summary>
    private bool _fresh;

    /// <summary>
    /// The line of the point the last press put there, or -1, so a double click on the line leaves
    /// its point rather than taking it out again.
    /// </summary>
    private int _new = -1;

    /// <summary>Whether the point has moved since.</summary>
    private bool _dragging;

    /// <summary>The tempos the height covers while a point is in the hand.</summary>
    private (double Low, double High)? _kept;

    /// <summary>The tempos the height covers.</summary>
    private (double Low, double High) Span
    {
        get
        {
            if (_kept is { } kept) return kept;

            var points = Points ?? Array.Empty<TempoPoint>();
            double low = points.Count > 0 ? points.Min(point => point.Bpm) : Bpm;
            double high = points.Count > 0 ? points.Max(point => point.Bpm) : Bpm;
            double more = Math.Max(0, LeastSpan - (high - low)) / 2;

            return (low - more, high + more);
        }
    }

    /// <summary>Where a line is drawn.</summary>
    private double X(int line) => line * LineWidth - ScrollOffset;

    /// <summary>Where a tempo is drawn, held inside the row.</summary>
    private double Y(double bpm)
    {
        var (low, high) = Span;

        return Math.Clamp(Above + (high - bpm) / (high - low) * Room, PointSize, Math.Max(PointSize, Bounds.Height - PointSize));
    }

    /// <summary>How many pixels the tempos have.</summary>
    private double Room => Math.Max(1, Bounds.Height - Above - Below);

    /// <summary>The nearest rule to a place, inside the song.</summary>
    private int LineAt(double x)
    {
        int step = _rules.Finest(LineWidth, Math.Max(1, Bar / 4), Bar);

        return Math.Clamp((int)Math.Round((x + ScrollOffset) / LineWidth / step) * step, 0, Math.Max(0, SongLines - 1));
    }

    /// <summary>Whether a place is on the line, inside the song.</summary>
    private bool OnLine(Point at)
    {
        if (at.X < X(0) || at.X > X(SongLines) || SongLines <= 0) return false;

        var points = Points ?? Array.Empty<TempoPoint>();
        if (points.Count == 0) return Math.Abs(Y(Bpm) - at.Y) <= Grab;

        TempoPoint before = points[0], after = points[^1];

        foreach (var point in points)
        {
            if (X(point.Line) <= at.X) before = point;
            else { after = point; break; }
        }

        double from = X(before.Line), to = X(after.Line);
        double low = Y(before.Bpm), high = Y(after.Bpm);
        double y = Holds || to <= from || at.X <= from ? low : low + (high - low) * (at.X - from) / (to - from);

        return Math.Abs(y - at.Y) <= Grab;
    }

    /// <summary>The point under a place, or nothing.</summary>
    private TempoPoint? Under(Point at)
    {
        TempoPoint? found = null;
        double best = Grab;

        foreach (var point in Points ?? Array.Empty<TempoPoint>())
        {
            double away = Math.Max(Math.Abs(X(point.Line) - at.X), Math.Abs(Y(point.Bpm) - at.Y));

            if (away > best) continue;

            best = away;
            found = point;
        }

        return found;
    }

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        var at = e.GetPosition(this);
        var buttons = e.GetCurrentPoint(this).Properties;
        var under = Under(at);

        bool again = e.ClickCount == 2;
        bool kept = again && under?.Line == _new;

        _new = -1;
        _fresh = false;
        e.Handled = true;

        if (under is { } gone && (buttons.IsRightButtonPressed || (buttons.IsLeftButtonPressed && again && !kept)))
        {
            LetGo();
            Removed?.Invoke(gone.Line);

            return;
        }

        if (!buttons.IsLeftButtonPressed) return;

        if (under is null && (again || OnLine(at)))
        {
            int line = LineAt(at.X);

            _fresh = (Points ?? Array.Empty<TempoPoint>()).All(point => point.Line != line);
            _new = _fresh ? line : -1;

            Added?.Invoke(line);
            under = (Points ?? Array.Empty<TempoPoint>()).Where(point => point.Line == line).Cast<TempoPoint?>().FirstOrDefault();
        }

        if (under is not { } point) return;

        _kept = Span;
        _held = point.Line;
        _was = point;
        _from = at;
        _dragging = false;
        e.Pointer.Capture(this);
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        var at = e.GetPosition(this);

        if (_held < 0)
        {
            Cursor = Under(at) is not null ? OverPoint : OnLine(at) ? OverLine : null;

            return;
        }

        bool first = !_dragging && !_fresh;

        _dragging |= _begun.Begun(_from.X, _from.Y, at.X, at.Y);
        if (!_dragging) return;

        var (low, high) = Span;
        double bpm = Math.Clamp(Math.Round(_was.Bpm + (_from.Y - at.Y) / Room * (high - low)), TrackerTiming.MinBpm, TrackerTiming.MaxBpm);
        int to = Math.Abs(at.X - _from.X) < _begun.Threshold ? _was.Line : LineAt(X(_was.Line) + at.X - _from.X);

        int line = Moved?.Invoke(_held, to, bpm, first) ?? -1;

        if (line >= 0) _held = line;
    }

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        LetGo();
        e.Pointer.Capture(null);
    }

    /// <inheritdoc/>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);

        LetGo();
    }

    /// <summary>Puts down the point in the hand, and the height goes round the tempos as they are now.</summary>
    private void LetGo()
    {
        _held = -1;
        _dragging = false;
        _kept = null;
        InvalidateVisual();
    }

    /// <summary>The bars, the line with what is under it, and the points with their tempos.</summary>
    /// <remarks>
    /// A number that would run into the one before it is left out, except on the point in the hand.
    /// A song at one tempo is drawn paler, being a line with nothing on it to take hold of.
    /// </remarks>
    /// <param name="context">Where to draw.</param>
    public override void Render(DrawingContext context)
    {
        var palette = ThemePalette.From(this);
        var points = Points ?? Array.Empty<TempoPoint>();
        double end = X(SongLines);

        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        _rules.Draw(context, palette, LineWidth, SongLines, Math.Max(1, Bar / 4), Bar, Bounds.Height, ScrollOffset, Bounds.Width);

        double first = points.Count > 0 ? points[0].Bpm : Bpm;
        var line = new StreamGeometry();

        using (var draw = line.Open())
        {
            var at = new Point(X(0), Y(first));

            draw.BeginFigure(at, false);

            foreach (var point in points)
            {
                if (Holds) draw.LineTo(new Point(X(point.Line), at.Y));

                at = new Point(X(point.Line), Y(point.Bpm));
                draw.LineTo(at);
            }

            draw.LineTo(new Point(end, at.Y));
            draw.EndFigure(false);
        }

        context.DrawGeometry(null, new Pen(points.Count > 0 ? palette.AccentBrush : palette.MutedBrush, 1.5), line);

        if (points.Count == 0)
        {
            Say(context, palette, Bpm, Math.Max(4, X(0) + 4), Y(Bpm));

            return;
        }

        double free = double.NegativeInfinity;

        foreach (var point in points)
        {
            double x = X(point.Line), y = Y(point.Bpm);

            if (x < -Grab || x > Bounds.Width + Grab) continue;

            context.FillRectangle(palette.AccentBrush, new Rect(x - PointSize, y - PointSize, PointSize * 2, PointSize * 2));

            if (x < free && point.Line != _held) continue;

            free = x + 4 + Say(context, palette, point.Bpm, Math.Max(2, x - PointSize), y);
        }
    }

    /// <summary>Writes a tempo over a place on the line.</summary>
    /// <returns>How wide it is.</returns>
    private static double Say(DrawingContext context, ThemePalette palette, double bpm, double x, double y)
    {
        var said = new FormattedText(bpm.ToString("0.#", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, Typeface.Default, 10, palette.TextBrush);

        context.DrawText(said, new Point(x, Math.Max(0, y - PointSize - 1 - said.Height)));

        return said.Width;
    }
}
