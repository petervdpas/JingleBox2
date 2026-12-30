using System;

namespace JingleBox2.Tracker.Interfaces;

/// <summary>Finds how fast the music in a recording goes, from the beats in it.</summary>
/// <remarks>
/// A rhythm fits more than one tempo: what repeats a hundred times a minute also repeats fifty
/// times. Of the ones it really has, the answer is the nearest to a tempo that is asked for, since
/// that is the one that has to be stretched the least.
///
/// A short loop is nearly always a whole number of bars, so where the beats come within a hair of
/// that, its length says the tempo more exactly than the beats do.
/// </remarks>
public interface ITempoFinder
{
    /// <summary>The tempo, in beats a minute, or nought where there is no steady beat in it.</summary>
    /// <param name="peaks">How loud it is, evenly spread over the recording.</param>
    /// <param name="seconds">How long it is.</param>
    /// <param name="near">The tempo it is going to be played at.</param>
    double Find(ReadOnlySpan<float> peaks, double seconds, double near);
}
