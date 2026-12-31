using CommunityToolkit.Mvvm.ComponentModel;
using JingleBox2.Midi;
using JingleBox2.Midi.Enums;
using JingleBox2.Tracker;
using JingleBox2.UI;
using System;
using System.Collections.Generic;
using System.Globalization;
using JingleBox2.ViewModels.Records;
using JingleBox2.UI.Interfaces;

namespace JingleBox2.ViewModels;

/// <summary>
/// One channel strip on the mixer. Writes straight into the song's <see cref="TrackMix"/>,
/// and reports back so what is already sounding follows the fader.
/// </summary>
public sealed class TrackStripViewModel : ObservableObject, Interfaces.IStripSwitches
{
    /// <summary>The fader scale, so a reading in decibels can be checked without a window.</summary>
    private readonly IGainScale _gain = new GainScale();

    /// <summary>
    /// The song's own settings for this track, written into rather than copied out of.
    /// </summary>
    /// <remarks>
    /// A strip that held its own numbers would leave the mixer and the mix disagreeing until
    /// something saved, and the mix is read on the audio thread while the fader is moving.
    /// </remarks>
    private readonly TrackMix _strip;

    /// <summary>
    /// Told after anything on the strip moves, so the song knows it has something to save and
    /// whatever is already sounding follows the fader.
    /// </summary>
    private readonly Action _changed;

    /// <summary>
    /// Told after the song moves one of these itself, playing a lane back.
    /// </summary>
    /// <remarks>
    /// The sound and the picture want the same treatment either way; the undo step and the mark
    /// saying there is something unsaved are what only a hand earns. Left out, a lane is
    /// indistinguishable from a hand, which is what this application did until it was noticed
    /// that playing a song marked it as changed.
    /// </remarks>
    private readonly Action _played;

    /// <summary>
    /// True while the write running is the song playing its own automation back.
    /// </summary>
    /// <remarks>
    /// A depth flag rather than a second set of setters, so a lane and a hand travel through
    /// exactly the same assignment, clamping and property change and cannot drift apart. Safe as
    /// a plain field because every write to a strip lands on the drawing thread: a hardware
    /// message and a lane both go through <see cref="Midi.Interfaces.IControlWrites"/> to get
    /// here, so two of these are never in flight at once.
    /// </remarks>
    private bool _playing;

    /// <summary>Runs one write as the song rather than as a hand.</summary>
    /// <remarks>
    /// Given the move to make rather than the value to make it with, so the caller hands over
    /// the very same assignment a hand would have caused and there is no second spelling of
    /// which value goes where.
    /// </remarks>
    /// <param name="move">The write, exactly as a hand would have made it.</param>
    public void Played(Action move)
    {
        if (move is null) return;

        _playing = true;

        try
        {
            move();
        }
        finally
        {
            _playing = false;
        }
    }

    /// <summary>
    /// Told before a hand moves anything on the strip, while the song still holds what it was, so
    /// the change can be taken back.
    /// </summary>
    private readonly Action? _changing;

    /// <summary>Says a hand is about to move the strip. The song moving it is not a change to take back.</summary>
    private void Moving()
    {
        if (!_playing) _changing?.Invoke();
    }

    /// <summary>Says the strip moved, to whichever of the two is right for this write.</summary>
    private void Moved()
    {
        if (_playing) _played();
        else _changed();
    }

