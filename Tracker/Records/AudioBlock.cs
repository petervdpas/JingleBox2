namespace JingleBox2.Tracker.Records;

/// <summary>An audio block as it stands in the song, whole however many patterns it lies in.</summary>
/// <param name="Block">Where it stands.</param>
/// <param name="Clip">What it plays, from its first line.</param>
public sealed record AudioBlock(SongBlock Block, AudioClip Clip);
