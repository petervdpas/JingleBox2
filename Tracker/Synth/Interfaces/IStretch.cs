namespace JingleBox2.Tracker.Synth.Interfaces;

/// <summary>Reads a recording faster or slower than it was made without changing its pitch.</summary>
/// <remarks>
/// It is read at its own pitch in short stretches, and between two of them a little is played again
/// or passed over, at a place where the sound goes on the way it was going. Where it is asked for the
/// speed the recording has, nothing is spliced and what comes out is the recording.
///
/// Whatever is struck in it, <see cref="SampleData.Attacks"/>, is heard once and on time: nothing is
/// passed over or played again across an attack, and at each one it is read from exactly there.
///
/// Used from the audio thread: it allocates nothing after it is made.
/// </remarks>
public interface IStretch
{
    /// <summary>The next frame.</summary>
    /// <param name="wanted">Where in the recording it ought to be, in frames.</param>
    /// <param name="pace">How many frames of the recording ought to go by in one frame of the mix.</param>
    /// <returns>Its left and right side.</returns>
    (float Left, float Right) Next(double wanted, double pace);
}
