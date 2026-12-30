using System.Collections.Generic;
using JingleBox2.Tracker.Records;

namespace JingleBox2.ViewModels.Records;

/// <summary>One block as the sequencer draws it.</summary>
/// <param name="Block">Where it stands in the song.</param>
/// <param name="Notes">The notes that start in it, by line of the block.</param>
/// <param name="Audio">What it plays, for one on an audio track.</param>
public sealed record LaneBlock(SongBlock Block, IReadOnlyList<RollNote> Notes, LaneAudio? Audio = null);
