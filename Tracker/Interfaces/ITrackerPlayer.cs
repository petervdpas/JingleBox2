using System;
using System.Collections.Generic;
using JingleBox2.Audio.Plugins;
using JingleBox2.Tracker.Enums;
using JingleBox2.Audio.Plugins.Interfaces;
using JingleBox2.Tracker.Records;

namespace JingleBox2.Tracker.Interfaces;

/// <summary>
/// Plays a song: the clock, the voices, and the plugins each track is holding.
/// </summary>
/// <remarks>
/// What a line means is <see cref="ITrackerSequencer"/>'s business and is arithmetic over the
/// pattern. What it sounds like is this, and the two are kept apart so the first can be put a
/// question to without a sound card.
///
/// The clock runs on a thread of its own against a stopwatch, with each step's time worked out
/// from the start rather than added to the last one. A timer that sleeps "one step" at a time
/// gathers its own lateness, and over a sixty four line pattern that drift is audible.
///
/// Almost everything here is raised or called from a thread that is not the drawing one, and
/// nothing here marshals: a listener gets to its own thread itself. That is deliberate, since
/// the one thread that must never wait is the clock.
///
/// It also owns the plugins, one process each, and that is most of the size of it. A plugin is
/// slow to start, holds its own notes, has a release to finish, and must be put down when a song
/// is closed or it goes on running with nothing holding it.
///
/// **The thread contract, which is written down in full in <c>docs/threads.md</c>.**
///
/// The clock is a thread of its own, above normal priority, and it walks the song a line at a
/// time. The drawing thread works the transport and the mix; the MIDI thread plays notes by
/// hand. All three are here at once whenever anybody touches the keyboard during a pass.
///
/// The song is read under the lock and the reference is taken once, at the top of a pass, so a
/// song opened part way through does not tear that pass in half. A clock thread that outlives
/// its own stop is answered by the generation number rather than by the cancellation alone:
/// every pass carries the number it started on and returns the moment it stops matching, which
/// is what makes stopping and starting again in quick succession safe.
///
/// **The document it walks is edited from the drawing thread while it walks it, and that is
/// allowed.** What makes it safe is not a lock over the pattern, which would put the clock
/// behind whoever is typing: it is that a pattern's cells, its per-track column counts and the
/// running totals that place a cell are one object, swapped whole. A track widened mid-pass is
/// either wholly there or wholly not. They were three fields once, and the clock could read the
/// new running total against the old array and walk off the end of it.
/// </remarks>
public interface ITrackerPlayer : IDisposable
{
    /// <summary>Raised from the clock thread on every step. Marshal before touching UI.</summary>
    event EventHandler<TrackerPosition>? PositionChanged;

    /// <summary>Raised on every transport change, from whichever thread caused it.</summary>
    event EventHandler<TrackerTransportState>? StateChanged;

    /// <summary>Raised when a pass ends, whether it was stopped or ran off the end.</summary>
    event EventHandler? Stopped;

    /// <summary>
    /// Raised for every note that goes to a track, so a panel can show what its track plays.
    /// </summary>
    /// <remarks>
    /// From the clock thread, like the position. It carries the track and the note and nothing
    /// else: what a listener does with it is its own business, and one that needs the instrument
    /// can ask the song for it. An OFF row is a note this track played too, and the one it says
    /// is that there is not one, so a panel showing its keys puts them out on hearing it.
    ///
    /// The length is nought for a note in a pattern, which lasts until whatever the track plays
    /// next and that has not happened yet. An audition carries its real length instead, which is
    /// what lets a key light and a cursor run for exactly as long as the sound.
    /// </remarks>
    event EventHandler<(int Track, Note Note, double Seconds)>? NotePlayed;

    /// <summary>Playing, paused or stopped.</summary>
    TrackerTransportState State { get; }

    /// <summary>Whether the clock is running.</summary>
    bool IsPlaying { get; }

    /// <summary>Whether it is stopped somewhere it can be continued from.</summary>
    bool IsPaused { get; }

    /// <summary>The step last played, which is what a playhead follows.</summary>
    TrackerPosition Position { get; }

