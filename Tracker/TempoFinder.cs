using System;
using JingleBox2.Tracker.Interfaces;

namespace JingleBox2.Tracker;

/// <inheritdoc/>
/// <remarks>
/// What is listened to is how fast the loudness rises, two hundred times a second. How well that
/// agrees with itself a beat later gives the tempo to a few per cent, and how well the rises line
/// up over a longer and longer stretch narrows it down until it holds over the whole recording.
/// </remarks>
public sealed class TempoFinder : ITempoFinder
{
    /// <summary>How many times a second the loudness is looked at.</summary>
    private const double Rate = 200;

    /// <summary>The slowest and the fastest beat looked for, in beats a minute.</summary>
    private const double Slowest = 60, Fastest = 200;

    /// <summary>How much of itself a rhythm has to repeat to be one.</summary>
    private const double Steady = 0.2;

    /// <summary>How much worse another tempo of the same rhythm may fit and still be one it has.</summary>
    private const double AsGood = 0.6;

    /// <summary>The longest a loop is that is tried as one, two and four bars, in seconds.</summary>
    private const double ShortLoop = 8;

    /// <summary>How much of itself such a loop has to repeat from beat to beat.</summary>
    private const double SteadyLoop = 0.3;

    /// <summary>How many beats on a rhythm is held against itself.</summary>
    private const int Beats = 8;

    /// <summary>How much of a long recording is enough to find it roughly, in seconds.</summary>
    private const double Enough = 60;

    /// <summary>The longest loop, in beats, whose length is taken to be whole bars.</summary>
    private const int LongestLoop = 64;

    /// <summary>How far the beats may be from that, as a part of the tempo.</summary>
    private const double Hair = 0.01;

    /// <inheritdoc/>
    public double Find(ReadOnlySpan<float> peaks, double seconds, double near)
    {
        if (!double.IsFinite(seconds) || seconds < 1 || peaks.Length < seconds * Rate / 4) return 0;

        var rises = Rises(peaks, seconds);

        near = double.IsFinite(near) ? Math.Clamp(near, Slowest, Fastest) : 120;

        if (Loop(rises, seconds, near) is > 0 and var loop) return loop;

        double rough = Rough(rises, near);

        if (rough <= 0) return 0;

        double tempo = Narrowed(rises, rough);
        double bars = Math.Round(tempo * seconds / 60 / 4) * 4;

        if (bars is >= 4 and <= LongestLoop && Math.Abs(bars * 60 / seconds / tempo - 1) < Hair) return bars * 60 / seconds;

        double whole = Math.Round(tempo);

        return Math.Abs(whole / tempo - 1) * seconds < 0.03 ? whole : tempo;
    }

    /// <summary>How much louder it gets at each moment, less the average of that.</summary>
    private static double[] Rises(ReadOnlySpan<float> peaks, double seconds)
    {
        var rises = new double[(int)(seconds * Rate)];
        double before = 0, older = 0, sum = 0;

        for (int at = 0; at < rises.Length; at++)
        {
            int from = (int)((long)at * peaks.Length / rises.Length);
            int to = Math.Max(from + 1, (int)((long)(at + 1) * peaks.Length / rises.Length));
            double loud = 0;

            for (int peak = from; peak < to && peak < peaks.Length; peak++) loud = Math.Max(loud, Math.Abs(peaks[peak]));

            loud = Math.Log(1 + 100 * loud);
            sum += rises[at] = Math.Max(0, loud - Math.Max(before, older));
            (older, before) = (before, loud);
        }

        for (int at = 0; at < rises.Length; at++) rises[at] -= sum / rises.Length;

        return rises;
    }

    /// <summary>Roughly how fast the beats go, or nought where nothing repeats.</summary>
    /// <remarks>
    /// By how well the rhythm agrees with itself after one beat and after two and on to eight. One
    /// that is only a figure in it, such as three eighths of a syncopated kick, falls between the
    /// others sooner or later.
    /// </remarks>
    private static double Rough(double[] rises, double near)
    {
        int beat = (int)(60 * Rate / Slowest) + 2;
        int from = Math.Max(0, (rises.Length - (int)(Enough * Rate)) / 2), length = Math.Min(rises.Length, (int)(Enough * Rate));
        var same = new double[Math.Min(Beats * beat, length * 3 / 4)];
        double all = Same(rises, from, length, 0);

        if (all <= 0) return 0;

        for (int lag = 0; lag < same.Length; lag++) same[lag] = Same(rises, from, length, lag) / all;

        double best = 0, most = 0;

        for (double tempo = Slowest; tempo <= Fastest; tempo *= 1.004)
        {
            double fit = Fit(same, tempo);
            if (fit > most) (best, most) = (tempo, fit);
        }

        if (most < Steady) return 0;

        double half = Best(same, best / 2), twice = Best(same, best * 2);

        return Nearest(near, most * AsGood, (half, Fit(same, half)), (best, most), (twice, Fit(same, twice)));
    }

