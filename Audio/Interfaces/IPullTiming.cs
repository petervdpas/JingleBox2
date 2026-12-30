namespace JingleBox2.Audio.Interfaces;

/// <summary>
/// Whether the blocks the sound server asks for come round as steadily as they are played.
/// </summary>
/// <remarks>
/// The server plays a block and asks for the next one, so the time between two asks is the length
/// of a block. An ask that comes half a block late or more has used up what was ready, and what is
/// played instead is silence. Nothing on the mixing side can see that: the mix is ready and nobody
/// took it, so every other number in the log reads as healthy while the music is full of holes.
///
/// Both halves are kept, how far apart the asks were and how long filling one took, since they
/// are two faults: a long fill is this application being slow and a long wait is its thread not
/// being run. It answers a sentence rather than writing one, and nothing allocates until there is
/// one to say.
/// </remarks>
public interface IPullTiming
{
    /// <summary>Records one block, and answers a line to write down when the stretch is up.</summary>
    /// <remarks>A block with no frames or no rate is not a block and is ignored.</remarks>
    /// <param name="frames">How many frames were asked for.</param>
    /// <param name="began">When the ask arrived, in the clock's own ticks.</param>
    /// <param name="ended">When it had been filled.</param>
    /// <param name="rate">Frames a second.</param>
    string? Took(int frames, long began, long ended, int rate);

    /// <summary>How many blocks of the stretch came late.</summary>
    int Late { get; }

    /// <summary>Forgets the stretch and the last block, for a node that has just been made.</summary>
    void Fresh();
}
