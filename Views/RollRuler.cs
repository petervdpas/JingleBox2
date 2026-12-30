using System;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using JingleBox2.Rack.Controls;
using JingleBox2.Rack.Controls.Records;

namespace JingleBox2.Views;

/// <summary>The bars over the piano roll. Click or drag along them to put the marker there.</summary>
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

    /// <summary>What repaints it, and that it draws nothing outside itself.</summary>
    static RollRuler()
    {
        AffectsRender<RollRuler>(LineWidthProperty, ScrollOffsetProperty, BarProperty, BeforeProperty);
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

    /// <summary>A line was clicked.</summary>
    public event Action<int>? Marked;

    /// <summary>The bars.</summary>
    private readonly BarRules _rules = new();

    /// <summary>Says which line a point is on, to the nearest step.</summary>
    private void Say(Point at)
    {
        int step = Math.Max(1, Step);

        Marked?.Invoke(Math.Max(0, (int)Math.Round((at.X + ScrollOffset) / LineWidth / step) * step));
    }

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        e.Pointer.Capture(this);
        Say(e.GetPosition(this));
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (ReferenceEquals(e.Pointer.Captured, this)) Say(e.GetPosition(this));
    }

    /// <summary>The bar numbers on a band of their own.</summary>
    /// <param name="context">Where to draw.</param>
    public override void Render(DrawingContext context)
    {
        var palette = ThemePalette.From(this);

        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        context.FillRectangle(palette.RowShade(10), new Rect(Bounds.Size));

        _rules.Number(context, palette, LineWidth, Math.Max(1, Bar / 4), Math.Max(1, Bar), Bounds.Height, ScrollOffset, Bounds.Width, Before);
    }
}