    /// <summary>
    /// The line nearest a moment, while playing: the one being played, or the next once the
    /// moment is past half of it.
    /// </summary>
    /// <remarks>
    /// For putting a note that arrived from outside where it belongs. A sequencer on another
    /// clock sends each note a hair before or after the line it means, and the line last drawn
    /// is later still, since the picture is told on another thread: read that way, a note sent
    /// just ahead of its line lands on the one before. Nearest is what a hand or a device means
    /// wherever the two clocks sit relative to each other, up to half a line either way.
    ///
    /// Asked of the clock thread's own record of when the line began, kept as one object so the
    /// line and its start can never be read from two different lines. Stopped or paused, or at a
    /// moment before the line began, the answer is the line being played.
    /// </remarks>
    /// <param name="timestamp">The moment, as <c>Stopwatch.GetTimestamp</c> gives it.</param>
    TrackerPosition NearestLine(long timestamp);

    /// <summary>
    /// The line a moment falls in and how far into it, in 256ths of a line, while playing.
    /// </summary>
    /// <remarks>
    /// For writing a note exactly when it was played, on a track that shows its delay column. The
    /// line is the one the moment is inside and not the nearest, since the delay says the rest: a
    /// note struck a hair ahead of a line is late in the line before. A moment is asked about a
    /// little after it passed, so the line before the one being played is remembered for it.
    /// Stopped or paused, the answer is the line the transport is on, with no delay.
    /// </remarks>
    /// <param name="timestamp">The moment, as <c>Stopwatch.GetTimestamp</c> gives it.</param>
    (TrackerPosition Position, int Delay) MomentAt(long timestamp);

    /// <summary>
    /// Carries the playing song on from another line at its next step, without stopping it.
    /// </summary>
    /// <remarks>
    /// What scrolling the pattern while it plays does: the music goes where the hand takes it. A
    /// line outside the song is held to the nearest one it has. Nothing happens while the song is
    /// not playing.
    /// </remarks>
    /// <param name="to">Where to carry on from.</param>
    void JumpTo(TrackerPosition to);

    /// <summary>
    /// The tempo the song is playing at: what a tempo lane last set while it plays, otherwise the
    /// song's own.
    /// </summary>
    /// <remarks>
    /// The pass's and not the song's. A tempo lane changes how fast the song plays, and the tempo
    /// saved with the song is left alone; stopping and starting again plays at the song's own
    /// until a lane says otherwise. The lines, the MIDI clock sent out and the tempo the plugins
    /// are told all follow it.
    ///
    /// On an Ableton Link session it is the session's tempo, whoever set it.
    /// </remarks>
    double PlayingBpm { get; }

    /// <summary>Plays at that tempo from the next line, held to what a song allows; nothing while stopped.</summary>
    /// <remarks>
    /// Called from the clock thread by a lane and from the drawing thread by a hand on a knob.
    ///
    /// **On an Ableton Link session it is put to the session**, and every peer follows. That is
    /// what Live does with its own tempo automation, and the alternative, a lane that moves this
    /// transport and nobody else's, cannot exist on a shared timeline: the lines are placed where
    /// the session's beats fall, so a tempo the session does not have is not a tempo anything here
    /// could play at.
    /// </remarks>
    /// <param name="bpm">Beats a minute.</param>
    void PlayAt(double bpm);

    /// <summary>
    /// Says the playing tempo moved: a lane or a knob set it, or the transport started or stopped.
    /// Raised on whichever thread moved it.
    /// </summary>
    event EventHandler? TempoMoved;

    /// <summary>Whether it is walking the order list or staying on one pattern.</summary>
    /// <remarks>
    /// Settable while a pass is running, and answered on the next line rather than on the next
    /// pass. It is a transport setting and not something a pass is started with: somebody who
    /// switches from looping a pattern to playing the song means now, the way pressing loop on
    /// any other machine does, and being made to stop and start again to be believed is the
    /// behaviour of a setting that has not been wired up. It read as the song simply refusing
    /// to move on.
    /// </remarks>
    TrackerPlayMode Mode { get; set; }

