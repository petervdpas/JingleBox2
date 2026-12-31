using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using JingleBox2.Rack.Controls;
using JingleBox2.Rack.Controls.Records;
using JingleBox2.Tracker.Records;
using JingleBox2.UI;
using JingleBox2.UI.Interfaces;

namespace JingleBox2.Views;

/// <summary>
/// The bars over the piano roll. Click them to put the marker there, drag along them to pick lines
/// to repeat.
/// </summary>
public sealed class RollRuler : ThemedControl
{
    /// <summary>How wide a line is drawn.</summary>
    public static readonly StyledProperty<double> LineWidthProperty =
        AvaloniaProperty.Register<RollRuler, double>(nameof(LineWidth), 1);

    /// <summary>How far the roll below has been scrolled sideways.</summary>
    public static readonly StyledProperty<double> ScrollOffsetProperty =
        AvaloniaProperty.Register<RollRuler, double>(nameof(ScrollOffset));

    /// <summary>How many lines a bar is.</summary>
    public static readonly StyledProperty<int> BarProperty =
        AvaloniaProperty.Register<RollRuler, int>(nameof(Bar), 16);

    /// <summary>How many lines a step of the roll's grid is.</summary>
    public static readonly StyledProperty<int> StepProperty =
        AvaloniaProperty.Register<RollRuler, int>(nameof(Step), 1);

    /// <summary>How many bars of the song come before this pattern.</summary>
    public static readonly StyledProperty<int> BeforeProperty =
        AvaloniaProperty.Register<RollRuler, int>(nameof(Before));

    /// <summary>The stretches that go round.</summary>
    public static readonly StyledProperty<IReadOnlyList<LineLoop>?> StretchesProperty =
        AvaloniaProperty.Register<RollRuler, IReadOnlyList<LineLoop>?>(nameof(Stretches));

    /// <summary>The lines picked, or nothing.</summary>
    public static readonly StyledProperty<LineLoop?> StretchProperty =
        AvaloniaProperty.Register<RollRuler, LineLoop?>(nameof(Stretch));

    /// <summary>The last line that plays here, or below nought for all of them.</summary>
    public static readonly StyledProperty<int> LastProperty =
        AvaloniaProperty.Register<RollRuler, int>(nameof(Last), -1);

    /// <summary>How many lines the pattern is.</summary>
    public static readonly StyledProperty<int> LinesProperty =
        AvaloniaProperty.Register<RollRuler, int>(nameof(Lines));

    /// <summary>What repaints it, and that it draws nothing outside itself.</summary>
    static RollRuler()
    {
        AffectsRender<RollRuler>(LineWidthProperty, ScrollOffsetProperty, BarProperty, BeforeProperty,
            StretchesProperty, StretchProperty, LastProperty, LinesProperty);
        ClipToBoundsProperty.OverrideDefaultValue<RollRuler>(true);
    }

    /// <inheritdoc cref="LineWidthProperty"/>
    public double LineWidth { get => GetValue(LineWidthProperty); set => SetValue(LineWidthProperty, value); }

    /// <inheritdoc cref="ScrollOffsetProperty"/>
    public double ScrollOffset { get => GetValue(ScrollOffsetProperty); set => SetValue(ScrollOffsetProperty, value); }

    /// <inheritdoc cref="BarProperty"/>
    public int Bar { get => GetValue(BarProperty); set => SetValue(BarProperty, value); }

    /// <inheritdoc cref="BeforeProperty"/>
    public int Before { get => GetValue(BeforeProperty); set => SetValue(BeforeProperty, value); }

    /// <inheritdoc cref="StepProperty"/>
    public int Step { get => GetValue(StepProperty); set => SetValue(StepProperty, value); }

    /// <inheritdoc cref="StretchesProperty"/>
    public IReadOnlyList<LineLoop>? Stretches { get => GetValue(StretchesProperty); set => SetValue(StretchesProperty, value); }

    /// <inheritdoc cref="StretchProperty"/>
    public LineLoop? Stretch { get => GetValue(StretchProperty); set => SetValue(StretchProperty, value); }

    /// <inheritdoc cref="LastProperty"/>
    public int Last { get => GetValue(LastProperty); set => SetValue(LastProperty, value); }

    /// <inheritdoc cref="LinesProperty"/>
    public int Lines { get => GetValue(LinesProperty); set => SetValue(LinesProperty, value); }

    /// <summary>A line was clicked.</summary>
    public event Action<int>? Marked;

    /// <summary>The bars are dragged along, from one place to another, in lines with their fraction.</summary>
    public event Action<double, double>? Swept;

    /// <summary>A menu is asked for on a line.</summary>
    public event Action<double>? Asked;

    /// <summary>When a press has become a drag.</summary>
    private readonly IPointerDrag _begun = new PointerDrag();

    /// <summary>What a stretch that goes round is drawn with.</summary>
    private readonly RepeatBand _band = new();

    /// <summary>Where the press landed, or nothing while no button is down.</summary>
    private Point? _from;

    /// <summary>Whether it has moved far enough to be a drag.</summary>
    private bool _dragging;

    /// <summary>The bars.</summary>
    private readonly BarRules _rules = new();

    /// <summary>The line under a point, with its fraction.</summary>
    private double LineAt(Point at) => (at.X + ScrollOffset) / LineWidth;

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        var at = e.GetPosition(this);
        var buttons = e.GetCurrentPoint(this).Properties;

        if (buttons.IsRightButtonPressed) Asked?.Invoke(LineAt(at));
        if (!buttons.IsLeftButtonPressed) return;

        _from = at;
        _dragging = false;
        e.Pointer.Capture(this);
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (_from is not { } from) return;

        var at = e.GetPosition(this);

        _dragging |= _begun.Begun(from.X, 0, at.X, 0);

        if (_dragging) Swept?.Invoke(LineAt(from), LineAt(at));
    }

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        var (from, dragged) = (_from, _dragging);

        _from = null;
        e.Pointer.Capture(null);

        if (from is not { } at || dragged) return;

        int step = Math.Max(1, Step);

        Marked?.Invoke(Math.Max(0, (int)Math.Round(LineAt(at) / step) * step));
    }

    /// <inheritdoc/>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);

        _from = null;
    }

    /// <summary>Where a stretch of lines is.</summary>
    private Rect Part(LineLoop lines) =>
        new(lines.From * LineWidth - ScrollOffset, 0, (lines.To + 1 - lines.From) * LineWidth, Bounds.Height);

    /// <summary>The bar numbers on a band of their own, over what goes round and what is picked.</summary>
    /// <param name="context">Where to draw.</param>
    public override void Render(DrawingContext context)
    {
        var palette = ThemePalette.From(this);

        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        context.FillRectangle(palette.RowShade(10), new Rect(Bounds.Size));

        var stretches = Stretches ?? Array.Empty<LineLoop>();

        foreach (var one in stretches) _band.Draw(context, palette, Part(one));

        _rules.Number(context, palette, LineWidth, Math.Max(1, Bar / 4), Math.Max(1, Bar), Bounds.Height, ScrollOffset, Bounds.Width, Before);

        foreach (var one in stretches) _band.Count(context, palette, Part(one), one.Times);

        if (Last >= 0 && Last + 1 < Lines)
            context.FillRectangle(new SolidColorBrush(ThemePalette.Alpha(palette.Surface, 0xB0)), Part(new LineLoop(Last + 1, Lines - 1, 1)));

        if (Stretch is { } picked)
            context.DrawRectangle(palette.AccentTint(40), new Pen(palette.AccentBrush, 1), Part(picked).Deflate(0.5));
    }
}
