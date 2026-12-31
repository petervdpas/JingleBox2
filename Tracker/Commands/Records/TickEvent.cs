using JingleBox2.Tracker.Records;

namespace JingleBox2.Tracker.Commands.Records;

/// <summary>One event and the tick of its line it happens on.</summary>
/// <param name="Tick">Counting from nought, which is the moment the line begins.</param>
/// <param name="Event">What happens.</param>
/// <param name="Late">How much later than that tick, in ticks, which is what the delay column adds.</param>
public readonly record struct TickEvent(int Tick, TrackerEvent Event, double Late = 0)
{
    /// <summary>The moment it happens, in ticks from the start of the line.</summary>
    public double Moment => Tick + Late;
}