    /// <summary>Start again from the top instead of stopping at the end.</summary>
    /// <remarks>
    /// What "the end" is depends on <see cref="Mode"/>: the end of the pattern when a pattern is
    /// being looped, the end of the order when the song is playing. The two are one question and
    /// are offered side by side.
    ///
    /// Settable while a pass is running and answered when the end is reached, the same as the
    /// mode. It was true and nothing ever set it, so everything played round for ever and that
    /// was a default nobody had chosen rather than a decision.
    /// </remarks>
    bool Loop { get; set; }

    /// <summary>Instrument files that could not be loaded, for reporting after a take.</summary>
    IReadOnlyCollection<string> FailedInstruments { get; }

    /// <summary>
    /// What writes the automation lanes, when there is anything for them to write through.
    /// </summary>
    /// <remarks>
    /// Handed in rather than made here, because resolving a lane means knowing the whole
    /// program: which machine a track plays, which plugins are in its chain, where its fader is.
    /// The player knows the clock and the voices and deliberately nothing else. Null is ordinary
    /// and means a song plays exactly as it did before any of this existed.
    /// </remarks>
    AutomationPlayer? Automation { get; set; }

    /// <summary>
    /// Which parts are switched on, asked where the mix is applied: with the side chain off, no
    /// track is ducked. Nothing means everything is on.
    /// </summary>
    Config.Interfaces.IFeatures? Features { get; set; }

    /// <summary>
    /// What a parameter named by a machine reaches, so the modulation wheel can turn it.
    /// </summary>
    /// <remarks>
    /// Handed in after construction, exactly as <see cref="Automation"/> is and for the same
    /// reason: the one class that can resolve a parameter is built over the tracker, which is
    /// built over the player. Null means a wheel moves no machine parameter.
    /// </remarks>
    Midi.Interfaces.IControlTargets? Controls { get; set; }

    /// <summary>
    /// What this machine puts on the wire when other gear runs on its clock, or nothing.
    /// </summary>
    /// <remarks>
    /// **Settable rather than handed in**, because what it drives is a setting somebody changes
    /// while the application is running, and the player has no business reading the settings
    /// itself: something above it owns both and hands this over when the choice moves.
    ///
    /// Null and a deck driving nothing are the same thing, and both cost one comparison a line,
    /// so a machine that has never opened the MIDI page pays nothing for this existing.
    ///
    /// The ticks are placed by the clock thread against the same stopwatch the lines are, which
    /// is the whole reason this is here rather than on a thread of its own: a line is not a whole
    /// number of ticks at every setting, and a second clock deriving ticks from the same tempo
    /// would drift against the first. Two clocks that disagree is the fault a sync feature exists
    /// to prevent.
    /// </remarks>
    Midi.Interfaces.IMidiClockDeck? ClockDeck { get; set; }

    /// <summary>
    /// Where tracks with a MIDI out send their notes, or nothing.
    /// </summary>
    /// <remarks>
    /// Told every note the pattern starts and every stop, on the clock thread, beside the sound
    /// rather than instead of it: a track with an instrument plays it and sends as well. Every
    /// held note is let go of when the transport stops, pauses or runs off the end, since a synth
    /// on the other end of a cable has no other way to find out.
    /// </remarks>
    Midi.Interfaces.ITrackMidiOut? MidiOut { get; set; }

    /// <summary>
    /// Somebody else's clock, when the transport is running on one, or nothing.
    /// </summary>
    /// <remarks>
    /// **The other half of <see cref="ClockDeck"/> and independent of it.** Driving other gear and
    /// being driven are separate settings, so a transport following an external clock may still be
    /// the only thing a drum machine is plugged into and pass that clock straight on.
    ///
    /// Where it is set, the pass waits on arriving ticks instead of on its own stopwatch, and a
    /// line falls when the count reaches <see cref="Midi.Interfaces.IMidiClockGrid.TickOfLine"/>.
    /// That is phase-locked by construction rather than by estimating a tempo, and it needs no
    /// filtering: what a slave has to do is be on the beat the master is on, and counting the
    /// beats it is told about is exactly that.
    ///
    /// **A clock that goes quiet holds the transport where it is.** That is not a case handled
    /// here; it is what waiting for a tick that never comes already does.
    /// </remarks>
    Midi.Interfaces.IMidiClockFollow? ClockFollow { get; set; }