    /// <summary>The tempo within a hair of one that fits best.</summary>
    private static double Best(double[] same, double middle)
    {
        double best = middle;

        for (double tempo = middle * 0.98; tempo <= middle * 1.02; tempo *= 1.004)
            if (Fit(same, tempo) > Fit(same, best)) best = tempo;

        return best;
    }

    /// <summary>Of tempos from slow to fast, the nearest to the song's that fits well enough, or nought.</summary>
    /// <remarks>Of two that are about as near the slower one, which is what a listener taps along to.</remarks>
    private static double Nearest(double near, double enough, params (double Tempo, double Fit)[] tempos)
    {
        double chosen = 0, away = double.PositiveInfinity;

        foreach (var (tempo, fit) in tempos)
        {
            double off = Math.Abs(Math.Log(tempo / near));

            if (tempo < Slowest || tempo > Fastest || fit < enough || off > away - 0.1) continue;

            (chosen, away) = (tempo, off);
        }

        return chosen;
    }

    /// <summary>The tempo of a short loop of one, two or four bars, or nought where it is none.</summary>
    /// <remarks>Held against itself round and round, the way it is going to be played.</remarks>
    private static double Loop(double[] rises, double seconds, double near)
    {
        if (seconds > ShortLoop) return 0;

        var fits = new (double Tempo, double Fit)[3];
        double all = 0, most = 0;

        foreach (double rise in rises) all += rise * rise;

        for (int at = 0, beats = 4; at < fits.Length; at++, beats *= 2)
        {
            double sum = 0;

            for (int beat = 1; beat < beats; beat++)
            {
                int lag = (int)Math.Round((double)beat * rises.Length / beats);

                for (int moment = 0; moment < rises.Length; moment++)
                    sum += rises[moment] * Math.Max(rises[(moment + lag) % rises.Length],
                        Math.Max(rises[(moment + lag + 1) % rises.Length], rises[(moment + lag + rises.Length - 1) % rises.Length]));
            }

            fits[at] = (beats * 60 / seconds, all > 0 ? sum / all / (beats - 1) : 0);
            if (fits[at].Tempo is >= Slowest and <= Fastest) most = Math.Max(most, fits[at].Fit);
        }

        return most < SteadyLoop ? 0 : Nearest(near, most * AsGood, fits);
    }

    /// <summary>How much of the rhythm is there again after each of the next beats of a tempo, on average.</summary>
    private static double Fit(double[] same, double tempo)
    {
        double lag = 60 * Rate / tempo, sum = 0;
        int beats = 0;

        for (int beat = 1; beat <= Beats && (int)(beat * lag) + 1 < same.Length; beat++, beats++)
        {
            int at = (int)(beat * lag);
            sum += same[at] + (same[at + 1] - same[at]) * (beat * lag - at);
        }

        return beats == 0 ? 0 : sum / beats;
    }

    /// <summary>How much of a rhythm is there again so many moments later, moments a little off counted for less.</summary>
    private static double Same(double[] rises, int from, int length, int lag)
    {
        double sum = 0;

        for (int at = from; at + lag + 1 < from + length; at++)
            sum += rises[at] * (rises[at + lag] + 0.5 * ((at + lag > 0 ? rises[at + lag - 1] : 0) + rises[at + lag + 1]));

        return sum / Math.Max(1, length - lag);
    }

    /// <summary>The tempo at which the beats line up over the whole recording.</summary>
    private static double Narrowed(double[] rises, double tempo)
    {
        for (int length = Math.Min(rises.Length, (int)(8 * Rate)); ; length = Math.Min(rises.Length, 2 * length))
        {
            double step = 60 * Rate / length / 32, best = tempo, most = -1;

            for (int away = -12; away <= 12; away++)
            {
                double fit = Beating(rises, length, tempo + away * step);
                if (fit > most) (best, most) = (tempo + away * step, fit);
            }

            double below = Beating(rises, length, best - step), above = Beating(rises, length, best + step), bend = below - 2 * most + above;

            tempo = best + (bend < 0 ? Math.Clamp(0.5 * (below - above) / bend, -1, 1) * step : 0);

            if (length == rises.Length) return tempo;
        }
    }

    /// <summary>How well the rises in a stretch line up with the beats of a tempo and halfway between them.</summary>
    private static double Beating(double[] rises, int length, double tempo) =>
        LineUp(rises, length, tempo) + LineUp(rises, length, 2 * tempo);

    /// <summary>How much of the rises in a stretch falls together on the beats of a tempo.</summary>
    private static double LineUp(double[] rises, int length, double tempo)
    {
        double turn = 2 * Math.PI * tempo / 60 / Rate;
        double stepX = Math.Cos(turn), stepY = Math.Sin(turn), x = 1, y = 0, sumX = 0, sumY = 0;

        for (int at = 0; at < length; at++)
        {
            sumX += rises[at] * x;
            sumY += rises[at] * y;
            (x, y) = (x * stepX - y * stepY, x * stepY + y * stepX);
        }

        return Math.Sqrt(sumX * sumX + sumY * sumY);
    }
}
