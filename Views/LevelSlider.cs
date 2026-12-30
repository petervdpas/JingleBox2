using System;
using Avalonia;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using JingleBox2.Rack.Controls;
using JingleBox2.Rack.Controls.Records;

namespace JingleBox2.Views;

/// <summary>
/// A track's level lying on its side, for a track's header: the mixer's own fader where there is no
/// room for one standing up.
/// </summary>
/// <remarks>
/// Drag anywhere on it, turn the wheel over it, or double click for nought decibels. The scale is
/// finer around nought than down where nothing is heard, as on a desk.
/// </remarks>
public sealed class LevelSlider : ThemedControl
{
    /// <summary>The bottom of the scale, in decibels.</summary>
    private const double Least = -60;

    /// <summary>The top of it.</summary>
    private const double Most = 6;

    /// <summary>The level, in decibels.</summary>
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<LevelSlider, double>(nameof(Value), defaultBindingMode: BindingMode.TwoWay);

    /// <summary>What repaints it.</summary>
    static LevelSlider() => AffectsRender<LevelSlider>(ValueProperty);

    /// <inheritdoc cref="ValueProperty"/>
    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    /// <summary>How far along a level is, from nought to one.</summary>
    private static double Along(double level) =>
        Math.Pow(Math.Clamp((level - Least) / (Most - Least), 0, 1), 2);

    /// <summary>The level that far along, in tenths.</summary>
    private static double At(double along) =>
        Math.Round(Least + (Most - Least) * Math.Sqrt(Math.Clamp(along, 0, 1)), 1);

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        if (e.ClickCount == 2)
        {
            Value = 0;
            return;
        }

        e.Pointer.Capture(this);
        Value = At(e.GetPosition(this).X / Math.Max(1, Bounds.Width));
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (ReferenceEquals(e.Pointer.Captured, this)) Value = At(e.GetPosition(this).X / Math.Max(1, Bounds.Width));
    }

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        e.Pointer.Capture(null);
    }

    /// <inheritdoc/>
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);

        Value = Math.Clamp(Math.Round(Value + Math.Sign(e.Delta.Y) * 0.5, 1), Least, Most);
        e.Handled = true;
    }

    /// <summary>The track filled as far as the level, a mark at nought, and the reading on top.</summary>
    /// <param name="context">Where to draw.</param>
    public override void Render(DrawingContext context)
    {
        var palette = ThemePalette.From(this);
        var all = new Rect(Bounds.Size);

        context.DrawRectangle(palette.RowShade(24), null, all, 3, 3);

        using (context.PushClip(new RoundedRect(all, 3)))
            context.FillRectangle(palette.AccentTint(110), new Rect(0, 0, Bounds.Width * Along(Value), Bounds.Height));

        double nought = Math.Round(Bounds.Width * Along(0)) + 0.5;
        context.DrawLine(new Pen(palette.MutedBrush, 1), new Point(nought, 0), new Point(nought, 4));

        string words = Value <= Least ? "-inf dB" : Value.ToString("+0.0;-0.0;0.0", System.Globalization.CultureInfo.InvariantCulture) + " dB";
        var said = new FormattedText(words, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            Typeface.Default, 10, palette.TextBrush);

        context.DrawText(said, new Point(6, (Bounds.Height - said.Height) / 2));
    }
}