    /// <summary>
    /// An Ableton Link session, when the transport is running on one, or nothing.
    /// </summary>
    /// <remarks>
    /// The third answer to whose clock this is, beside the stopwatch and a followed MIDI port,
    /// and asked whenever a line is due rather than taken when a pass starts. Where it is on, a
    /// line is due at the moment its beat falls on the session's timeline, less however long the
    /// output takes to reach the speaker, and the tempo is the session's: a tempo set here, by a
    /// hand or by a lane, is put to the session and every peer follows it.
    ///
    /// A pass started on it begins at once when alone and on the next quantum when anybody else is
    /// there, which is <see cref="Sync.Interfaces.IAbletonLinkLines.StartBeat"/>. MIDI clock sent
    /// to the outputs goes on being sent, at the session's tempo, so a drum machine follows Link
    /// through this.
    ///
    /// Null and a session that is off are the same thing, and both cost one comparison a line.
    /// </remarks>
    Sync.Interfaces.IAbletonLink? AbletonLink { get; set; }

    /// <summary>Starts a song from that step, walking the order or staying on one pattern.</summary>
    /// <remarks>
    /// Whatever was running is taken down first, the recordings are read up front so the first
    /// note is not late, and the mix is pushed once before the clock starts: a side chain set
    /// while stopped has nowhere to go until there is a song to take it.
    /// </remarks>
    void Play(Song song, TrackerPosition from, TrackerPlayMode mode = TrackerPlayMode.Song);

    /// <summary>
    /// The song being worked on, whether or not anything is playing.
    /// </summary>
    /// <remarks>
    /// A pass hands its song in and the player keeps it, so everything that needs the mix has
    /// had one since the first time somebody pressed play and nothing before then. Two things
    /// want it while the transport is stopped, and both were quietly wrong without it: a note
    /// played by hand goes through the strip of the track it is played on, and a fader moved
    /// has to reach whatever is sounding.
    /// </remarks>
    void Use(Song song);

    /// <summary>Continues from where a pause left off. Does nothing when not paused.</summary>
    void Resume();

    /// <summary>Freezes at the current step. The voices are cut, the position is kept.</summary>
    void Pause();

    /// <summary>Stops, and goes back to the top.</summary>
    void Stop();

    /// <summary>
    /// Stops what an instrument is sounding by hand.
    /// </summary>
    /// <remarks>
    /// For leaving a machine's panel: what you played on it is its own, and hearing it go on
    /// under the next machine's picture, with that picture's cursor running to it, is one
    /// instrument wearing another's face. A pattern's notes are untouched.
    /// </remarks>
    void CutPreview(TrackerInstrument? instrument);

    /// <summary>
    /// Holds everything sounding on a track off its own pitch, as far as its wheel is leaning.
    /// </summary>
    /// <remarks>
    /// A lean rather than a number of semitones, because how far a wheel bends is the
    /// instrument's own business and the hand that moved it has never heard of an instrument.
    /// Nought straightens the track, which is where every track is until a wheel moves.
    ///
    /// Kept rather than applied and forgotten: a note struck while the wheel is held has to
    /// arrive already leaning, or the first note of a phrase is the one note in it at the wrong
    /// pitch.
    /// </remarks>
    /// <param name="track">The track, counted from nought.</param>
    /// <param name="lean">Where the wheel is, -1 to 1.</param>
    void BendTrack(int track, double lean);

    /// <summary>
    /// Turns whatever the modulation wheel drives on a track.
    /// </summary>
    /// <remarks>
    /// Which parameter that is belongs to the device and not to the hand: one of ours declares
    /// it in its manifest, and a plugin is handed the wheel and decides for itself. Nothing at
    /// all where the device names none, which is every machine that has not said so.
    /// </remarks>
    /// <param name="track">The track, counted from nought.</param>
    /// <param name="amount">How far up the wheel is, 0 to 1.</param>
    void ModulateTrack(int track, double amount);

