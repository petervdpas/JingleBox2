using System;
using Avalonia;
using Avalonia.Media;
using JingleBox2.ViewModels.Records;

namespace JingleBox2.Views;

/// <summary>
/// Draws the waveform of an audio block, as loud as it is played: its gain and its fades are in the shape.
/// </summary>
public sealed class WavePainter
{
    /// <summary>The most points a block is drawn with, however wide it is.</summary>
    private const int MostPoints = 6000;

    /// <summary>Draws one. Nothing while the picture has not been read.</summary>
    /// <param name="context">Where to draw.</param>
    /// <param name="ink">What with.</param>
    /// <param name="room">The room for it, of which the left edge is the first line drawn.</param>
    /// <param name="audio">The block's audio.</param>
    /// <param name="into">How many lines into the block that first line is.</param>
    /// <param name="lines">How many lines are drawn.</param>
    /// <param name="lineWidth">How wide a line is.</param>
    public void Draw(DrawingContext context, IBrush ink, Rect room, LaneAudio audio, int into, int lines, double lineWidth)
    {
        if (audio.Picture is not { } picture || room.Width <= 0 || room.Height <= 0 || lineWidth <= 0) return;

        var clip = audio.Clip;
        double step = Math.Max(1, room.Width / MostPoints), middle = room.Center.Y, half = room.Height / 2;
        double ends = Math.Min((into + lines) * audio.SecondsPerLine, (picture.Seconds - clip.At(0, audio.SecondsPerLine)) / clip.PerLine(audio.SecondsPerLine) * audio.SecondsPerLine);
        int points = (int)(room.Width / step);
        var tall = new double[points + 1];

        for (int at = 0; at <= points; at++)
        {
            double line = into + at * step / lineWidth;
            double from = clip.At(line, audio.SecondsPerLine), to = clip.At(line + step / lineWidth, audio.SecondsPerLine);

            tall[at] = Math.Max(0.5, half * Math.Min(1, picture.Loudest(from, to) * clip.Gain
                * Shape(line * audio.SecondsPerLine, ends, clip.FadeIn, clip.FadeOut)));
        }

        var shape = new StreamGeometry();

        using (var draw = shape.Open())
        {
            draw.BeginFigure(new Point(room.X, middle - tall[0]), true);
            for (int at = 1; at <= points; at++) draw.LineTo(new Point(room.X + at * step, middle - tall[at]));
            for (int at = points; at >= 0; at--) draw.LineTo(new Point(room.X + at * step, middle + tall[at]));
            draw.EndFigure(true);
        }

        context.DrawGeometry(ink, null, shape);
    }

    /// <summary>How far the fades leave it at a moment of the block, as they are played.</summary>
    private static double Shape(double at, double ends, double fadeIn, double fadeOut)
    {
        double shape = at < fadeIn ? at / fadeIn : 1;

        return fadeOut > 0 && ends - at < fadeOut ? Math.Min(shape, Math.Max(0, (ends - at) / fadeOut)) : shape;
    }
}
