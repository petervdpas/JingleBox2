using System.Diagnostics;
using System.Globalization;
using JingleBox2.Audio.Interfaces;

namespace JingleBox2.Audio;

/// <inheritdoc/>
public sealed class PullTiming : IPullTiming
{
    /// <summary>How long a stretch is, in seconds, the same as the mixing's own line.</summary>
    private const double Stretch = 5;

    /// <summary>How many blocks apart two asks may be before the second is late.</summary>
    private const double Allowed = 1.5;

    /// <summary>When the stretch began, or nought before the first block.</summary>
    private long _from;

    /// <summary>When the last ask arrived.</summary>
    private long _last;

    /// <summary>How many blocks the stretch has had.</summary>
    private int _blocks;

    /// <summary>The longest wait between two asks, in milliseconds.</summary>
    private double _wait;

    /// <summary>The longest fill, in milliseconds.</summary>
    private double _fill;

    /// <inheritdoc/>
    public int Late { get; private set; }

    /// <inheritdoc/>
    public void Fresh()
    {
        _from = _last = 0;
        Again();
    }

    /// <summary>Begins the counting again.</summary>
    private void Again()
    {
        _blocks = Late = 0;
        _wait = _fill = 0;
    }

    /// <inheritdoc/>
    public string? Took(int frames, long began, long ended, int rate)
    {
        if (frames <= 0 || rate <= 0) return null;

        if (_from == 0) _from = began;

        double block = frames * 1000.0 / rate;
        double wait = _last == 0 ? block : Milliseconds(_last, began);
        double fill = Milliseconds(began, ended);

        _last = began;
        _blocks++;

        if (wait > _wait) _wait = wait;
        if (fill > _fill) _fill = fill;
        if (wait > block * Allowed) Late++;

        if (Milliseconds(_from, began) < Stretch * 1000) return null;

        string said = Said(frames, block);

        _from = began;
        Again();

        return said;
    }

    /// <summary>The stretch in words.</summary>
    /// <param name="frames">How many frames a block is.</param>
    /// <param name="block">How long that is, in milliseconds.</param>
    private string Said(int frames, double block) => string.Create(CultureInfo.InvariantCulture,
        $"server: {_blocks} blocks of {frames} frames ({block:0.0} ms each) taken, {Late} late; longest wait {_wait:0.0} ms, longest fill {_fill:0.0} ms");

    /// <summary>The time between two readings of the clock.</summary>
    private static double Milliseconds(long from, long to) => (to - from) * 1000.0 / Stopwatch.Frequency;
}
