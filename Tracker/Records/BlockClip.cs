using System.Collections.Generic;

namespace JingleBox2.Tracker.Records;

/// <summary>What is written in a block, lifted out of the song to be put somewhere.</summary>
/// <param name="Block">Where it came from.</param>
/// <param name="Columns">Its cells, by note column and then by line.</param>
/// <param name="Instrument">What its track played, or <see cref="TrackerCell.NoInstrument"/>.</param>
/// <param name="Audio">What it plays, for a block off an audio track, which has no cells.</param>
public sealed record BlockClip(SongBlock Block, IReadOnlyList<TrackerCell[]> Columns, int Instrument, AudioClip? Audio = null);