    /// <summary>The same as <see cref="BendTrack"/>, for a note played with no track of its own.</summary>
    /// <remarks>
    /// What the rack's keyboard plays on, which goes through nobody's fader because the
    /// instrument under it may be in no song at all. The instrument is handed in rather than
    /// looked up, since only whoever is holding the keyboard knows which one it is.
    /// </remarks>
    /// <param name="instrument">What is being played by hand.</param>
    /// <param name="lean">Where the wheel is, -1 to 1.</param>
    void BendPreview(TrackerInstrument? instrument, double lean);

    /// <summary>The same as <see cref="ModulateTrack"/>, for the machine open on the rack.</summary>
    /// <param name="instrument">What is being played by hand.</param>
    /// <param name="amount">How far up the wheel is, 0 to 1.</param>
    void ModulatePreview(TrackerInstrument? instrument, double amount);

    /// <summary>
    /// Lets go of one note played by hand, which is what a key coming up means.
    /// </summary>
    /// <remarks>
    /// The same thing a pattern's OFF does to a track, done to one auditioned note. A key is
    /// down while a hand is on it and up when the hand comes off, and what it started releases
    /// then rather than running to the end of the file.
    /// </remarks>
    void LetPreview(TrackerInstrument? instrument, Note note);

    /// <summary>Sounds a single note, for auditioning while editing. Independent of playback.</summary>
    /// <param name="instrument">What to play it on, which need not be in any song.</param>
    /// <param name="note">The key that was pressed.</param>
    /// <param name="gain">How hard, on top of the instrument's own level.</param>
    /// <param name="track">
    /// Which strip it sounds on, or below nought for a note that belongs to no track. The
    /// tracker's keyboard names the track the cursor is in, so a note played by hand goes
    /// through that track's inserts and its fader and moves its meter and the master's, which
    /// is what makes it tell you what the part will sound like. The rack's keyboard names none,
    /// because the instrument it is playing may not be in any song.
    /// </param>
    /// <returns>
    /// How long the note will sound, so a keyboard can light its key and a picture can run its
    /// cursor for exactly that long. Zero when nothing sounded.
    /// </returns>
    /// <remarks>
    /// Auditions pile up, as a keyboard does, unless the instrument says it is one voice, which
    /// cuts what it was sounding first. A recording holds for its own length whatever is asked
    /// for, because a take cut off part way through is not the sound the instrument makes.
    ///
    /// A generated sound holds for as long as it is asked to, and the default is a fixed moment
    /// because a key that was clicked has nothing to let go of it. A caller that really does
    /// hold a key says so with a longer moment and lets go with <see cref="LetPreview"/>: what
    /// it asks for is then a safety net for a release that never arrives rather than the length
    /// of the note.
    /// </remarks>
    /// <param name="holdSeconds">
    /// How long it sounds if nothing lets go of it. The default is what a click wants.
    /// </param>
    double Preview(TrackerInstrument instrument, Note note, float gain = 1f, int track = -1,
                   double holdSeconds = TrackerPlayer.PreviewHoldSeconds);

    /// <summary>
    /// How loud a strip is right now, both sides, for the mixer's meters. Zero for one that is
    /// not sounding, and zero for every strip before there is a mixer at all.
    /// </summary>
    /// <remarks>
    /// The master is a strip here like any other and reads what is leaving rather than what any
    /// track is doing, which makes it the one meter on the page measuring what you actually
    /// hear.
    /// </remarks>
    (float Left, float Right) LevelFor(int track);

    /// <summary>What the engine is running at, which is what a plugin here has to be built for.</summary>
    int SampleRate { get; }

    /// <summary>
    /// The song's own stream, so it can be moved from one bus to another, and nought while the
    /// tracker is not running.
    /// </summary>
    /// <remarks>
    /// **Where the song goes is a decision made on the patchbay**, and the only way to act on it
    /// is to take this off the desk's bus and put it on the recorder's. Passed straight through
    /// from <see cref="Audio.Interfaces.ITrackerOutput.Handle"/>, since the player owns the
    /// output and nothing above it can reach one otherwise.
    /// </remarks>
    int SongStream { get; }

