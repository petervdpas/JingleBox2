using System.Collections.Generic;
using JingleBox2.Tracker.Records;

namespace JingleBox2.Tracker.Interfaces;

/// <summary>
/// A track of a pattern read as notes with a length, and written back as cells.
/// </summary>
/// <remarks>
/// **The pattern is the only thing stored.** What is drawn on a roll is worked out from the cells
/// and what a hand does to it lands in the cells, so the tracker's page and the sequencer's are
/// two pictures of one part and cannot disagree.
///
/// A note column holds one note at a time, which a roll has no notion of: there, notes simply lie
/// over each other. So where notes overlap, each goes into a column of its own, and
/// <see cref="ColumnsFor"/> says how many that takes. Widening the track to have them is the
/// caller's, since the count belongs to the song.
///
/// **An edit to one note leaves every other note as it was**, which takes some care because cells
/// lean on each other: a note is ended by the one after it, and a blank instrument or volume means
/// whatever the column had before. Both are written out where the note they leaned on goes away.
///
/// The one exception is the same key. An instrument cannot hold one key twice, so a note laid over
/// another on its own key replaces what it covers: one that starts earlier is shortened to make
/// way and one that starts inside it is taken out.
/// </remarks>
public interface IPianoRoll
{
    /// <summary>Every note of a track, by line and then by column.</summary>
    /// <param name="pattern">The pattern, or nothing for no notes.</param>
    /// <param name="track">The track, counted from nought.</param>
    IReadOnlyList<RollNote> Notes(Pattern? pattern, int track);

    /// <summary>
    /// How many note columns the track needs for a set of changes.
    /// </summary>
    /// <remarks>
    /// Asked before anything is written, so the track can be widened first. A note stays in the
    /// column it is in where that is free and otherwise takes the first free one from the left.
    /// </remarks>
    /// <param name="pattern">The pattern, which is left as it is.</param>
    /// <param name="track">The track.</param>
    /// <param name="changes">What is to happen.</param>
    /// <returns>
    /// How many columns, never fewer than the track has, or -1 when it would take more than a
    /// track can have.
    /// </returns>
    int ColumnsFor(Pattern pattern, int track, IReadOnlyList<RollChange> changes);

    /// <summary>
    /// Takes notes out, puts notes in, and moves notes, as one edit.
    /// </summary>
    /// <remarks>
    /// Everything that goes is taken out before anything is put down, so notes that move together
    /// do not get in each other's way. A moved note takes its command and whatever is written under
    /// it along, so a fade down the volume column stays on the note it fades. A note that is no
    /// longer where a change says it was is passed over.
    /// </remarks>
    /// <param name="pattern">The pattern, wide enough by <see cref="ColumnsFor"/>.</param>
    /// <param name="track">The track.</param>
    /// <param name="changes">What is to happen.</param>
    /// <returns>The notes put down, as they are now written.</returns>
    IReadOnlyList<RollNote> Change(Pattern pattern, int track, IReadOnlyList<RollChange> changes);
}