    /// <summary>
    /// Builds a strip over one track's settings, or over the master when the track is -1.
    /// </summary>
    /// <remarks>
    /// Nothing keys the master and nothing is keyed off it, so it is given no ducking sources at
    /// all: everything has already been summed by the time the master is reached.
    /// </remarks>
    /// <param name="track">Which track this is, or -1 for the master.</param>
    /// <param name="strip">The settings themselves, held by the song.</param>
    /// <param name="instrumentName">What plays through it, for the badge.</param>
    /// <param name="trackCount">How many tracks there are, for the ducking sources.</param>
    /// <param name="changed">Told after a hand moves anything on the strip.</param>
    /// <param name="played">
    /// Told after the song moves something itself. Left out, a lane is treated as a hand, which
    /// is what every caller with no automation behind it wants.
    /// </param>
    /// <param name="changing">Told before a hand moves anything, while the song holds what it was.</param>
    public TrackStripViewModel(int track, TrackMix strip, string instrumentName, int trackCount,
                               Action changed, Action? played = null, Action? changing = null)
    {
        _changing = changing;
        Track = track;
        _strip = strip;
        instrument = instrumentName;
        _changed = changed;
        _played = played ?? changed;

        DuckKeys = track < 0 ? Array.Empty<DuckKey>() : BuildKeys(track, trackCount);

        LevelLink = MixLinks.On(MixControl.Volume, track);
        PanLink = MixLinks.On(MixControl.Pan, track);
        MuteLink = MixLinks.On(MixControl.Mute, track);
        SoloLink = MixLinks.On(MixControl.Solo, track);
        DuckLink = MixLinks.On(MixControl.Duck, track);
        ReleaseLink = MixLinks.On(MixControl.Release, track);
    }

    /// <summary>
    /// What this strip's side chain can listen to: any other track, or nothing. A strip is
    /// not offered itself, since a track keying itself is a gate rather than a duck.
    /// </summary>
    public IReadOnlyList<DuckKey> DuckKeys { get; }

    /// <summary>
    /// Every other track, and None at the top. The strip's own track is left out, since a track
    /// keying itself is a gate rather than a duck.
    /// </summary>
    private static IReadOnlyList<DuckKey> BuildKeys(int track, int trackCount)
    {
        var keys = new List<DuckKey> { DuckKey.None };

        for (int other = 0; other < trackCount; other++)
        {
            if (other == track) continue;

            keys.Add(new DuckKey(other, "TR-" + (other + 1).ToString("00", CultureInfo.InvariantCulture)));
        }

        return keys;
    }

    /// <summary>Which track this strip is, or -1 for the master, which is not a track.</summary>
    public int Track { get; }

    /// <summary>
    /// What each of this strip's controls offers a hardware control resting on it.
    /// </summary>
    /// <remarks>
    /// Per strip rather than one set shared by all of them, which is the whole of the fix: a
    /// shared set meant every link on the mixer said "the track I am on", so eight faders pointed
    /// at eight strips were eight links with one target, and each one replaced the last. Point at
    /// TR-02's fader and it is TR-02's fader. See <see cref="MixLinks"/> for why it was the other
    /// way round first.
    ///
    /// Made once with the strip and kept, since a strip is rebuilt whenever the song is and its
    /// track number cannot change under it. <see cref="Views.Pointable"/> copies one before
    /// offering it, so handing out the same instance twice is safe.
    /// </remarks>
    public ControlMapping LevelLink { get; }

    /// <inheritdoc cref="LevelLink"/>
    public ControlMapping PanLink { get; }

    /// <inheritdoc cref="LevelLink"/>
    public ControlMapping MuteLink { get; }

    /// <inheritdoc cref="LevelLink"/>
    public ControlMapping SoloLink { get; }

    /// <inheritdoc cref="LevelLink"/>
    public ControlMapping DuckLink { get; }

    /// <inheritdoc cref="LevelLink"/>
    public ControlMapping ReleaseLink { get; }

    /// <summary>Backing field for <see cref="IsSelected"/>.</summary>
    private bool selected;

    /// <summary>True for the strip the effect panel is about.</summary>
    public bool IsSelected
    {
        get => selected;
        set
        {
            if (selected == value) return;

            selected = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Backing field for <see cref="EffectName"/>.</summary>
    private string effect = "";

    /// <summary>The effect running on this track, or empty. Shown on the strip as a tag.</summary>
    public string EffectName
    {
        get => effect;
        set
        {
            if (effect == value) return;

            effect = value ?? "";
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasEffect));
        }
    }

    /// <summary>Whether there is a tag to draw at all.</summary>
    public bool HasEffect => EffectName.Length > 0;

