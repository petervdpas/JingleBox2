using System;
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using JingleBox2.Rack.Controls.Records;

namespace JingleBox2.Views;

/// <summary>
/// The bars and beats behind the sequencer's two pictures, and the numbers over them.
/// </summary>
/// <remarks>
/// One of these for the ruler, the blocks and the roll, so a line in one stands over the same line
/// in the next. How much is drawn follows from how far it is zoomed: what would be closer together
/// than a hand can use is left out.
/// </remarks>
public sealed class BarRules
{
    /// <summary>The least room between two rules.</summary>
    private const double Closest = 9;

    /// <summary>The least room for a number.</summary>
    private const double NumberRoom = 34;

    /// <summary>How many lines apart the finest rules are at a zoom: a line, a beat, or some bars.</summary>
    /// <param name="wide">How wide a line is drawn.</param>
    /// <param name="beat">How many lines a beat is.</param>
    /// <param name="bar">How many lines a bar is.</param>
    public int Finest(double wide, int beat, int bar)
    {
        if (wide >= Closest) return 1;
        if (wide * beat >= Closest) return beat;

        int step = bar;
        while (wide * step < Closest) step *= 2;

        return step;
    }

    /// <summary>Draws the rules from top to bottom.</summary>
    /// <param name="context">Where to draw.</param>
    /// <param name="palette">The theme's colours.</param>
    /// <param name="wide">How wide a line is.</param>
    /// <param name="lines">How many lines to cover.</param>
    /// <param name="beat">How many lines a beat is.</param>
    /// <param name="bar">How many lines a bar is.</param>
    /// <param name="height">How tall.</param>
    /// <param name="offset">How far it has been scrolled sideways.</param>
    /// <param name="width">How wide the part in sight is.</param>
    public void Draw(DrawingContext context, ThemePalette palette, double wide, int lines, int beat, int bar,
                     double height, double offset, double width)
    {
        var fine = new Pen(new SolidColorBrush(ThemePalette.Alpha(palette.Muted, 0x16)), 1);
        var onBeat = new Pen(new SolidColorBrush(ThemePalette.Alpha(palette.Muted, 0x34)), 1);
        var onBar = new Pen(new SolidColorBrush(ThemePalette.Alpha(palette.Muted, 0x80)), 1);
        int step = Finest(wide, beat, bar);

        for (int line = (int)(offset / wide) / step * step; line <= lines; line += step)
        {
            double x = Math.Round(line * wide - offset) + 0.5;

            if (x > width) break;

            context.DrawLine(line % bar == 0 ? onBar : line % beat == 0 ? onBeat : fine, new Point(x, 0), new Point(x, height));
        }
    }

    /// <summary>Draws the bar numbers, and the beats between them once there is room.</summary>
    /// <param name="context">Where to draw.</param>
    /// <param name="palette">The theme's colours.</param>
    /// <param name="wide">How wide a line is.</param>
    /// <param name="beat">How many lines a beat is.</param>
    /// <param name="bar">How many lines a bar is.</param>
    /// <param name="height">How tall the ruler is.</param>
    /// <param name="offset">How far it has been scrolled sideways.</param>
    /// <param name="width">How wide the ruler is.</param>
    /// <param name="before">How many bars of the song come before the first one here.</param>
    public void Number(DrawingContext context, ThemePalette palette, double wide, int beat, int bar,
                       double height, double offset, double width, int before = 0)
    {
        bool beats = wide * beat >= NumberRoom;
        int step = beats ? beat : bar;
        while (wide * step < NumberRoom) step *= 2;

        var tick = new Pen(new SolidColorBrush(ThemePalette.Alpha(palette.Muted, 0x90)), 1);

        for (int line = (int)(offset / wide) / step * step; line * wide - offset <= width; line += step)
        {
            double x = Math.Round(line * wide - offset) + 0.5;
            bool whole = line % bar == 0;
            string words = (before + line / bar + 1).ToString(CultureInfo.InvariantCulture) +
                           (whole ? "" : "." + (line % bar / beat + 1).ToString(CultureInfo.InvariantCulture));

            context.DrawLine(tick, new Point(x, whole ? 3 : height * 0.55), new Point(x, height));

            var said = new FormattedText(words, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                Typeface.Default, whole ? 11 : 9.5, whole ? palette.TextBrush : palette.MutedBrush);

            context.DrawText(said, new Point(x + 4, (height - said.Height) / 2 - 1));
        }
    }
}
