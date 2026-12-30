namespace JingleBox2.Tracker.Records;

/// <summary>What happens to one note of a roll.</summary>
/// <param name="Was">The note as it is, or nothing for a new one.</param>
/// <param name="To">The note as it should become, or nothing for one taken out.</param>
public readonly record struct RollChange(RollNote? Was, RollNote? To);
