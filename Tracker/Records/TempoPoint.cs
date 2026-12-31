namespace JingleBox2.Tracker.Records;

/// <summary>One point of the song's tempo.</summary>
/// <param name="Line">Which line it is on.</param>
/// <param name="Bpm">The tempo there, in beats a minute.</param>
public readonly record struct TempoPoint(int Line, double Bpm);
