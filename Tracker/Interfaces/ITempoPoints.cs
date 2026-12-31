using System.Collections.Generic;
using JingleBox2.Tracker.Records;

namespace JingleBox2.Tracker.Interfaces;

/// <summary>
/// The song's tempo lane read and written as points in beats a minute, on lines counted along the
/// whole song.
/// </summary>
/// <remarks>
/// The lane is the same one the mixer draws and a typed <c>T</c> writes into; this is only it said
/// in the words a tempo is said in. A song without points plays at its own tempo throughout.
/// </remarks>
public interface ITempoPoints
{
    /// <summary>Every point, first to last, and none for a song that has no tempo lane.</summary>
    /// <param name="song">The song.</param>
    IReadOnlyList<TempoPoint> Of(Song song);

    /// <summary>The tempo at a line, between two points as well.</summary>
    /// <param name="song">The song.</param>
    /// <param name="line">The line, counted along the song.</param>
    double At(Song song, int line);

    /// <summary>
    /// Puts a point where there was none, at the tempo that line already has, so nothing is heard
    /// to change until it is moved.
    /// </summary>
    /// <param name="song">The song.</param>
    /// <param name="line">The line, counted along the song.</param>
    /// <returns>Whether one was put there.</returns>
    bool Add(Song song, int line);

    /// <summary>Moves a point to another line and another tempo.</summary>
    /// <remarks>
    /// A line that already has a point keeps it, and the one being moved stays on its own line and
    /// only takes the tempo.
    /// </remarks>
    /// <param name="song">The song.</param>
    /// <param name="from">The line it is on.</param>
    /// <param name="to">The line it goes to, held inside the song.</param>
    /// <param name="bpm">Its tempo, held to what a song allows.</param>
    /// <returns>The line it is on now, or -1 where there was no point.</returns>
    int Move(Song song, int from, int to, double bpm);

    /// <summary>Takes a point out, and the lane with the last one.</summary>
    /// <param name="song">The song.</param>
    /// <param name="line">The line it is on.</param>
    /// <returns>Whether there was one.</returns>
    bool Remove(Song song, int line);
}
