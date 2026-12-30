using System;
using JingleBox2.Tracker.Records;

namespace JingleBox2.Tracker.Interfaces;

/// <summary>
/// Which instrument of the song each audio block plays.
/// </summary>
/// <remarks>
/// A recording on an audio track is an instrument of the song like any other: it has a row, a
/// number and a name, and a note on another track can play it. A block names it by the instrument's
/// id rather than by its number, since the numbers move when an instrument is taken out.
///
/// The block keeps the file beside the id, and **the instrument is the one that decides**: put
/// another recording in it and every block that plays it plays that one. The file is what sounds,
/// and what is left to go by where the id names nothing.
///
/// Only the recording is shared. Level, pitch, fades and tempo are each block's own, and what is
/// set on the instrument is heard on the notes that play it.
/// </remarks>
public interface IBlockInstruments
{
    /// <summary>Gives every audio block an instrument, and its file from that instrument.</summary>
    /// <remarks>
    /// A block whose instrument is not there takes the one that plays the same recording, and one is
    /// added at the end of the song where there is none, so a recording is one instrument however
    /// many blocks play it. A song in which everything agrees is left untouched.
    /// </remarks>
    /// <param name="song">The song, changed where it stands.</param>
    /// <param name="named">What to call the instrument for a recording, or nothing for the file's own name.</param>
    /// <returns>Whether anything was changed.</returns>
    bool Agree(Song song, Func<string, string?>? named = null);

    /// <summary>The number of the instrument a block plays, or <see cref="TrackerCell.NoInstrument"/>.</summary>
    /// <param name="song">The song.</param>
    /// <param name="clip">What the block plays.</param>
    int Of(Song song, AudioClip? clip);

    /// <summary>Which track an instrument is on, or -1 for one on no track.</summary>
    /// <remarks>The track it is put on, and otherwise the first audio track with a block that plays it.</remarks>
    /// <param name="song">The song.</param>
    /// <param name="instrument">The instrument's number.</param>
    int TrackOf(Song song, int instrument);

    /// <summary>The block that says what an audio track plays at a line, or nothing where it holds none.</summary>
    /// <remarks>
    /// The one the line is in or the last one before it, then the next one in that pattern, then the
    /// first anywhere in the song.
    /// </remarks>
    /// <param name="song">The song.</param>
    /// <param name="pattern">The pattern the line is in.</param>
    /// <param name="track">The track.</param>
    /// <param name="line">The line.</param>
    TrackBlock? At(Song song, Pattern? pattern, int track, int line);
}