    /// <inheritdoc/>
    /// <remarks>Every strip on the desk can be silenced, the master included.</remarks>
    public bool CanMute => true;

    /// <inheritdoc/>
    /// <remarks>Every track can, and the master cannot: soloing everything is what it does.</remarks>
    public bool CanSolo => !IsMaster;

    /// <summary>True for the strip the whole mix goes through, which is not a track.</summary>
    public bool IsMaster => Track < 0;

    /// <summary>
    /// What is written at the top of the strip: SONG, or the track in the same two-digit form the
    /// pattern header and the instrument badges use.
    /// </summary>
    /// <remarks>
    /// **The song's master says SONG because MASTER is the desk's.** This strip is the sum of the
    /// tracks and nothing else: it carries the song's effect chain, its automation and the
    /// saturation, and it travels in the file. What the pads, a take and the input being listened
    /// to are also summed onto is the desk, one further along, and it is the strip on the right.
    /// One word for both is what left a master reading nought while a browser was audibly playing.
    /// </remarks>
    public string Label => IsMaster
        ? "SONG"
        : "TR-" + (Track + 1).ToString("00", CultureInfo.InvariantCulture);

    /// <summary>Backing field for <see cref="InstrumentName"/>.</summary>
    private string instrument;

    /// <summary>Settable, so renaming an instrument does not mean rebuilding the whole mixer.</summary>
    public string InstrumentName
    {
        get => instrument;
        set
        {
            if (instrument == value) return;

            instrument = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(InstrumentTip));
        }
    }

    /// <summary>
    /// What the strip's badge says when you hover it. The name lives here rather than on the
    /// strip: an instrument can be called anything, and the strips have to stay the same height
    /// as each other.
    /// </summary>
    public string InstrumentTip => string.IsNullOrWhiteSpace(instrument)
        ? Label + ": no instrument"
        : Label + ": " + instrument;

    /// <summary>
    /// The track's level as an amplitude, held inside the range the mix allows.
    /// </summary>
    /// <remarks>
    /// This is what is stored and what the engine multiplies by. The fader shows
    /// <see cref="VolumeDecibels"/>, and both are announced whenever either moves, or a knob
    /// pointed at one would leave the other reading the old value.
    /// </remarks>
    public double Volume
    {
        get => _strip.Volume;
        set => Set(v => _strip.Volume = v, _strip.Volume, value, TrackMix.MinVolume, TrackMix.MaxVolume,
            nameof(Volume), nameof(VolumeDecibels));
    }

    /// <summary>
    /// The same level as the fader reads it. The strip stores an amplitude, because that is
    /// what the engine multiplies by; a desk is marked in decibels with unity at zero.
    /// </summary>
    public double VolumeDecibels
    {
        get => _gain.ToDecibels(_strip.Volume);
        set => Volume = _gain.ToAmplitude(value);
    }

    /// <summary>Where the track sits, -1 hard left to 1 hard right, nought in the middle.</summary>
    public double Pan
    {
        get => _strip.Pan;
        set => Set(v => _strip.Pan = v, _strip.Pan, value, -1, 1, nameof(Pan));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Solo elsewhere silences it too, and does not touch this: what a strip is muted to is a
    /// setting, and what it can be heard through is the mix.
    /// </remarks>
    public bool Mute
    {
        get => _strip.Mute;
        set
        {
            if (_strip.Mute == value) return;

            Moving();
            _strip.Mute = value;
            OnPropertyChanged();
            Moved();
        }
    }

    /// <summary>Backing field for <see cref="Left"/>.</summary>
    private double left;

    /// <summary>Backing field for <see cref="Right"/>.</summary>
    private double right;

    /// <summary>
    /// What the track is sounding right now on the left, for the strip's meter.
    /// </summary>
    /// <remarks>
    /// Written from outside by whatever is polling the mixer, rather than read here: the meters
    /// are polled while anything is sounding, which is a rule about the whole mix and not about
    /// one strip. The master's reading is a peak off the last buffer and goes stale, so it says
    /// nothing once it is older than the mixer's hold; a track's is worked out from the voices
    /// that are sounding and falls on its own.
    /// </remarks>
    public double Left
    {
        get => left;
        set => SetProperty(ref left, value);
    }

    /// <summary>And the right, written the same way.</summary>
    public double Right
    {
        get => right;
        set => SetProperty(ref right, value);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The master has no solo, since soloing everything is what it is already doing.
    /// </remarks>
    public bool Solo
    {
        get => _strip.Solo;
        set
        {
            if (_strip.Solo == value) return;

            Moving();
            _strip.Solo = value;
            OnPropertyChanged();
            Moved();
        }
    }

    /// <summary>
    /// How far this track is pushed down while the key track sounds. Zero is a strip with no
    /// side chain at all, whatever the key is set to.
    /// </summary>
    public double Duck
    {
        get => _strip.Duck;
        set => Set(v => _strip.Duck = v, _strip.Duck, value, TrackMix.MinDuck, TrackMix.MaxDuck,
            nameof(Duck));
    }

    /// <summary>
    /// How long the duck takes to let go after the key track stops, in milliseconds.
    /// </summary>
    /// <remarks>
    /// The one value on the strip that had no name for a link to point at until the strip was
    /// gone over control by control; see <c>Midi/MixLinks.cs</c>.
    /// </remarks>
    public double DuckReleaseMs
    {
        get => _strip.DuckReleaseMs;
        set => Set(v => _strip.DuckReleaseMs = v, _strip.DuckReleaseMs, value,
            TrackMix.MinDuckReleaseMs, TrackMix.MaxDuckReleaseMs, nameof(DuckReleaseMs));
    }

    /// <summary>
    /// Which track this strip ducks to, as the picker's own row rather than as a number.
    /// </summary>
    /// <remarks>
    /// Read back off <see cref="DuckKeys"/> each time rather than kept, so a key naming a track
    /// that no longer exists reads as None instead of as a row nothing matches. A knob cannot
    /// be pointed at this: it names a track rather than a value, the same reason a take picker
    /// cannot be pointed at.
    /// </remarks>
    public DuckKey DuckKey
    {
        get
        {
            foreach (var key in DuckKeys)
            {
                if (key.Track == _strip.DuckFrom) return key;
            }

            return DuckKey.None;
        }
        set
        {
            int track = value?.Track ?? TrackMix.NoKey;
            if (_strip.DuckFrom == track) return;

            Moving();
            _strip.DuckFrom = track;

            OnPropertyChanged();
            Moved();
        }
    }

    /// <summary>
    /// Writes one number into the mix, held inside its range, and only when it really moved.
    /// </summary>
    /// <remarks>
    /// A value that is not a number is read as the floor rather than being written through: a
    /// NaN reaching the mix is silence at best and a stuck strip at worst, and it can arrive
    /// from an empty text box. The threshold below which nothing is announced is a tenth of a
    /// thousandth, which is finer than any of these values is drawn or heard, and it is what
    /// stops a fader dragged across its travel announcing the same number a hundred times.
    /// </remarks>
    /// <param name="assign">Puts the value into the mix, which is the only thing that knows where it goes.</param>
    /// <param name="current">Where the mix stands now, so a value arriving as itself announces nothing.</param>
    /// <param name="value">What is being asked for, before it has been bounded.</param>
    /// <param name="min">The bottom of the value's own range, and where a NaN lands.</param>
    /// <param name="max">The top of the value's own range.</param>
    /// <param name="changed">
    /// Every name that now reads differently, since one number can be two properties: a level
    /// is an amplitude and a reading in decibels.
    /// </param>
    private void Set(Action<double> assign, double current, double value, double min, double max, params string[] changed)
    {
        double clamped = double.IsNaN(value) ? min : Math.Clamp(value, min, max);
        if (Math.Abs(current - clamped) < 0.0001) return;

        Moving();
        assign(clamped);

        foreach (var name in changed)
            OnPropertyChanged(name);

        Moved();
    }
}
