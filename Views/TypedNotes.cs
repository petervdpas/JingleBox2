using System.Collections.Generic;
using System.Linq;
using Avalonia.Input;
using JingleBox2.Midi;
using JingleBox2.Music;
using JingleBox2.Music.Interfaces;
using JingleBox2.Tracker.Records;
using JingleBox2.ViewModels;
using JingleBox2.Views.Interfaces;

namespace JingleBox2.Views;

/// <inheritdoc/>
/// <param name="map">Which note each key is, or nothing for the ordinary two rows.</param>
public sealed class TypedNotes(IKeyboardNoteMap? map = null) : ITypedNotes
{
    /// <summary>Which note each key is.</summary>
    private readonly IKeyboardNoteMap _map = map ?? new KeyboardNoteMap();

    /// <summary>The keys that are down and the note each of them started.</summary>
    private readonly Dictionary<Key, Note> _down = new();

    /// <inheritdoc/>
    public bool Press(Key key, TrackerViewModel tracker, bool repeats)
    {
        string name = key.ToString();

        if (!_map.IsNoteKey(name)) return false;
        if (!repeats && _down.ContainsKey(key)) return true;
        if (_map.NoteFor(name, tracker.Octave) is not { } note) return true;

        _down[key] = note;
        tracker.EnterNote(note);

        return true;
    }

    /// <inheritdoc/>
    public bool Let(Key key, TrackerViewModel tracker)
    {
        if (!_down.Remove(key, out var note)) return false;

        tracker.Plays.Let(MidiRouter.TheHand, note);

        return true;
    }

    /// <inheritdoc/>
    public void LetAll(TrackerViewModel tracker)
    {
        foreach (var key in _down.Keys.ToArray()) Let(key, tracker);
    }
}
