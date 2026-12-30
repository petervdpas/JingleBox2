namespace JingleBox2.ViewModels.Records;

/// <summary>One slot of the order as the sequencer draws it.</summary>
/// <param name="Slot">Its place in the order, counted from nought.</param>
/// <param name="Pattern">The name of the pattern it plays.</param>
/// <param name="Start">The line it starts on, counted from the top of the song.</param>
/// <param name="Lines">How long its pattern is.</param>
/// <param name="Loops">Whether it is in the loop range.</param>
/// <param name="Repeat">How often it repeats, said shortly, or empty.</param>
public sealed record LaneSlot(int Slot, string Pattern, int Start, int Lines, bool Loops, string Repeat)
{
    /// <summary>The first line after it.</summary>
    public int End => Start + Lines;
}
