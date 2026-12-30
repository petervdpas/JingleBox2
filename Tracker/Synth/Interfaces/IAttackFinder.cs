namespace JingleBox2.Tracker.Synth.Interfaces;

/// <summary>Finds where in a recording something is struck.</summary>
/// <remarks>
/// An attack is a moment at which it is suddenly several times as loud as just before it, over all
/// of the sound or over the top of it, so a hat over the tail of a kick is one. A steady tone has
/// none, however low it is.
/// </remarks>
public interface IAttackFinder
{
    /// <summary>The frames at which they begin, in order.</summary>
    /// <param name="sample">The recording.</param>
    long[] Find(SampleData sample);
}
