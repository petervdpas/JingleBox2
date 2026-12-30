using JingleBox2.Tracker.Records;

namespace JingleBox2.Tracker.Interfaces;

/// <summary>
/// Plays the audio blocks of a song as it goes by, a line at a time.
/// </summary>
/// <remarks>
/// Asked on every line rather than only where a block starts, which is what makes a song started
/// in the middle of a recording play the middle of it: a block that ought to be sounding and is
/// not is started from where it would have been. A block that goes on is left alone, so it is one
/// unbroken sound over the end of a pattern and under a change of tempo.
///
/// Asked by the clock thread and by nothing else, and it never waits on a disc: a recording that
/// is not in memory yet is heard from the line after it is.
/// </remarks>
public interface IAudioTracks
{
    /// <summary>The song reached a line.</summary>
    /// <param name="song">The song.</param>
    /// <param name="at">Which line.</param>
    /// <param name="secondsPerLine">How long a line lasts.</param>
    /// <param name="wholeSong">Whether the order is played, and not one pattern round and round.</param>
    void Line(Song song, TrackerPosition at, double secondsPerLine, bool wholeSong);

    /// <summary>Forgets what was sounding, for a pass that begins.</summary>
    void Forget();
}
