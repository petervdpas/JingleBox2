using System;
using System.Linq;
using JingleBox2.Tracker;
using JingleBox2.Tracker.Interfaces;
using Xunit;

namespace JingleBox2.Tests;

/// <summary>Finding a recording's own tempo from its peaks.</summary>
public class TempoFinderTests
{
    /// <summary>What is being asked.</summary>
    private readonly ITempoFinder _finder = new TempoFinder();

    /// <summary>How many peaks a second these pictures have.</summary>
    private const int Rate = 1000;

    /// <summary>A beat: a hit on every quarter, the second and fourth harder, and hats between them, played by a hand.</summary>
    private static float[] Beat(double tempo, double seconds, double before = 0, double loose = 0, double noise = 0)
    {
        var peaks = new float[(int)(seconds * Rate)];
        var random = new Random(5);
        double eighth = 30 / tempo;

        for (int hit = 0; before + hit * eighth < seconds; hit++)
        {
            double loud = hit % 2 == 1 ? 0.2 : hit % 4 == 2 ? 0.9 : 0.7;
            int start = (int)((before + hit * eighth + loose * (random.NextDouble() - 0.5)) * Rate);

            for (int at = 0; at < 120; at++)
                if (start + at >= 0 && start + at < peaks.Length)
                    peaks[start + at] = Math.Max(peaks[start + at], (float)(loud * Math.Exp(-at / 25.0)));
        }

        for (int at = 0; at < peaks.Length; at++) peaks[at] += (float)(noise * random.NextDouble());

        return peaks;
    }

    /// <summary>A loop of whole bars gives its tempo as exactly as its length does.</summary>
    [Theory]
    [InlineData(72, 2)]
    [InlineData(93.5, 2)]
    [InlineData(100, 1)]
    [InlineData(120, 4)]
    [InlineData(128, 8)]
    [InlineData(174, 4)]
    public void A_loop(double tempo, int bars)
    {
        double seconds = bars * 240 / tempo;

        Assert.Equal(tempo, _finder.Find(Beat(tempo, seconds), seconds, tempo), 1);
    }

    /// <summary>A kick that is off the beat half the time does not fool it: kick on one and the and of three, snare on two and four.</summary>
    [Theory]
    [InlineData(84)]
    [InlineData(100)]
    [InlineData(127.5)]
    public void A_syncopated_kick(double tempo)
    {
        double seconds = 960 / tempo;
        var peaks = new float[(int)(seconds * Rate)];

        for (int eighth = 0; eighth < 32; eighth++)
            for (int at = 0; at < 120 && (int)(eighth * 30 / tempo * Rate) + at < peaks.Length; at++)
                peaks[(int)(eighth * 30 / tempo * Rate) + at] = (float)((eighth % 8 is 0 or 5 ? 0.8 : eighth % 4 == 2 ? 0.7 : 0.2) * Math.Exp(-at / 25.0));

        Assert.Equal(tempo, _finder.Find(peaks, seconds, 120), 1);
    }

    /// <summary>A long recording that is no whole number of bars, starts late and is played loosely, over a noise.</summary>
    [Theory]
    [InlineData(87.3)]
    [InlineData(118)]
    [InlineData(141.7)]
    public void A_long_recording(double tempo)
    {
        double found = _finder.Find(Beat(tempo, 187, 1.37, 0.02, 0.05), 187, 120);

        Assert.InRange(Math.Abs(found / tempo - 1) * 187, 0, 0.08);
    }

    /// <summary>Of a rhythm that goes at 85 and at 170, the one nearest the song is given.</summary>
    [Theory]
    [InlineData(90, 85)]
    [InlineData(175, 170)]
    public void Twice_as_fast(double song, double expected) =>
        Assert.Equal(expected, _finder.Find(Beat(170, 32 * 60 / 170.0), 32 * 60 / 170.0, song), 1);

    /// <summary>Nothing is made up where there is no beat, or nothing at all.</summary>
    [Fact]
    public void No_beat()
    {
        var random = new Random(3);

        Assert.Equal(0, _finder.Find(new float[5000], 5, 120));
        Assert.Equal(0, _finder.Find(Enumerable.Repeat(0.5f, 5000).ToArray(), 5, 120));
        Assert.Equal(0, _finder.Find(Enumerable.Range(0, 5000).Select(_ => (float)random.NextDouble()).ToArray(), 5, 120));
        Assert.Equal(0, _finder.Find(Beat(107, 4.1).Take(300).Concat(new float[3800]).ToArray(), 4.1, 120));
        Assert.Equal(0, _finder.Find(Enumerable.Range(0, 20000).Select(_ => (float)random.NextDouble()).ToArray(), 20, 120));
        Assert.Equal(0, _finder.Find(Beat(120, 0.5), 0.5, 120));
        Assert.Equal(0, _finder.Find(ReadOnlySpan<float>.Empty, 10, 120));
        Assert.Equal(0, _finder.Find(Beat(120, 4), double.NaN, 120));
    }
}
