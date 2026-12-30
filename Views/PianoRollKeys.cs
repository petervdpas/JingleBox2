using System;
using System.Globalization;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using JingleBox2.Rack.Controls;
using JingleBox2.Rack.Controls.Records;
using JingleBox2.Tracker.Records;

namespace JingleBox2.Views;

/// <summary>
/// The keyboard down the left of the piano roll, which says which row is which key and plays it.
/// </summary>
/// <remarks>
/// Outside the roll's scroll area so it stays in sight, and told how far the roll has been
/// scrolled, the way the names above the pattern are.
/// </remarks>
public sealed class PianoRollKeys : ThemedControl
{
    /// <summary>How far the roll beside it has been scrolled down.</summary>
    public static readonly StyledProperty<double> ScrollOffsetProperty =
        AvaloniaProperty.Register<PianoRollKeys, double>(nameof(ScrollOffset));

    /// <summary>What repaints it, and that it draws nothing outside itself.</summary>
    static PianoRollKeys()
    {
        AffectsRender<PianoRollKeys>(ScrollOffsetProperty);
        ClipToBoundsProperty.OverrideDefaultValue<PianoRollKeys>(true);
    }

    /// <inheritdoc cref="ScrollOffsetProperty"/>
    public double ScrollOffset { get => GetValue(ScrollOffsetProperty); set => SetValue(ScrollOffsetProperty, value); }

    /// <summary>A key was pressed.</summary>
    public event Action<Note>? Struck;

    /// <summary>And let go.</summary>
    public event Action? LetGo;

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        e.Pointer.Capture(this);
        Struck?.Invoke(PianoRollGrid.KeyAt(e.GetPosition(this).Y + ScrollOffset));
        e.Handled = true;
    }

    /// <inheritdoc/>
    /// <remarks>Sliding over the keys plays them one after the other.</remarks>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (ReferenceEquals(e.Pointer.Captured, this))
            Struck?.Invoke(PianoRollGrid.KeyAt(e.GetPosition(this).Y + ScrollOffset));
    }

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        e.Pointer.Capture(null);
        LetGo?.Invoke();
    }

    /// <inheritdoc/>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);

        LetGo?.Invoke();
    }

    /// <summary>The keys in sight, with the octave written on every C.</summary>
    /// <param name="context">Where to draw.</param>
    public override void Render(DrawingContext context)
    {
        var palette = ThemePalette.From(this);
        var white = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE4));
        var black = new SolidColorBrush(Color.FromRgb(0x2A, 0x2C, 0x30));
        var rule = new Pen(new SolidColorBrush(Color.FromRgb(0xB4, 0xB4, 0xB0)), 1);

        context.FillRectangle(white, new Rect(Bounds.Size));

        for (int key = 0; key < PianoRollGrid.Keys; key++)
        {
            double y = PianoRollGrid.TopOf(new Note(key)) - ScrollOffset;

            if (y > Bounds.Height || y + PianoRollGrid.RowHeight < 0) continue;

            if (PianoRollGrid.IsBlack(key))
                context.FillRectangle(black, new Rect(0, y, Bounds.Width * 0.62, PianoRollGrid.RowHeight));
            else if (key % 12 is 0 or 5)
                context.DrawLine(rule, new Point(0, y + PianoRollGrid.RowHeight - 0.5),
                                 new Point(Bounds.Width, y + PianoRollGrid.RowHeight - 0.5));

            if (key % 12 != 0) continue;

            var said = new FormattedText("C" + (key / 12).ToString(CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10, black);

            context.DrawText(said, new Point(Bounds.Width - said.Width - 4, y + (PianoRollGrid.RowHeight - said.Height) / 2));
        }

        context.DrawLine(new Pen(palette.BorderBrush, 1), new Point(Bounds.Width - 0.5, 0), new Point(Bounds.Width - 0.5, Bounds.Height));
    }
}
