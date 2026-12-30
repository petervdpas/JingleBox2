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
public readonly record struct RollNote(
    int Line, int Length, int Column, TrackerCell Cell, int Instrument, int Volume, bool Open)
{
    /// <summary>The key it plays.</summary>
    public Note Note => Cell.Note;

    /// <summary>The first line it is no longer held on.</summary>
    public int End => Line + Length;

    /// <summary>Whether any line of it falls inside that stretch.</summary>
    /// <param name="line">Where the stretch starts.</param>
    /// <param name="length">How many lines it is.</param>
    public bool Overlaps(int line, int length) => Line < line + length && line < End;

    /// <summary>Whether that is the same note, whatever its length and loudness are now.</summary>
    /// <param name="other">The note to compare with.</param>
    public bool SamePlace(RollNote other) =>
        Line == other.Line && Column == other.Column && Note == other.Note;
}