    /// <summary>
    /// The notes the tracks' plugins have played of their own accord, waiting to be taken, and
    /// nothing where there is no mix to play them.
    /// </summary>
    /// <remarks>
    /// A drum machine plugin running its own pattern puts its strokes here as they sound. What
    /// becomes of them is decided by whoever empties this: a MIDI port, a pattern being
    /// recorded into, another track's plugin.
    /// </remarks>
    Audio.Plugins.Interfaces.IPlayedNotes? PluginNotes { get; }

    /// <summary>
    /// Asks the engine to run at a rate, or at the device's own. Only heard before the first
    /// note, so it comes from settings when the tracker is built.
    /// </summary>
    void UseSampleRate(int rate);

    /// <summary>
    /// How far ahead of the sound card to mix, in milliseconds. Heard when the stream is
    /// opened, so it comes from settings when the tracker is built.
    /// </summary>
    void UseRenderAhead(int milliseconds);

    /// <inheritdoc cref="Audio.Interfaces.ITrackerOutput.UseSizes"/>
    void UseSizes(Audio.Records.AudioSizes sizes);

    /// <summary>
    /// Opens the output again so a size that was just changed is in force now.
    /// </summary>
    /// <remarks>Passed straight through. See <see cref="Audio.Interfaces.ITrackerOutput.Restart"/>.</remarks>
    void RestartOutput();

    /// <summary>
    /// The chain of effects on a strip, made and put into the mix the first time it is asked
    /// for. A strip with nothing on it costs an empty chain, which does nothing per block.
    /// </summary>
    /// <remarks>
    /// Below nought is the master, which is a strip without being a track. Asking for one starts
    /// the engine, because an effect that is never handed a block cannot work on the audio,
    /// cannot finish a delay's tail, and cannot tell the host what its own window did.
    /// </remarks>
    PluginChain ChainFor(int track);

    /// <summary>
    /// Writes every strip's chain into the song, ready to be saved with it.
    /// </summary>
    /// <param name="song">The song to write into.</param>
    /// <param name="patches">
    /// Whether to read each plugin's own state as well as its knobs. True where the song is
    /// about to be written down, which is every caller: a plugin asked for its patch is a round
    /// trip to another process, and that is a price worth paying at a save and nowhere else.
    /// </param>
    void CaptureChains(Song song, bool patches = true);

    /// <summary>
    /// Builds every strip's chain from what the song holds. Returns the plugins it could not
    /// find, so the song can say so rather than quietly sounding different.
    /// </summary>
    IReadOnlyList<string> RestoreChains(Song song);

    /// <summary>
    /// Makes the loaded chains match what the song now says, for the strips where they differ.
    /// </summary>
    /// <remarks>
    /// For a history putting a step back. A track's inserts live in two places: the song holds a
    /// description of them, which is what a step carries, and the mixer holds the plugins
    /// themselves, each in a process of its own. Restoring the description alone leaves the
    /// picture and the sound disagreeing, which is worse than not restoring it at all.
    ///
    /// Only where they differ, and that is the whole reason this exists beside
    /// <see cref="RestoreChains"/>. Rebuilding a chain means stopping every plugin in it and
    /// starting them again, which is seconds a plugin. Almost every undo changes no chain at
    /// all, and pays one comparison; only undoing a plugin change pays the reload, which is the
    /// one case where anybody expects a pause.
    /// </remarks>
    /// <returns>Which strips were rebuilt, so their panels can be told.</returns>
    IReadOnlyList<int> MatchChains(Song song);

    /// <summary>
    /// Moves a track to another position, live: the plugins loaded on it, the effects inserted
    /// on it, and the levels its notes were last set to.
    /// </summary>
    /// <remarks>
    /// The song has already been reordered by the time this is called. This is the running half
    /// of the same move, and the two have to agree or the notes arrive at one track while the
    /// sound answers on another.
    /// </remarks>
    void MoveTrack(int from, int to);

