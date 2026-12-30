using System;

namespace JingleBox2.Audio.Interfaces;

/// <summary>
/// What has arrived from the capture and has not been heard yet.
/// </summary>
/// <remarks>
/// Two threads meet here at two paces: the capture hands over a tenth of a second at a time and
/// the output takes a fiftieth. **The output never waits for the capture.** Everything this
/// application plays leaves in the block that is being filled, so a wait here is not a late input,
/// it is the pads and the song stopping with it.
///
/// A block is given whole or not at all. Where there is not enough for one, all of it is silence
/// and what there is stays for the next, so running short once leaves the queue that much fuller
/// and it does not run short at the same place again.
/// </remarks>
public interface IMonitorQueue
{
    /// <summary>How many samples are waiting.</summary>
    int Held { get; }

    /// <summary>Empties it.</summary>
    /// <param name="most">How many samples may be waiting before more is refused.</param>
    void Fresh(int most);

    /// <summary>Adds what has arrived.</summary>
    /// <param name="from">The samples.</param>
    /// <param name="samples">How many of them are real.</param>
    /// <returns>False where too much is waiting already, which leaves it as it was.</returns>
    bool Put(float[] from, int samples);

    /// <summary>Fills a block with what is waiting, or with silence, and returns at once.</summary>
    /// <param name="into">The block.</param>
    /// <returns>Whether it was filled with what arrived.</returns>
    bool Take(Span<float> into);
}
