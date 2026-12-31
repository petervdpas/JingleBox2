using System;
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using JingleBox2.Rack.Controls.Records;

namespace JingleBox2.Views;

/// <summary>
/// The band over a stretch of the song that goes round, with how many times it does at its end.
/// </summary>
/// <remarks>One of these for both of the sequencer's rulers, so a repeat looks the same on each.</remarks>
public sealed class RepeatBand
{
    /// <summary>The room either side of the count.</summary>
    private const double Pad = 4;

    /// <summary>Draws the band.</summary>
    /// <param name="context">Where to draw.</param>
    /// <param name="palette">The theme's colours.</param>
    /// <param name="part">Where the stretch is.</param>
    public void Draw(DrawingContext context, ThemePalette palette, Rect part)
    {
        context.FillRectangle(palette.AccentTint(70), part);
        context.FillRectangle(palette.AccentBrush, new Rect(part.X, part.Y, part.Width, 2));
    }

    /// <summary>Writes how many times it goes round, where there is room for it.</summary>
    /// <param name="context">Where to draw.</param>
    /// <param name="palette">The theme's colours.</param>
    /// <param name="part">Where the stretch is.</param>
    /// <param name="times">How many times.</param>
    /// <returns>Where the count begins, or the end of the stretch where there was no room.</returns>
    public double Count(DrawingContext context, ThemePalette palette, Rect part, int times)
    {
        var said = new FormattedText("\u00d7" + times.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, Typeface.Default, 10, palette.SurfaceBrush);
        double wide = said.Width + Pad * 2, tall = Math.Min(part.Height, said.Height);

        if (part.Width < wide + 2) return part.Right;

        var plate = new Rect(part.Right - wide - 1, part.Y + (part.Height - tall) / 2, wide, tall);

        context.FillRectangle(palette.AccentBrush, plate, 3);
        context.DrawText(said, new Point(plate.X + Pad, plate.Y + (tall - said.Height) / 2));

        return plate.X;
    }
}
