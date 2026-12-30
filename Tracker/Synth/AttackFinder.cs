using System;
using System.Collections.Generic;
using JingleBox2.Tracker.Synth.Interfaces;

namespace JingleBox2.Tracker.Synth;

/// <inheritdoc/>
public sealed class AttackFinder : IAttackFinder
{
    /// <summary>How finely it is looked at, in seconds.</summary>
    private const double Moment = 0.001;

    /// <summary>How many moments before one it has to stand out from.</summary>
    /// <remarks>Longer than half a turn of the lowest bass, which is loud twice in every turn.</remarks>
    private const int Before = 25;

    /// <summary>How many times as much energy a moment has to have as any of those.</summary>
    private const double Sudden = 4;

    /// <summary>The fewest moments between two attacks.</summary>
    private const int Apart = 40;

    /// <summary>Quieter than this nothing is struck, in energy.</summary>
    private const double Quiet = 1e-5;

    /// <inheritdoc/>
    public long[] Find(SampleData sample)
    {
        var found = new List<long>();
        int moment = Math.Max(1, (int)(Moment * sample.SampleRate));
        var all = new double[Before];
        var top = new double[Before];
        int since = Apart;
        float last = 0;

        for (long at = 0, count = 0; at < sample.FrameCount; at += moment, count++, since++)
        {
            double loud = 0, bright = 0;
            long end = Math.Min(at + moment, sample.FrameCount);

            for (long frame = at; frame < end; frame++)
            {
                float now = 0.5f * (sample.At(frame, 0) + sample.At(frame, 1));

                loud += now * now;
                bright += (now - last) * (now - last);
                last = now;
            }

            loud /= moment;
            bright /= moment;

            if (since >= Apart && (StandsOut(loud, all) || StandsOut(bright, top)))
            {
                found.Add(Math.Max(0, at - moment));
                since = 0;
            }

            all[count % Before] = loud;
            top[count % Before] = bright;
        }

        return found.ToArray();
    }

    /// <summary>Whether a moment is suddenly louder than every one just before it.</summary>
    private static bool StandsOut(double now, double[] before)
    {
        if (now < Quiet) return false;

        foreach (double one in before)
            if (now < Sudden * one) return false;

        return true;
    }
}
