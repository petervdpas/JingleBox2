using System.Collections.Generic;
using JingleBox2.Tracker.Records;

namespace JingleBox2.Tracker.Interfaces;

/// <summary>
/// The blocks on a sequencer's tracks: which there are, and what moving, copying, cutting and
/// stretching one does to the song.
/// </summary>
/// <remarks>
/// **The notes stay in the patterns.** A block is a stretch of one track with a start and a length,
/// and moving it moves what is written there. It is placed by the line and not by the pattern: one
/// that lies over the end of a pattern is written into both, as two blocks that meet.
///
/// **Everything written has a block.** Notes put down on the tracker's page have none of their
/// own, so they are given one by <see cref="InPattern"/>, in whole bars, whenever it is asked.
///
/// **What is done to a block is done in that one place.** The same pattern can stand in several
/// slots, and there the slot is given a copy of its own first, so a block taken out of the second
/// chorus is still in the first. Changing the notes inside a block is the other thing: that is the
/// pattern being edited, and it changes wherever the pattern plays.
///
/// Nothing outside the block changes. A note before it that was ended inside it is still ended
/// there, and one after it that leaned on it for its instrument or volume has them written out.
/// Automation is not part of a block and stays where it is.
///
/// **On an audio track a block plays a recording and holds no notes.** The same edits work on it, and
/// what is left of a recording that is cut goes on from where it was in it. A block stays with
/// its own kind of track: one of notes is never put on an audio track, nor the other way round.
/// </remarks>
public interface IBlockEdit
{
    /// <summary>The blocks on a track of a pattern, in order and never over each other.</summary>
    /// <param name="pattern">The pattern.</param>
    /// <param name="track">The track.</param>
    /// <param name="notes">The notes on it, as a roll reads them.</param>
    /// <param name="bar">How many lines a bar is.</param>
    IReadOnlyList<TrackBlock> InPattern(Pattern pattern, int track, IReadOnlyList<RollNote> notes, int bar);

    /// <summary>A copy of what is written in a block.</summary>
    /// <param name="song">The song.</param>
    /// <param name="block">The block.</param>
    BlockClip Take(Song song, SongBlock block);

    /// <summary>Takes a block out, notes and all.</summary>
    /// <param name="song">The song.</param>
    /// <param name="block">The block.</param>
    void Remove(Song song, SongBlock block);

    /// <summary>
    /// Puts a block down over whatever that track had there.
    /// </summary>
    /// <remarks>
    /// Past the end of the song the order is given empty patterns up to it. On another track it
    /// plays that track's instrument.
    /// </remarks>
    /// <param name="song">The song.</param>
    /// <param name="clip">The block, from <see cref="Take"/>.</param>
    /// <param name="track">The track.</param>
    /// <param name="start">The line of the song.</param>
    void Put(Song song, BlockClip clip, int track, int start);

    /// <summary>
    /// Moves or copies blocks together, by the same distance.
    /// </summary>
    /// <remarks>
    /// Everything is lifted before anything is put down, so they do not run each other over. They
    /// stop together at the start of the song and at the first and last track. Where a track they
    /// would go to is not their kind, they stay on their own.
    /// </remarks>
    /// <param name="song">The song.</param>
    /// <param name="blocks">The blocks.</param>
    /// <param name="lines">How many lines along.</param>
    /// <param name="tracks">How many tracks down.</param>
    /// <param name="copy">Whether the ones they came from stay.</param>
    /// <returns>Where they are now.</returns>
    IReadOnlyList<SongBlock> Move(Song song, IReadOnlyList<SongBlock> blocks, int lines, int tracks, bool copy);

    /// <summary>Marks an empty stretch as a block, giving the song more room where it needs it.</summary>
    /// <param name="song">The song.</param>
    /// <param name="block">The block.</param>
    void Make(Song song, SongBlock block);

    /// <summary>Makes a block longer or shorter. Notes past a nearer end go, and one held over it stops there.</summary>
    /// <param name="song">The song.</param>
    /// <param name="block">The block.</param>
    /// <param name="length">How long it is to be.</param>
    /// <returns>The block as it is now.</returns>
    SongBlock Resize(Song song, SongBlock block, int length);

    /// <summary>Cuts a block in two at a line of the song. What it plays does not change.</summary>
    /// <param name="song">The song.</param>
    /// <param name="block">The block.</param>
    /// <param name="line">The first line of the second half.</param>
    /// <returns>Whether that line was inside it.</returns>
    bool Split(Song song, SongBlock block, int line);

    /// <summary>Every audio block on a track, whole however many patterns it lies in.</summary>
    /// <param name="song">The song.</param>
    /// <param name="track">The track.</param>
    IReadOnlyList<AudioBlock> Audio(Song song, int track);

    /// <summary>Puts a recording down over whatever that audio track had there.</summary>
    /// <param name="song">The song.</param>
    /// <param name="block">Where. Past the end of the song the order is given empty patterns up to it.</param>
    /// <param name="clip">What it plays.</param>
    void Lay(Song song, SongBlock block, AudioClip clip);

    /// <summary>
    /// Moves where an audio block starts, the rest of it staying where it is and sounding as it did.
    /// </summary>
    /// <remarks>It goes back no further than the beginning of the recording.</remarks>
    /// <param name="song">The song.</param>
    /// <param name="block">The block.</param>
    /// <param name="start">The line of the song it is to start on.</param>
    /// <returns>The block as it is now.</returns>
    SongBlock Trim(Song song, SongBlock block, int start);

    /// <summary>Moves the notes in a block up or down. An audio block has none and stays as it is.</summary>
    /// <param name="song">The song.</param>
    /// <param name="block">The block.</param>
    /// <param name="semitones">How far up, negative for down.</param>
    void Transpose(Song song, SongBlock block, int semitones);

    /// <summary>Whether a note held to the end of a slot is ended by the first line of what follows.</summary>
    /// <param name="song">The song.</param>
    /// <param name="slot">The slot.</param>
    /// <param name="track">The track.</param>
    /// <param name="column">The note column.</param>
    bool Ends(Song song, int slot, int track, int column);

    /// <summary>
    /// Ends a note held to the end of a slot on the first line of what follows, so it stops where
    /// it was drawn to stop rather than sounding on until the next note in its column.
    /// </summary>
    /// <remarks>
    /// The first slot follows the last, which is where a looping song goes. Nothing is written into
    /// a pattern that other slots play too, since what is held into it there may be meant to go on.
    /// </remarks>
    /// <param name="song">The song.</param>
    /// <param name="slot">The slot.</param>
    /// <param name="track">The track.</param>
    /// <param name="column">The note column.</param>
    void Close(Song song, int slot, int track, int column);
}
