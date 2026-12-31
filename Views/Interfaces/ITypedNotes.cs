using Avalonia.Input;
using JingleBox2.ViewModels;

namespace JingleBox2.Views.Interfaces;

/// <summary>
/// The letters of the computer keyboard played as a keyboard, on the track the cursor is in.
/// </summary>
/// <remarks>
/// What a letter plays is <see cref="Music.Interfaces.IKeyboardNoteMap"/>'s, in the octave the song
/// is on. Which note each key started is kept, since the octave can change while a key is down and
/// the note to let go of is the one that was started.
/// </remarks>
public interface ITypedNotes
{
    /// <summary>A key went down.</summary>
    /// <param name="key">The key.</param>
    /// <param name="tracker">Whose cursor and octave it plays on.</param>
    /// <param name="repeats">Whether a key held down counts again each time it repeats.</param>
    /// <returns>Whether the key belongs to the keyboard, so nothing else should answer it.</returns>
    bool Press(Key key, TrackerViewModel tracker, bool repeats);

    /// <summary>A key came up, which lets go of the note it started.</summary>
    /// <param name="key">The key.</param>
    /// <param name="tracker">Whom it was played on.</param>
    /// <returns>Whether it had started one.</returns>
    bool Let(Key key, TrackerViewModel tracker);

    /// <summary>Lets go of every note still held, for when the keys coming up will not be heard.</summary>
    /// <param name="tracker">Whom they were played on.</param>
    void LetAll(TrackerViewModel tracker);
}
