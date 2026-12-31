using System.Collections.Generic;
using JingleBox2.Tracker.Records;

namespace JingleBox2.Tracker.Interfaces;

/// <summary>
/// What a drag across a piano roll comes to, in lines.
/// </summary>
/// <remarks>
/// Only the half that runs along the pattern. Which key a note is on is the row the pointer is
/// over and needs no working out.
///
/// Positions are lines with a fraction, counted from the top of the pattern. Everything handed
/// back lies inside the pattern and is at least one line long.
/// </remarks>
public interface IRollDrag
{
    /// <summary>A new note, pulled out from where the press landed.</summary>
    /// <remarks>
    /// It starts at the step of the grid the press was in, and reaches the end of the step the
    /// pointer is in. Dragging leftwards leaves it one step long rather than turning it round.
    /// </remarks>
    /// <param name="from">Where the press landed.</param>
    /// <param name="to">Where the pointer is.</param>
    /// <param name="grid">How many lines a step is.</param>
    /// <param name="lines">How long the pattern is.</param>
    (int Line, int Length) Drawn(double from, double to, int grid, int lines);

    /// <summary>A new note put down with a click, as long as the last one was.</summary>
    /// <param name="at">Where the click landed.</param>
    /// <param name="length">How long to make it.</param>
    /// <param name="grid">How many lines a step is.</param>
    /// <param name="lines">How long the pattern is.</param>
    (int Line, int Length) Clicked(double at, int length, int grid, int lines);

    /// <summary>A note carried along the pattern by whole steps.</summary>
    /// <remarks>
    /// By steps rather than onto them, so a note that lies between two steps keeps the timing it
    /// was played with. A note that nothing ends keeps reaching to the last line.
    /// </remarks>
    /// <param name="line">Where it started.</param>
    /// <param name="length">How long it is.</param>
    /// <param name="open">Whether nothing in the pattern ends it.</param>
    /// <param name="by">How far the pointer has gone.</param>
    /// <param name="grid">How many lines a step is.</param>
    /// <param name="lines">How long the pattern is.</param>
    (int Line, int Length) Moved(int line, int length, bool open, double by, int grid, int lines);

    /// <summary>A note whose end was taken hold of, its end pulled onto the grid.</summary>
    /// <param name="line">Where it starts.</param>
    /// <param name="length">How long it was.</param>
    /// <param name="by">How far the pointer has gone.</param>
    /// <param name="grid">How many lines a step is.</param>
    /// <param name="lines">How long the pattern is.</param>
    (int Line, int Length) Stretched(int line, int length, double by, int grid, int lines);

    /// <summary>A note whose start was taken hold of, its start pulled onto the grid and its end left.</summary>
    /// <param name="line">Where it started.</param>
    /// <param name="length">How long it was.</param>
    /// <param name="by">How far the pointer has gone.</param>
    /// <param name="grid">How many lines a step is.</param>
    (int Line, int Length) Trimmed(int line, int length, double by, int grid);

    /// <summary>
    /// Several notes carried together, stopped where the first of them would leave the roll.
    /// </summary>
    /// <remarks>
    /// Together, so a chord pushed against the edge keeps its shape. A note that nothing ends keeps
    /// reaching to the last line.
    /// </remarks>
    /// <param name="notes">The notes.</param>
    /// <param name="by">How many lines along, negative for earlier.</param>
    /// <param name="keys">How many keys up, negative for down.</param>
    /// <param name="lines">How long the pattern is.</param>
    /// <returns>The notes where they end up, in the order they were given.</returns>
    IReadOnlyList<RollNote> Shifted(IReadOnlyList<RollNote> notes, int by, int keys, int lines);

    /// <summary>Several notes carried together off the grid, to the 256th of a line.</summary>
    /// <param name="notes">The notes.</param>
    /// <param name="by">How many lines along with their fraction, negative for earlier.</param>
    /// <param name="keys">How many keys up, negative for down.</param>
    /// <param name="lines">How long the pattern is.</param>
    /// <returns>The notes where they end up, in the order they were given.</returns>
    IReadOnlyList<RollNote> Carried(IReadOnlyList<RollNote> notes, double by, int keys, int lines);

    /// <summary>A note held longer or shorter off the grid, never ending on the line it starts on.</summary>
    /// <param name="note">The note.</param>
    /// <param name="by">How far its end goes, in lines.</param>
    /// <param name="lines">How long the pattern is.</param>
    RollNote Ended(RollNote note, double by, int lines);

    /// <summary>A note that starts earlier or later off the grid, its end staying where it is.</summary>
    /// <param name="note">The note.</param>
    /// <param name="by">How far its start goes, in lines.</param>
    /// <param name="lines">How long the pattern is.</param>
    RollNote Started(RollNote note, double by, int lines);
}
