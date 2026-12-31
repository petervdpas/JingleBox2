namespace JingleBox2.Tracker.Records;

/// <summary>
/// One note of a track as a piano roll shows it: where it starts, how long it is held and which
/// key it is.
/// </summary>
/// <remarks>
/// A view of the pattern's own cells and never a second store. A pattern has no lengths in it: a
/// note is held until something else happens in its note column, so the length is the distance to
/// the next note or note off there.
/// </remarks>
/// <param name="Line">The line it starts on.</param>
/// <param name="Length">How many lines it is held for, at least one.</param>
/// <param name="Column">Which note column of the track it is written in.</param>
/// <param name="Cell">The cell as it is written, command included.</param>
/// <param name="Instrument">
/// Which instrument it plays, a blank one worked out from what the column played before it, or
/// <see cref="TrackerCell.NoInstrument"/> where the pattern does not say.
/// </param>
/// <param name="Volume">
/// How loud it is, a blank one worked out the same way, or <see cref="TrackerCell.NoVolume"/>
/// where the pattern does not say.
/// </param>
/// <param name="Open">
/// Whether nothing in the pattern ends it, so it goes on sounding past the last line until the
/// next note in its column.
/// </param>
/// <param name="EndDelay">
/// How far into the line it ends on it is still held, in 256ths of a line: the delay of whatever
/// ends it.
/// </param>
/// <param name="Lasts">
/// Whether its command is one that acts on its own line only and is written on every line the note
/// is held, so the note does it from start to end however long it is made.
/// </param>
public readonly record struct RollNote(
    int Line, int Length, int Column, TrackerCell Cell, int Instrument, int Volume, bool Open, int EndDelay = 0,
    bool Lasts = false)
{
    /// <summary>The key it plays.</summary>
    public Note Note => Cell.Note;

    /// <summary>The first line it is no longer held on.</summary>
    public int End => Line + Length;

    /// <summary>Where it really starts, in lines, its delay counted.</summary>
    public double Begins => Line + Cell.Delay / (double)TrackerCell.DelaySteps;

    /// <summary>Where it really stops, in lines, the delay of what ends it counted.</summary>
    public double Stops => End + EndDelay / (double)TrackerCell.DelaySteps;

    /// <summary>The same note starting exactly on its line and ending exactly on one.</summary>
    public RollNote OnLines => this with { Cell = Cell with { Delay = 0 }, EndDelay = 0 };

    /// <summary>Whether any line of it falls inside that stretch.</summary>
    /// <param name="line">Where the stretch starts.</param>
    /// <param name="length">How many lines it is.</param>
    public bool Overlaps(int line, int length) => Line < line + length && line < End;

    /// <summary>Whether that is the same note, whatever its length and loudness are now.</summary>
    /// <param name="other">The note to compare with.</param>
    public bool SamePlace(RollNote other) =>
        Line == other.Line && Column == other.Column && Note == other.Note;
}