    /// <summary>
    /// Opens the audio engine if it is not already open. A plugin has to be built for the rate
    /// the engine settled on, and until the device is open there is no rate to build for.
    /// </summary>
    void EnsureEngine();

    /// <summary>
    /// The plugin a track plays, loaded if it is not already, and null when the plugin is
    /// missing or this host cannot play its kind.
    /// </summary>
    /// <remarks>
    /// The same one the notes go to, deliberately: a second copy would be a second sound, and
    /// turning a knob on it would change something nobody can hear.
    /// </remarks>
    IPluginInstrument? EnsurePlayerOn(int track, TrackerInstrument instrument);

    /// <summary>
    /// Starts every plugin this song's tracks are set to, at once, without waiting for any of
    /// them.
    /// </summary>
    /// <remarks>
    /// A song used to start its plugins one note at a time, on the clock, which is the worst
    /// possible moment and the worst possible thread: the first bar of a song with three plugins
    /// in it stuttered three times, once per track, each stall the length of a plugin starting
    /// up. Opening the song is the moment nobody is listening, and each plugin is its own
    /// process, so there is nothing to be gained by starting them in a queue.
    ///
    /// Nothing here is waited on. What this leaves is a song whose plugins are on their way; a
    /// note that arrives before its own plugin is up waits for that one, as it always did, and
    /// not for the others.
    /// </remarks>
    void PreloadPlugins(Song song);

    /// <summary>
    /// The plugin a track is playing, without loading one. What the editor asks when it wants to
    /// save a patch back.
    /// </summary>
    IPluginInstrument? PlayerOn(int track);

    /// <summary>
    /// Says a track's plugin instrument has finished starting, naming the track, so anything
    /// listing what that plugin can be asked to do can read it again. Raised on the thread that
    /// started it, which is never the drawing thread.
    /// </summary>
    event Action<int>? InstrumentStarted;

    /// <summary>
    /// The plugin behind an audition, loaded if it is not already the one being auditioned. Also
    /// what the editor calls to get a live plugin to work on.
    /// </summary>
    /// <remarks>
    /// One copy of a plugin, not two. Where a track is already playing this instrument, that is
    /// the copy that comes back: a second one is a second process holding a second set of
    /// wavetables, and a knob turned on it would change something nobody can hear.
    /// </remarks>
    IPluginInstrument? PreviewPlayerFor(TrackerInstrument instrument);

    /// <summary>Puts the auditioned plugin down, for a page that is being left.</summary>
    void ClearPreviewPlayer();

    /// <summary>Takes every plugin off the tracks and puts it down. For closing a song.</summary>
    void ClearPlayers();

    /// <summary>
    /// Puts down every plugin this song is holding: the instruments and the inserts both.
    /// </summary>
    /// <remarks>
    /// For leaving the tracker behind. Each plugin is a process with its patch loaded, and a
    /// song of four is four of them sitting there while you work on the pads, keeping the engine
    /// running besides, because a track with an insert has to be given blocks.
    ///
    /// What is loaded is read back onto the song first. A plugin's own window is where most of
    /// its settings are turned, and letting go without capturing would throw away everything
    /// since the last save, which is the sort of loss nobody would connect to changing tabs.
    /// </remarks>
    void LetGoOfPlugins(Song song);

    /// <summary>Picks them all up again, for coming back to the tracker.</summary>
    /// <remarks>
    /// The chains first, because a track's inserts are what the engine needs to run at all, and
    /// then the instruments side by side, as opening a song does.
    /// </remarks>
    void TakeUpPlugins(Song song);

    /// <summary>
    /// Re-applies the mix to whatever is sounding, for a fader, a mute or a side chain moved
    /// mid-take. The note's own level is kept, so the two are combined rather than one replacing
    /// the other.
    /// </summary>
    void ApplyMix();

    /// <summary>Forgets a cached recording so an edited or re-recorded file is picked up.</summary>
    void ReloadInstrument(string filePath);

    /// <summary>How far through its recording a sounding sample voice is, or -1 for none.</summary>
    double SamplePosition(int track);

    /// <summary>What this player's stream is putting out, 0 to 1.</summary>
    double OutputLevel { get; }
}
