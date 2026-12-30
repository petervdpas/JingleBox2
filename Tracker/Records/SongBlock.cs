namespace JingleBox2.Tracker.Records;

/// <summary>A block as it stands in the song, in lines counted from the top of the order.</summary>
/// <param name="Track">The track, counted from nought.</param>
/// <param name="Start">The line it starts on.</param>
/// <param name="Length">How many lines it is, at least one.</param>
public readonly record struct SongBlock(int Track, int Start, int Length)
{
    /// <summary>The first line after it.</summary>
    public int End => Start + Length;
}
