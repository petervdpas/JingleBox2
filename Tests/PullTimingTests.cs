using System.Diagnostics;
using JingleBox2.Audio;
using Xunit;

namespace JingleBox2.Tests;

/// <summary>Whether the log can say that the sound server came for a block too late.</summary>
public sealed class PullTimingTests
{
    /// <summary>A block of 1024 at 48000, in milliseconds.</summary>
    private const double Block = 1024 * 1000.0 / 48000;

    /// <summary>A moment, in the clock's ticks.</summary>
    private static long At(double milliseconds) => (long)((milliseconds + 1000) * Stopwatch.Frequency / 1000);

    /// <summary>Six seconds of asks, every so many of them late, and what is said about them.</summary>
    private static string? Said(int everyLate, double by, double fill)
    {
        var timing = new PullTiming();
        string? said = null;
        double late = 0;

        for (int n = 0; n < 282 && said is null; n++)
        {
            if (everyLate > 0 && n > 0 && n % everyLate == 0) late += by;

            double at = n * Block + late;
            said = timing.Took(1024, At(at), At(at + fill), 48000);
        }

        return said;
    }

    /// <summary>Asks that come round steadily are said to be steady.</summary>
    [Fact]
    public void A_steady_stretch_has_none_late()
    {
        string? said = Said(0, 0, 0.5);

        Assert.Contains("1024 frames (21.3 ms each)", said);
        Assert.Contains(" 0 late", said);
        Assert.Contains("longest fill 0.5 ms", said);
    }

    /// <summary>The ones that came late are counted and the longest wait is named.</summary>
    [Fact]
    public void Late_ones_are_counted()
    {
        string? said = Said(50, 20, 15);

        Assert.Contains(" 4 late", said);
        Assert.Contains("longest wait 41.3 ms", said);
        Assert.Contains("longest fill 15.0 ms", said);
    }

    /// <summary>A block of nothing is not one, and a node made again is not late for its first.</summary>
    [Fact]
    public void Nothing_is_not_counted_and_a_new_node_starts_again()
    {
        var timing = new PullTiming();

        Assert.Null(timing.Took(0, At(0), At(1), 48000));
        Assert.Null(timing.Took(1024, At(0), At(1), 0));

        timing.Took(1024, At(0), At(1), 48000);
        timing.Took(1024, At(400), At(401), 48000);
        Assert.Equal(1, timing.Late);

        timing.Fresh();
        Assert.Equal(0, timing.Late);
        timing.Took(1024, At(4000), At(4001), 48000);
        Assert.Equal(0, timing.Late);
    }
}
