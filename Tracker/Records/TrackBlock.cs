namespace JingleBox2.Tracker.Records;

/// <summary>A stretch of one track of a pattern that is handled as one block on the sequencer.</summary>
/// <param name="Track">The track, counted from nought.</param>
/// <param name="Line">The line it starts on.</param>
/// <param name="Length">How many lines it is, at least one.</param>
public readonly record struct TrackBlock(int Track, int Line, int Length)
{
    /// <summary>The first line after it.</summary>
    public int End => Line + Length;
}
