using System;

namespace JingleBox2.Audio.Records;

/// <summary>A recording as it is drawn: how loud it is, stretch by stretch.</summary>
/// <remarks>
/// Kept fine and coarse, so a long recording drawn small does not walk every peak it has for each
/// pixel.
/// </remarks>
public sealed class WavePicture
{
    /// <summary>How many fine peaks a coarse one covers.</summary>
    private const int Together = 32;

    /// <summary>The peaks.</summary>
    private readonly float[] _fine;

    /// <summary>The loudest of each run of them.</summary>
    private readonly float[] _coarse;

    /// <summary>A picture of a recording.</summary>
    /// <param name="peaks">Its peaks, evenly spread over it.</param>
    /// <param name="seconds">How long it is.</param>
    public WavePicture(float[] peaks, double seconds)
    {
        _fine = peaks;
        Seconds = seconds;
        _coarse = new float[(peaks.Length + Together - 1) / Together];

        for (int at = 0; at < peaks.Length; at++) _coarse[at / Together] = Math.Max(_coarse[at / Together], Math.Abs(peaks[at]));
    }

    /// <summary>How long the recording is.</summary>
    public double Seconds { get; }

    /// <summary>The peaks themselves, evenly spread over the recording.</summary>
    public ReadOnlySpan<float> Peaks => _fine;

    /// <summary>The loudest it gets between two moments, nought outside it.</summary>
    /// <param name="from">The first moment, in seconds.</param>
    /// <param name="to">The moment after the last.</param>
    public float Loudest(double from, double to)
    {
        if (_fine.Length == 0 || Seconds <= 0 || to <= 0 || from >= Seconds) return 0;

        double each = _fine.Length / Seconds;
        int first = (int)Math.Clamp(from * each, 0, _fine.Length - 1);
        int last = (int)Math.Clamp(Math.Ceiling(to * each), first + 1, _fine.Length);
        float most = 0;

        if (last - first > 2 * Together)
            for (int at = first / Together; at <= (last - 1) / Together; at++) most = Math.Max(most, _coarse[at]);
        else
            for (int at = first; at < last; at++) most = Math.Max(most, Math.Abs(_fine[at]));

        return most;
    }
}
