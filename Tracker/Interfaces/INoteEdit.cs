using System.Collections.Generic;
using JingleBox2.Tracker.Records;

namespace JingleBox2.Tracker.Interfaces;

/// <summary>
/// What a command on picked notes comes to, before anything is written.
/// </summary>
/// <remarks>
/// Every answer is what <see cref="IPianoRoll.Change"/> takes, and leaves out the notes it would
/// leave as they are, so a command that comes to nothing is an empty list and no step of undo.
/// </remarks>
public interface INoteEdit
{
    /// <summary>Each note's start on the nearest step, its length kept.</summary>
    /// <param name="notes">The notes.</param>
    /// <param name="grid">How many lines a step is.</param>
    /// <param name="lines">How long the pattern is.</param>
    IReadOnlyList<RollChange> Quantized(IReadOnlyList<RollNote> notes, int grid, int lines);

    /// <summary>Each note held longer or shorter, never less than one line nor past the end.</summary>
    /// <param name="notes">The notes.</param>
    /// <param name="by">How many lines longer, negative for shorter.</param>
    /// <param name="lines">How long the pattern is.</param>
    IReadOnlyList<RollChange> Longer(IReadOnlyList<RollNote> notes, int by, int lines);

    /// <summary>
    /// Each note held until the next of them starts, so nothing is silent between them.
    /// </summary>
    /// <remarks>Notes that start together end together. The last ones keep their length.</remarks>
    /// <param name="notes">The notes.</param>
    IReadOnlyList<RollChange> Legato(IReadOnlyList<RollNote> notes);

    /// <summary>Every note that is sounding on a line cut in two there.</summary>
    /// <remarks>The second half plays the same key as loud, without the first half's command unless that is one it does all the time it is held.</remarks>
    /// <param name="notes">The notes.</param>
    /// <param name="line">The line the second half starts on.</param>
    IReadOnlyList<RollChange> Split(IReadOnlyList<RollNote> notes, int line);

    /// <summary>The notes on each key made into one, from the first start to the last end.</summary>
    /// <param name="notes">The notes.</param>
    IReadOnlyList<RollChange> Joined(IReadOnlyList<RollNote> notes);

    /// <summary>Each note louder or softer by the same amount, so what stood out still does.</summary>
    /// <param name="notes">The notes.</param>
    /// <param name="by">How much louder in the volume column's steps, negative for softer.</param>
    IReadOnlyList<RollChange> Louder(IReadOnlyList<RollNote> notes, int by);
}
