using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JingleBox2.Audio;
using JingleBox2.Audio.Interfaces;
using JingleBox2.Audio.Records;
using JingleBox2.Files;
using JingleBox2.Files.Interfaces;
using JingleBox2.Midi;
using JingleBox2.Tracker;
using JingleBox2.Tracker.Interfaces;
using JingleBox2.Tracker.Records;
using JingleBox2.UI;
using JingleBox2.UI.Interfaces;
using JingleBox2.ViewModels.Enums;
using JingleBox2.ViewModels.Records;

namespace JingleBox2.ViewModels;

/// <summary>
/// SEQUENCER: the tracker's song as blocks on tracks along a ruler, and the notes of one of them on
/// a piano roll.
/// </summary>
/// <remarks>
/// **It holds no music.** Which song is open, which track you are on, the transport and the undo
/// are the tracker's, and what is drawn here is read off the same patterns the tracker's page
/// writes. So a part begun on one page is carried on with on the other, and nothing has to be
/// converted, saved twice or kept in step.
///
/// **What is open on the roll is this page's own.** The tracker's pattern follows the song as it
/// plays; here the part under your hand stays where it is while the song runs past it.
///
/// What it reads it reads only while it is the page in front.
/// </remarks>
public sealed partial class SequencerViewModel : ObservableObject
{
    /// <summary>How many beats a bar is drawn as.</summary>
    public const int BeatsPerBar = 4;

    /// <summary>How long one more change of loudness belongs to the last one.</summary>
    private static readonly TimeSpan SameTurn = TimeSpan.FromMilliseconds(500);

    /// <summary>The waveforms of the recordings in the song.</summary>
    private readonly IWavePictures _pictures;

    /// <summary>What finds the tempo of a recording.</summary>
    private readonly ITempoFinder _tempos;

    /// <summary>A level as decibels.</summary>
    private readonly IGainScale _gain = new GainScale();

    /// <summary>Whether two paths are one recording.</summary>
    private readonly IFilePaths _paths = new FilePaths();

    /// <summary>What a change of loudness is called in the undo history.</summary>
    private const string LevelStep = "a note's volume";

    /// <summary>The pattern read as notes, and written back.</summary>
    private readonly IPianoRoll _roll;

    /// <summary>What moving a block does to the song.</summary>
    private readonly IBlockEdit _edit;

    /// <summary>Notes carried together.</summary>
    private readonly IRollDrag _drag = new RollDrag();

    /// <summary>What the commands on picked notes come to.</summary>
    private readonly INoteEdit _shape = new NoteEdit();

    /// <summary>What each pattern reads as, kept until it changes.</summary>
    private readonly Dictionary<Pattern, IReadOnlyList<RollNote>[]> _read = new();

    /// <summary>Whether a reading is on its way already.</summary>
    private bool _asked;

    /// <summary>Since when, for telling one turn of a wheel from two.</summary>
    private readonly System.Diagnostics.Stopwatch _since = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>When the loudness of the selected notes was last changed.</summary>
    private TimeSpan _levelled = TimeSpan.FromDays(-1);

    /// <summary>And which notes those were.</summary>
    private IReadOnlyList<RollNote> _levelledNotes = Array.Empty<RollNote>();

    /// <summary>The key being heard while a hand is on the roll, or nothing.</summary>
    private Note? _sounding;

    /// <summary>The notes last copied.</summary>
    private IReadOnlyList<RollNote> _notesKept = Array.Empty<RollNote>();

    /// <summary>The blocks last copied.</summary>
    private IReadOnlyList<BlockClip> _blocksKept = Array.Empty<BlockClip>();

    /// <summary>Which song the blocks were copied from.</summary>
    private Song? _keptFrom;

    /// <summary>A page over the tracker's song.</summary>
    /// <param name="tracker">The tracker, which owns everything this shows.</param>
    /// <param name="roll">How a pattern is read as notes, or nothing for the ordinary way.</param>
    /// <param name="edit">What moving a block does, or nothing for the ordinary way.</param>
    /// <param name="pictures">What reads the waveforms, or nothing for the ordinary way.</param>
    /// <param name="tempos">What finds the tempo of a recording, or nothing for the ordinary way.</param>
    public SequencerViewModel(TrackerViewModel tracker, IPianoRoll? roll = null, IBlockEdit? edit = null, IWavePictures? pictures = null,
                              ITempoFinder? tempos = null)
    {
        Tracker = tracker;
        _roll = roll ?? new PianoRoll();
        _edit = edit ?? new BlockEdit();
        _pictures = pictures ?? new WavePictures();
        _tempos = tempos ?? new TempoFinder();
        _pictures.Ready += () => Dispatcher.UIThread.Post(Ask);
        usualLength = tracker.LinesPerBeat;
        Recordings = new TakeFilter(tracker.Shelf);

        tracker.PropertyChanged += OnTracker;
        tracker.OrderEntries.CollectionChanged += (_, _) => Ask();
        tracker.Instruments.CollectionChanged += (_, _) => Ask();
    }

    /// <summary>The song, the transport and everything else the two pages share.</summary>
    public TrackerViewModel Tracker { get; }

    /// <summary>What can be put on a track: the machines on the rack and the instrument plugins.</summary>
    public Func<IReadOnlyList<InstrumentChoice>>? Offers { get; set; }

    /// <summary>Whether this is the page in front, which is when it reads the song.</summary>
    [ObservableProperty] private bool isShown;

    /// <summary>The slots of the order, for the ruler.</summary>
    [ObservableProperty] private IReadOnlyList<LaneSlot> slots = Array.Empty<LaneSlot>();

    /// <summary>Every block in the song.</summary>
    [ObservableProperty] private IReadOnlyList<LaneBlock> blocks = Array.Empty<LaneBlock>();

    /// <summary>How many lines the whole order is.</summary>
    [ObservableProperty] private int songLines;

    /// <summary>The blocks picked out.</summary>
    [ObservableProperty] private IReadOnlyList<SongBlock> picked = Array.Empty<SongBlock>();

    /// <summary>The notes on the roll.</summary>
    [ObservableProperty] private IReadOnlyList<RollNote> notes = Array.Empty<RollNote>();

    /// <summary>How many lines the roll is.</summary>
    [ObservableProperty] private int lines;

    /// <summary>The block open on the roll, in the pattern's lines, or nothing.</summary>
    [ObservableProperty] private TrackBlock? open;

    /// <summary>The notes picked out on the roll.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelected))]
    [NotifyPropertyChangedFor(nameof(HasCommand))]
    [NotifyPropertyChangedFor(nameof(SelectedVolume))]
    private IReadOnlyList<RollNote> selected = Array.Empty<RollNote>();

    /// <summary>How long a note put down with a click is: as long as the last one was made.</summary>
    [ObservableProperty] private int usualLength;

    /// <summary>Whether the instrument and the effects of the track are folded open under the roll.</summary>
    [ObservableProperty] private bool showsChain;

    /// <summary>Whether a drag over an empty place draws rather than selects.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Selects))]
    [NotifyPropertyChangedFor(nameof(Draws))]
    [NotifyPropertyChangedFor(nameof(Erases))]
    private RollTool tool;

    /// <summary>How many lines a step of the roll's grid is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Snap))]
    private int step = 1;

    /// <summary>Where the song starts from and where a paste goes, in lines of the song.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RollMarker))]
    [NotifyPropertyChangedFor(nameof(Position))]
    private int marker;

    /// <summary>The steps notes can be held to, as note values at the song's own lines per beat.</summary>
    public IReadOnlyList<QuantizeChoice> Snaps => Tracker.QuantizeChoices;

    /// <summary>The step in force.</summary>
    public QuantizeChoice? Snap
    {
        get => Snaps.LastOrDefault(choice => choice.Lines <= Step) ?? Snaps.FirstOrDefault();
        set
        {
            if (value is not null) Step = value.Lines;
        }
    }

    /// <summary>How many lines a bar is.</summary>
    public int Bar => Math.Max(1, Tracker.LinesPerBeat) * BeatsPerBar;

    /// <summary>How many bars of the song come before the pattern on the roll.</summary>
    public int BarsBefore => Tracker.Song.LineOf(Slot, 0) / Bar;

    /// <summary>Whether a press picks notes.</summary>
    public bool Selects => Tool == RollTool.Select;

    /// <summary>Whether a press on an empty place draws a note.</summary>
    public bool Draws => Tool == RollTool.Draw;

    /// <summary>Whether a press takes notes out.</summary>
    public bool Erases => Tool == RollTool.Erase;

    /// <summary>Takes a tool in the hand.</summary>
    [RelayCommand]
    private void Take(RollTool wanted) => Tool = wanted;

    /// <summary>Takes a tool in the hand, or puts it down for the one that picks where it already is.</summary>
    /// <param name="wanted">The tool.</param>
    public void Turn(RollTool wanted) => Tool = Tool == wanted ? RollTool.Select : wanted;

    /// <summary>Whether any note is picked out.</summary>
    public bool HasSelected => Selected.Count > 0;

    /// <summary>
    /// How loud the picked notes are, in the volume column's own numbers: the first one's, and
    /// setting it sets them all.
    /// </summary>
    /// <remarks>Full where the pattern does not say, which is what the sequencer plays it at.</remarks>
    public int SelectedVolume
    {
        get => Selected.Count > 0 && Selected[0].Volume != TrackerCell.NoVolume ? Selected[0].Volume : TrackerCell.MaxVolume;
        set
        {
            if (HasSelected && value != SelectedVolume) Level(Selected, value);
        }
    }

    /// <summary>Which track the roll is showing, counted from nought.</summary>
    public int Track => Tracker.Cursor.Track;

    /// <summary>Which slot of the order the roll is showing.</summary>
    public int Slot { get; private set; }

    /// <summary>The pattern on the roll.</summary>
    private Pattern? Shown => Tracker.Song.PatternAt(Slot);

    /// <summary>What the roll is showing: the track, what plays it and the pattern.</summary>
    public string Heading => Named(Track) + "  \u00b7  " + (IsAudio ? "audio" : Tracker.InstrumentOn(Track)?.Name ?? "no instrument") +
                             "  \u00b7  pattern " + (Shown?.Name ?? "");

    /// <summary>Whether the track has nothing to play its notes with.</summary>
    public bool IsSilent => !IsAudio && Tracker.InstrumentOn(Track) is null;

    /// <summary>Where the song has got to along the order, in lines, or below nought.</summary>
    public int SongLine =>
        Tracker.PlayingLine < 0 ? -1 : Tracker.Song.LineOf(Tracker.OrderIndex, Tracker.PlayingLine);

    /// <summary>Where the song has got to on the roll, or below nought while it is playing something else.</summary>
    public int RollLine => ReferenceEquals(Tracker.Song.PatternAt(Tracker.OrderIndex), Shown) ? Tracker.PlayingLine : -1;

    /// <summary>The marker on the roll, or below nought while it is somewhere else.</summary>
    public int RollMarker
    {
        get
        {
            int line = Marker - Tracker.Song.LineOf(Slot, 0);

            return line >= 0 && line < Lines ? line : -1;
        }
    }

    /// <summary>Where the song is, or where it starts from, as bar, beat and sixteenth.</summary>
    public string Position
    {
        get
        {
            int line = SongLine >= 0 ? SongLine : Marker;
            int beat = Math.Max(1, Tracker.LinesPerBeat);

            return string.Create(CultureInfo.InvariantCulture,
                $"{line / Bar + 1}.{line / beat % BeatsPerBar + 1}.{line % beat * 4 / beat + 1}");
        }
    }

    /// <summary>A track's number, said the way the mixer says it.</summary>
    private static string Named(int track) => "TR-" + (track + 1).ToString("00", CultureInfo.InvariantCulture);

    /// <summary>
    /// The page came to the front, so it reads the song; or it went, and what was sounding stops.
    /// </summary>
    partial void OnIsShownChanged(bool value)
    {
        Tracker.StartsAt = value ? StartsAt : null;

        if (!value)
        {
            LetGo();
            foreach (var pattern in _read.Keys) pattern.Changed -= OnPattern;
            _read.Clear();

            return;
        }

        Tracker.ShowPattern();
        Slot = Tracker.OrderIndex;
        Read();
    }

    /// <summary>Follows whatever of the tracker's this page shows.</summary>
    /// <remarks>
    /// The order moves by itself while the song plays, and what is open here does not go with it.
    /// </remarks>
    private void OnTracker(object? sender, PropertyChangedEventArgs e)
    {
        if (!IsShown) return;

        switch (e.PropertyName)
        {
            case nameof(TrackerViewModel.PlayingLine):
                OnPropertyChanged(nameof(SongLine));
                OnPropertyChanged(nameof(RollLine));
                OnPropertyChanged(nameof(ClipLine));
                OnPropertyChanged(nameof(Position));
                break;

            case nameof(TrackerViewModel.OrderIndex) when !Tracker.IsPlaying:
                Slot = Math.Max(0, Tracker.OrderIndex);
                Ask();
                break;

            case nameof(TrackerViewModel.Song):
                Slot = 0;
                Marker = 0;
                Selected = Array.Empty<RollNote>();
                Picked = Array.Empty<SongBlock>();
                Ask();
                break;

            case nameof(TrackerViewModel.LinesPerBeat):
            case nameof(TrackerViewModel.Bpm):
            case nameof(TrackerViewModel.Cursor):
            case nameof(TrackerViewModel.TrackCount):
            case nameof(TrackerViewModel.PatternLines) when !Tracker.IsPlaying:
                Ask();
                break;
        }
    }

    /// <summary>A pattern was written in, here, on the tracker's page or from a keyboard.</summary>
    private void OnPattern(object? sender, EventArgs e)
    {
        if (sender is Pattern pattern && _read.Remove(pattern)) pattern.Changed -= OnPattern;

        Ask();
    }

    /// <summary>
    /// Asks for the song to be read again, once however often it is asked.
    /// </summary>
    /// <remarks>One edit is several cells, and an undo is all of them.</remarks>
    private void Ask()
    {
        if (!IsShown || _asked) return;

        _asked = true;

        Dispatcher.UIThread.Post(() =>
        {
            _asked = false;

            if (IsShown) Read();
        });
    }

    /// <summary>The notes of every track of a pattern, read once until it changes.</summary>
    private IReadOnlyList<RollNote>[] NotesOf(Pattern pattern)
    {
        if (_read.TryGetValue(pattern, out var each) && each.Length == pattern.TrackCount) return each;

        pattern.Changed -= OnPattern;
        pattern.Changed += OnPattern;

        return _read[pattern] = Enumerable.Range(0, pattern.TrackCount).Select(track => _roll.Notes(pattern, track)).ToArray();
    }

    /// <summary>Reads the song, both halves of it.</summary>
    /// <remarks>The same notes read again are not said again, since new notes end a drag on the roll.</remarks>
    private void Read()
    {
        var song = Tracker.Song;

        Slot = Math.Clamp(Slot, 0, Math.Max(0, song.Order.Count - 1));

        foreach (var gone in _read.Keys.Except(song.Patterns).ToList())
        {
            gone.Changed -= OnPattern;
            _read.Remove(gone);
        }

        ReadLanes(song);

        IReadOnlyList<RollNote> notes = Shown is { } shown && Track < shown.TrackCount
            ? NotesOf(shown)[Track].Select(note => note with { Open = note.Open && !_edit.Ends(song, Slot, Track, note.Column) }).ToList()
            : Array.Empty<RollNote>();

        if (!notes.SequenceEqual(Notes)) Notes = notes;

        Lines = Shown?.Lines ?? 0;
        Selected = Notes.Where(note => Selected.Any(note.SamePlace)).ToList();
        Stretches = song.RepeatAt(Slot).Lines();
        LastLine = song.RepeatAt(Slot).Last;

        if (Stretch is { } stretch && (_stretchOn != Slot || stretch.To >= Lines)) Stretch = null;

        AudioTracks = Enumerable.Range(0, song.TrackCount).Select(song.IsAudio).ToList();
        Clip = !IsAudio ? null
            : Blocks.FirstOrDefault(one => one.Block.Track == Track && Picked.Contains(one.Block))
              ?? Blocks.FirstOrDefault(one => one.Block.Track == Track && Marker >= one.Block.Start && Marker < one.Block.End);

        if (IsShown && IsAudio) Tracker.ShowRecording(Clip?.Audio?.Clip);

        int start = song.LineOf(Slot, 0);

        Open = Picked.Where(block => block.Track == Track && block.Start < start + Lines && block.End > start)
            .Select(block => (TrackBlock?)new TrackBlock(Track, Math.Max(0, block.Start - start),
                Math.Min(Lines, block.End - start) - Math.Max(0, block.Start - start)))
            .FirstOrDefault();

        OnPropertyChanged(nameof(Track));
        OnPropertyChanged(nameof(IsAudio));
        OnPropertyChanged(nameof(ClipLine));
        OnPropertyChanged(nameof(Slot));
        OnPropertyChanged(nameof(Bar));
        OnPropertyChanged(nameof(BarsBefore));
        OnPropertyChanged(nameof(Heading));
        OnPropertyChanged(nameof(IsSilent));
        OnPropertyChanged(nameof(SongLine));
        OnPropertyChanged(nameof(RollLine));
        OnPropertyChanged(nameof(RollMarker));
        OnPropertyChanged(nameof(Position));
        OnPropertyChanged(nameof(Snaps));
        OnPropertyChanged(nameof(Snap));
    }

    /// <summary>Reads the order and the blocks, and lets go of picked blocks that are gone.</summary>
    private void ReadLanes(Song song)
    {
        var found = new List<LaneSlot>();
        var standing = new List<LaneBlock>();
        int start = 0;

        for (int slot = 0; slot < song.Order.Count; slot++)
        {
            if (song.PatternAt(slot) is not { } pattern) continue;

            var each = NotesOf(pattern);

            for (int track = 0; track < each.Length; track++)
                if (!song.IsAudio(track)) foreach (var block in _edit.InPattern(pattern, track, each[track], Bar))
                    standing.Add(new LaneBlock(new SongBlock(track, start + block.Line, block.Length),
                        each[track].Where(note => note.Line >= block.Line && note.Line < block.End)
                            .Select(note => note with
                            {
                                Line = note.Line - block.Line,
                                Length = Math.Min(note.Length, block.End - note.Line),
                                EndDelay = note.End < block.End ? note.EndDelay : 0
                            }).ToList()));

            found.Add(new LaneSlot(slot, pattern.Name, start, pattern.Lines, song.InLoop(slot), song.RepeatAt(slot)));

            start += pattern.Lines;
        }

        for (int track = 0; track < song.TrackCount; track++)
            if (song.IsAudio(track)) standing.AddRange(_edit.Audio(song, track).Select(one => Drawn(song, one)));

        SongLines = start;
        Slots = found;
        Blocks = standing;

        var there = standing.Select(one => one.Block).ToHashSet();

        if (!Picked.All(there.Contains)) Picked = Picked.Where(there.Contains).ToList();
    }

    /// <summary>An audio block with its waveform and the name of its recording.</summary>
    private LaneBlock Drawn(Song song, AudioBlock one)
    {
        string file = _paths.Full(one.Clip.File);
        string name = Tracker.RecordingOf(one.Clip)?.Name
                      ?? Tracker.Shelf.FirstOrDefault(take => _paths.Same(_paths.Full(take.FilePath), file))?.Name
                      ?? System.IO.Path.GetFileNameWithoutExtension(file);

        return new LaneBlock(one.Block, Array.Empty<RollNote>(),
            new LaneAudio(name, one.Clip, _pictures.Of(file), song.Timing.SecondsPerLine));
    }

    /// <summary>The marker as a place the transport can start from; the top where it is past the end.</summary>
    private TrackerPosition? StartsAt() => PlaceOf(Marker) ?? new TrackerPosition(0, 0);

    /// <summary>Which slot a line of the song is in, and which of its lines it is.</summary>
    private TrackerPosition? PlaceOf(int line)
    {
        foreach (var slot in Slots)
            if (line >= slot.Start && line < slot.End) return new TrackerPosition(slot.Slot, line - slot.Start);

        return null;
    }

    /// <summary>Puts the marker somewhere, and takes the song there when it is playing.</summary>
    /// <param name="line">The line of the song.</param>
    public void Mark(int line)
    {
        Marker = Math.Max(0, line);

        if (Tracker.IsPlaying && PlaceOf(Marker) is { } at) Tracker.PlayOnFrom(at);
    }

    /// <summary>
    /// Puts the marker where a hand is working, which leaves a song that is playing where it is.
    /// </summary>
    /// <remarks>Only the rulers take the song somewhere.</remarks>
    /// <param name="line">The line of the song.</param>
    public void Place(int line) => Marker = Math.Max(0, line);

    /// <summary>The line of the song a line of the roll is.</summary>
    /// <param name="line">The line of the pattern.</param>
    public int InSong(int line) => Tracker.Song.LineOf(Slot, line);

    /// <summary>Opens a place on the roll: whatever is on that track at that line of the song.</summary>
    /// <param name="track">The track.</param>
    /// <param name="line">The line, which past the end of the song opens nothing new.</param>
    public void Show(int track, int line)
    {
        Tracker.PickTrack(track);

        if (PlaceOf(line) is { } at)
        {
            Slot = at.OrderIndex;

            if (!Tracker.IsPlaying) Tracker.OrderIndex = at.OrderIndex;
        }

        Refresh();
    }

    /// <summary>Reads at once where the page is in front, for what a hand is waiting to see.</summary>
    private void Refresh()
    {
        if (IsShown) Read();
    }

    /// <summary>Picks a block, or adds it to the picked ones or takes it off them.</summary>
    /// <param name="block">The block, or nothing to pick none.</param>
    /// <param name="also">Whether the ones already picked stay.</param>
    public void Pick(SongBlock? block, bool also = false)
    {
        if (block is not { } one)
        {
            if (!also) Picked = Array.Empty<SongBlock>();
            Refresh();

            return;
        }

        if (also && Picked.Contains(one)) Picked = Picked.Where(other => other != one).ToList();
        else if (also) Picked = Picked.Append(one).ToList();
        else if (!Picked.Contains(one)) Picked = new[] { one };

        Show(one.Track, one.Start);
    }

    /// <summary>Picks a set of blocks, as a frame drawn round them does.</summary>
    /// <param name="these">The blocks.</param>
    public void PickAll(IReadOnlyList<SongBlock> these)
    {
        Picked = these;
        Refresh();
    }

    /// <summary>Changes the song and picks what came of it.</summary>
    private void Arrange(string what, Func<Song, IReadOnlyList<SongBlock>> edit)
    {
        IReadOnlyList<SongBlock> now = Array.Empty<SongBlock>();

        Tracker.Arrange(what, song => now = edit(song));

        Picked = now;
        Refresh();

        if (now.Count > 0 && !now.SequenceEqual(Picked)) Picked = Overlapping(now);
        if (Picked.Count > 0) Show(Picked[0].Track, Picked[0].Start);
    }

    /// <summary>The blocks as they stand where these were put, for one that was cut by the end of a pattern.</summary>
    private IReadOnlyList<SongBlock> Overlapping(IReadOnlyList<SongBlock> put) =>
        Blocks.Select(one => one.Block)
            .Where(block => put.Any(one => one.Track == block.Track && one.Start < block.End && one.End > block.Start))
            .ToList();

    /// <summary>Makes an empty block and opens it.</summary>
    /// <param name="block">Where.</param>
    public void Make(SongBlock block)
    {
        if (block.Track < 0 || block.Track >= Tracker.Song.TrackCount || Tracker.Song.IsAudio(block.Track)) return;

        Arrange("making a block", song =>
        {
            _edit.Make(song, block);

            return new[] { block };
        });
    }

    /// <summary>Moves or copies the picked blocks.</summary>
    /// <param name="by">How many lines along.</param>
    /// <param name="tracks">How many tracks down.</param>
    /// <param name="copy">Whether the ones they came from stay.</param>
    public void MoveBlocks(int by, int tracks, bool copy)
    {
        if (Picked.Count == 0 || (by == 0 && tracks == 0)) return;

        Arrange(copy ? "copying blocks" : "moving blocks", song => _edit.Move(song, Picked, by, tracks, copy));

        Tracker.Status = (copy ? "Copied " : "Moved ") + Counted(Picked.Count, "block");
    }

    /// <summary>Moves the notes in the picked blocks up or down, in their own place in the song only.</summary>
    /// <param name="semitones">How far up, negative for down.</param>
    public void TransposeBlocks(int semitones)
    {
        var these = Picked.Where(block => !Tracker.Song.IsAudio(block.Track)).ToList();

        if (these.Count == 0 || semitones == 0) return;

        var all = Picked;

        Arrange("transposing blocks", song =>
        {
            foreach (var block in these) _edit.Transpose(song, block, semitones);

            return all;
        });

        Tracker.Status = "Transposed " + Counted(these.Count, "block") + " by " + semitones.ToString("+0;-0", CultureInfo.InvariantCulture);
    }

    /// <summary>Repeats the picked blocks right after themselves.</summary>
    /// <remarks>
    /// Together, over the stretch they cover, so a bar of drums and bass is repeated as that bar
    /// and pressing it again fills the next one.
    /// </remarks>
    public void RepeatBlocks()
    {
        if (Picked.Count == 0) return;

        MoveBlocks(Picked.Max(block => block.End) - Picked.Min(block => block.Start), 0, copy: true);
    }

    /// <summary>Makes a block longer or shorter.</summary>
    /// <param name="block">The block.</param>
    /// <param name="length">How long it is to be.</param>
    public void ResizeBlock(SongBlock block, int length)
    {
        if (length == block.Length) return;

        Arrange("a block's length", song => new[] { _edit.Resize(song, block, length) });
    }

    /// <summary>Cuts the picked blocks in two at the marker.</summary>
    public void SplitBlocks()
    {
        var cut = Picked.Where(block => Marker > block.Start && Marker < block.End).ToList();

        if (cut.Count == 0)
        {
            Tracker.Status = "Put the marker inside a picked block to split it there";

            return;
        }

        int at = Marker;

        Arrange("splitting blocks", song =>
        {
            foreach (var block in cut) _edit.Split(song, block, at);

            return cut.Select(block => block with { Start = at, Length = block.End - at }).ToList();
        });
    }

    /// <summary>Takes the picked blocks out.</summary>
    public void DeleteBlocks()
    {
        if (Picked.Count == 0) return;

        int count = Picked.Count;

        Arrange("deleting blocks", song =>
        {
            foreach (var block in Picked) _edit.Remove(song, block);

            return Array.Empty<SongBlock>();
        });

        Tracker.Status = "Deleted " + Counted(count, "block");
    }

    /// <summary>Keeps a copy of the picked blocks for pasting.</summary>
    public void CopyBlocks()
    {
        if (Picked.Count == 0) return;

        _blocksKept = Picked.Select(block => _edit.Take(Tracker.Song, block)).ToList();
        _keptFrom = Tracker.Song;

        Tracker.Status = "Copied " + Counted(_blocksKept.Count, "block");
    }

    /// <summary>Copies the picked blocks and takes them out.</summary>
    public void CutBlocks()
    {
        CopyBlocks();
        DeleteBlocks();
    }

    /// <summary>
    /// Puts the copied blocks down at the marker, the uppermost on the track you are on.
    /// </summary>
    /// <remarks>
    /// The marker goes to the end of them, so pasting again carries on from there. Blocks copied
    /// from a song that has since been closed are let go of: their instruments are numbers in that
    /// song.
    /// </remarks>
    public void PasteBlocks()
    {
        if (_blocksKept.Count == 0 || !ReferenceEquals(_keptFrom, Tracker.Song)) return;

        int first = _blocksKept.Min(clip => clip.Block.Start), top = _blocksKept.Min(clip => clip.Block.Track);
        int at = Marker, track = Track;

        if (_blocksKept.Any(clip => track + clip.Block.Track - top is var to && to < Tracker.Song.TrackCount
                                    && Tracker.Song.IsAudio(to) != clip.Audio is not null))
        {
            Tracker.Status = "Notes go on note tracks and audio on audio tracks: pick a track of the same kind to paste on";

            return;
        }

        Arrange("pasting blocks", song =>
        {
            var put = new List<SongBlock>();

            foreach (var clip in _blocksKept)
            {
                var to = clip.Block with { Track = track + clip.Block.Track - top, Start = at + clip.Block.Start - first };

                if (to.Track >= song.TrackCount || song.IsAudio(to.Track) != clip.Audio is not null) continue;

                _edit.Put(song, clip, to.Track, to.Start);
                put.Add(to);
            }

            return put;
        });

        Marker = at + _blocksKept.Max(clip => clip.Block.End) - first;
    }

    /// <summary>Sets how long the pattern in a slot is, wherever it plays.</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="length">How many lines.</param>
    public void ResizeSlot(int slot, int length)
    {
        if (Tracker.Song.PatternAt(slot) is not { } pattern) return;

        int wanted = Math.Clamp(length, Pattern.MinLines, Pattern.MaxLines);
        if (wanted == pattern.Lines) return;

        Tracker.Arrange("a pattern's length", _ => pattern.Resize(wanted));
        Refresh();
    }

    /// <summary>The lines picked over the roll, to be repeated, or nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStretch))]
    [NotifyPropertyChangedFor(nameof(IsRepeated))]
    private LineLoop? stretch;

    /// <summary>The slot those lines are in.</summary>
    private int _stretchOn = -1;

    /// <summary>The stretches of the open slot that go round, each with how many times.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRepeated))]
    private IReadOnlyList<LineLoop> stretches = Array.Empty<LineLoop>();

    /// <summary>Whether lines are picked over the roll.</summary>
    public bool HasStretch => Stretch is not null;

    /// <summary>Whether any of the picked lines go round already.</summary>
    public bool IsRepeated => Stretch is { } picked && Stretches.Any(picked.Overlaps);

    /// <summary>
    /// Picks the lines between two places over the roll, by whole beats, held inside the pattern.
    /// </summary>
    /// <param name="from">Where the drag began, in lines with their fraction.</param>
    /// <param name="to">Where it is now.</param>
    public void PickLines(double from, double to)
    {
        int beat = Math.Max(1, Tracker.LinesPerBeat);
        int first = Math.Max(0, (int)Math.Floor(Math.Min(from, to) / beat) * beat);
        int last = Math.Min(Lines, (int)Math.Ceiling(Math.Max(from, to) / beat) * beat) - 1;

        PutStretch(last >= first ? new LineLoop(first, last, 1) : null);
    }

    /// <summary>Picks no lines.</summary>
    public void PickNoLines() => PutStretch(null);

    /// <summary>
    /// Picks what a menu asked for over the roll is about: the lines already picked, or the stretch
    /// that goes round there, or the bar.
    /// </summary>
    /// <param name="line">The line it was asked for on.</param>
    public void PickLinesAt(double line)
    {
        int at = (int)Math.Floor(line);

        if (Stretch is { } picked && at >= picked.From && at <= picked.To) return;

        if (StretchAt(at) is { } round) PutStretch(round);
        else PickLines(at / Bar * Bar, at / Bar * Bar + Bar);
    }

    /// <summary>
    /// Opens the pattern a menu was asked for on, and picks the stretch that goes round there.
    /// </summary>
    /// <param name="slot">The slot.</param>
    /// <param name="line">The line of its pattern.</param>
    public void PickSlotAt(int slot, int line)
    {
        ShowSlot(slot);
        PutStretch(StretchAt(line));
    }

    /// <summary>The stretch of the open slot that has a line in it, or nothing.</summary>
    private LineLoop? StretchAt(int line) =>
        Tracker.Song.RepeatAt(Slot).Lines().FirstOrDefault(one => line >= one.From && line <= one.To);

    /// <summary>Picks lines of the open slot.</summary>
    private void PutStretch(LineLoop? wanted)
    {
        _stretchOn = Slot;
        Stretch = wanted;
    }

    /// <summary>Sets how many times the open slot plays its pattern.</summary>
    /// <param name="times">How many times.</param>
    [RelayCommand]
    private void RepeatPattern(int times)
    {
        Tracker.RepeatSlot(Slot, times);
        Refresh();
    }

    /// <summary>Makes the picked lines go round on each pass of the open slot.</summary>
    /// <param name="times">How many times.</param>
    [RelayCommand]
    private void RepeatLines(int times)
    {
        if (Stretch is not { } picked) return;

        Tracker.LoopLines(Slot, picked.From, picked.To, times);
        Refresh();
    }

    /// <summary>Lets the picked lines play once again.</summary>
    [RelayCommand]
    private void StopRepeatingLines()
    {
        if (Stretch is not { } picked) return;

        Tracker.UnloopLines(Slot, picked.From, picked.To);
        Refresh();
    }

    /// <summary>Puts the open slot back to playing its pattern once, straight through.</summary>
    [RelayCommand]
    private void ClearRepeats()
    {
        Tracker.ClearRepeats(Slot);
        Refresh();
    }

    /// <summary>Opens a slot of the order on the roll, on the track you are on.</summary>
    /// <param name="slot">The slot.</param>
    public void ShowSlot(int slot) => Show(Track, Tracker.Song.LineOf(slot, 0));

    /// <summary>
    /// Makes changes to the notes on the roll, as one step of undo.
    /// </summary>
    /// <param name="what">What it is, as the undo step is called.</param>
    /// <param name="changes">The changes.</param>
    /// <param name="gathered">Whether it belongs to the step before it.</param>
    /// <param name="picked">Notes that stay picked where nothing happens to them, beside the ones put down.</param>
    /// <returns>Whether there was room for it.</returns>
    public bool Apply(string what, IReadOnlyList<RollChange> changes, bool gathered = false,
                      IReadOnlyList<RollNote>? picked = null)
    {
        if (Shown is not { } pattern || changes.Count == 0 || IsAudio) return false;

        var made = changes.Select(change => change.To is { Instrument: TrackerCell.NoInstrument } to
            ? change with { To = to with { Instrument = Tracker.Song.GetTrackInstrument(Track) } }
            : change).ToList();

        int columns = _roll.ColumnsFor(pattern, Track, made);

        if (columns < 0)
        {
            Tracker.Status = "No room there: a track plays " + Song.MaxNoteColumns + " notes at once at the most";

            return false;
        }

        IReadOnlyList<RollNote> put = Array.Empty<RollNote>();

        Tracker.WriteNotes(pattern, what, columns, () =>
        {
            put = _roll.Change(pattern, Track, made);

            foreach (var note in put)
                if (note.End == pattern.Lines && !made.Any(change => change.To is { Open: true } to && note.SamePlace(to)))
                    _edit.Close(Tracker.Song, Slot, Track, note.Column);
        }, gathered);

        Selected = put.Concat((picked ?? Array.Empty<RollNote>())
            .Where(note => !changes.Any(change => change.Was is { } was && was.SamePlace(note)))).ToList();
        Refresh();

        if (Selected.Count > 0) Tracker.Status = Selected.Count == 1 ? Said(Selected[0]) : Counted(Selected.Count, "note");

        return true;
    }

    /// <summary>Puts a new note on the roll.</summary>
    /// <remarks>
    /// Its loudness is written with it rather than left blank, since a blank one means whatever
    /// the column played last and a note drawn on a roll shows no column. Full, or what a typed
    /// note is set to have; blank where velocity is not written into the pattern at all.
    /// </remarks>
    /// <param name="line">Where it starts.</param>
    /// <param name="length">How many lines it is held.</param>
    /// <param name="key">Which key.</param>
    /// <returns>Whether there was room for it.</returns>
    public bool Draw(int line, int length, Note key)
    {
        int volume = Tracker.IgnoreVelocity ? TrackerCell.NoVolume
            : Tracker.TypedVelocity ? TrackerViewModel.TypedLevel
            : TrackerCell.MaxVolume;

        UsualLength = Math.Max(1, length);

        return Apply("a note", new[]
        {
            new RollChange(null, new RollNote(line, length, 0, TrackerCell.Empty with { Note = key },
                TrackerCell.NoInstrument, volume, false))
        });
    }

    /// <summary>Turns notes into other notes: moved, stretched, or copied where they came from stays.</summary>
    /// <param name="from">The notes as they are.</param>
    /// <param name="to">The notes as they should be, in the same order.</param>
    /// <param name="copy">Whether the first stay.</param>
    /// <returns>Whether there was room for it.</returns>
    public bool Change(IReadOnlyList<RollNote> from, IReadOnlyList<RollNote> to, bool copy = false)
    {
        if (from.SequenceEqual(to)) return true;

        if (to.Count == 1 && to[0].Length != from[0].Length) UsualLength = to[0].Length;

        return Apply(copy ? "copying notes" : "moving notes",
            from.Zip(to, (was, now) => new RollChange(copy ? null : was, now)).ToList());
    }

    /// <summary>Moves the picked notes along and up, as the arrow keys do.</summary>
    /// <param name="steps">How many steps of the grid along.</param>
    /// <param name="keys">How many keys up.</param>
    public void Nudge(int steps, int keys)
    {
        if (HasSelected) Change(Selected, _drag.Shifted(Selected, steps * Step, keys, Lines));
    }

    /// <summary>Moves the picked notes a little earlier or later, off the grid.</summary>
    /// <param name="by">How far, in lines.</param>
    public void Drift(double by)
    {
        if (HasSelected) Change(Selected, _drag.Carried(Selected, by, 0, Lines));
    }

    /// <summary>Whether any picked note has a command.</summary>
    public bool HasCommand => Selected.Any(note => !note.Cell.Effect.IsNone);

    /// <summary>
    /// Asks for a command and gives it to the picked notes, opening on the one the first of them has.
    /// </summary>
    [RelayCommand]
    private async System.Threading.Tasks.Task EditCommand()
    {
        if (!HasSelected || !Tracker.Features.CommandEditor) return;

        if (await Views.CommandDialog.AskAsync(Selected[0].Cell.Effect, Counted(Selected.Count, "note"), held: true) is { } command)
            SetCommand(command);
    }

    /// <summary>
    /// Gives the picked notes a command, as one step of undo.
    /// </summary>
    /// <remarks>
    /// One that acts on its own line only is done for as long as the note is held, since a note
    /// here is one thing however many lines it is. A volume is the note's own velocity, and a tempo
    /// goes into the song's.
    /// </remarks>
    /// <param name="command">The command, or none to take it off.</param>
    public void SetCommand(TrackerCommand command)
    {
        if (!HasSelected) return;

        if (command.Command == TrackerCommand.Tempo)
        {
            Tracker.StepTempo(InSong(Selected.Min(note => note.Line)), command.Parameter);

            return;
        }

        if (command.Command == TrackerCommand.SetVolume)
        {
            Level(Selected, command.Parameter);

            return;
        }

        var changes = Selected
            .Select(note => new RollChange(note, note with { Cell = note.Cell with { Effect = command }, Lasts = command.IsPerLine }))
            .Where(change => change.Was != change.To).ToList();

        Shape("a command on notes", changes, "Nothing changed");
    }

    /// <summary>Takes the commands off the picked notes.</summary>
    [RelayCommand]
    private void TakeCommandOff() => SetCommand(TrackerCommand.None);

    /// <summary>Takes notes off the roll.</summary>
    /// <param name="these">The notes.</param>
    public void Delete(IReadOnlyList<RollNote> these)
    {
        if (these.Count == 0) return;

        Apply("deleting notes", these.Select(note => new RollChange(note, null)).ToList());

        Tracker.Status = "Deleted " + Counted(these.Count, "note");
    }

    /// <summary>Picks every note in the open block, or on the whole roll where none is open.</summary>
    public void SelectAll() => Selected = Open is { } block
        ? Notes.Where(note => note.Line >= block.Line && note.Line < block.End).ToList()
        : Notes;

    /// <summary>Keeps a copy of the picked notes for pasting.</summary>
    public void CopyNotes()
    {
        if (!HasSelected) return;

        _notesKept = Selected;
        Tracker.Status = "Copied " + Counted(_notesKept.Count, "note");
    }

    /// <summary>Copies the picked notes and takes them out.</summary>
    public void CutNotes()
    {
        CopyNotes();
        Delete(Selected);
    }

    /// <summary>Puts the copied notes down at the marker, or on the roll's first line without one.</summary>
    public void PasteNotes() => PutNotes("pasting notes", _notesKept, Math.Max(0, RollMarker));

    /// <summary>Repeats the picked notes right after themselves, on the next whole step.</summary>
    public void RepeatNotes()
    {
        if (!HasSelected) return;

        int first = Selected.Min(note => note.Line), span = Selected.Max(note => note.End) - first;
        int beat = Math.Max(Step, 1);

        PutNotes("repeating notes", Selected, first + (span + beat - 1) / beat * beat);
    }

    /// <summary>Puts copies of notes down from a line on, leaving out what falls past the end.</summary>
    private void PutNotes(string what, IReadOnlyList<RollNote> these, int line)
    {
        if (these.Count == 0) return;

        int first = these.Min(note => note.Line);
        var put = these.Select(note => note with { Line = note.Line - first + line, Open = false })
            .Where(note => note.Line < Lines).Select(note => new RollChange(null, note)).ToList();

        if (put.Count == 0)
        {
            Tracker.Status = "No room there: that is past the end of the pattern";

            return;
        }

        Apply(what, put);
    }

    /// <summary>Does what a command comes to, or says why it comes to nothing.</summary>
    private void Shape(string what, IReadOnlyList<RollChange> changes, string nothing)
    {
        if (changes.Count == 0) Tracker.Status = nothing;
        else Apply(what, changes, picked: Selected);
    }

    /// <summary>What a command is about: the picked notes, or every note shown where none is picked.</summary>
    private IReadOnlyList<RollNote> Meant => HasSelected ? Selected : Notes;

    /// <summary>Puts the starts of the picked notes on the grid, or of every note where none is picked.</summary>
    [RelayCommand]
    private void Quantize() =>
        Shape("quantizing notes", _shape.Quantized(Meant, Step, Lines), "Every note is on the grid already");

    /// <summary>Holds the picked notes longer or shorter.</summary>
    /// <param name="steps">How many steps of the grid longer, negative for shorter.</param>
    public void Lengthen(int steps)
    {
        if (HasSelected) Shape("a note's length", _shape.Longer(Selected, steps * Step, Lines), "No longer and no shorter than that");
    }

    /// <summary>Holds each picked note until the next, or every note where none is picked.</summary>
    public void Legato() => Shape("legato", _shape.Legato(Meant), "Every note already reaches the next");

    /// <summary>Cuts the picked notes in two at the marker, or every note that crosses it where none is picked.</summary>
    public void SplitNotes() =>
        Shape("splitting notes", _shape.Split(Meant, RollMarker), "No note crosses the marker");

    /// <summary>Makes the picked notes on each key into one.</summary>
    public void JoinNotes() =>
        Shape("joining notes", _shape.Joined(Selected), "Pick two or more notes on the same key to join them");

    /// <summary>Sets how loud notes are, one turn of a wheel being one step of undo.</summary>
    /// <param name="these">The notes.</param>
    /// <param name="volume">The volume column's own number, held to what it can be.</param>
    public void Level(IReadOnlyList<RollNote> these, int volume)
    {
        int wanted = Math.Clamp(volume, 0, TrackerCell.MaxVolume);

        Levels(these, these.Select(note => new RollChange(note, note with { Volume = wanted })).ToList());
    }

    /// <summary>Makes notes louder by the same amount, so the differences between them stay.</summary>
    /// <param name="these">The notes.</param>
    /// <param name="by">How much, negative for softer.</param>
    public void Louder(IReadOnlyList<RollNote> these, int by)
    {
        var changes = _shape.Louder(these, by);

        if (changes.Count > 0) Levels(these, changes);
    }

    /// <summary>Writes loudnesses, gathered with the ones just before where they are the same notes'.</summary>
    private void Levels(IReadOnlyList<RollNote> these, IReadOnlyList<RollChange> changes)
    {
        bool gathered = _since.Elapsed - _levelled < SameTurn && Tracker.History.NextUndo == LevelStep
                        && ReferenceEquals(Tracker.History.UndoIsAbout, Shown) && _levelledNotes.Count == these.Count
                        && these.All(note => _levelledNotes.Any(note.SamePlace));

        Apply(LevelStep, changes, gathered, these);

        _levelled = _since.Elapsed;
        _levelledNotes = these;
    }

    /// <summary>A note said in words, for the status bar.</summary>
    private static string Said(RollNote note)
    {
        string held = note.Note + " on line " + note.Line.ToString("00", CultureInfo.InvariantCulture) + ", " +
                      Counted(note.Length, "line");

        return note.Open ? held + ", held past the end of the pattern until the next note in its column" : held;
    }

    /// <summary>A number of things, in words.</summary>
    private static string Counted(int count, string thing) =>
        count.ToString(CultureInfo.InvariantCulture) + " " + thing + (count == 1 ? "" : "s");

    /// <summary>
    /// Sounds a key while a hand is on the roll, letting go of the one before it.
    /// </summary>
    /// <remarks>
    /// On the track being edited, through the road every key takes, so the port on the track's
    /// MIDI out hears it too and it is heard through the track's own chain and fader.
    /// </remarks>
    /// <param name="key">The key.</param>
    /// <param name="volume">How loud, or <see cref="TrackerCell.NoVolume"/>.</param>
    public void Strike(Note key, int volume = TrackerCell.NoVolume)
    {
        if (_sounding == key) return;

        LetGo();

        Tracker.Plays.Press(MidiRouter.TheHand, key, volume);
        _sounding = key;
    }

    /// <summary>Lets go of the key the roll is sounding.</summary>
    public void LetGo()
    {
        if (_sounding is not { } key) return;

        _sounding = null;
        Tracker.Plays.Let(MidiRouter.TheHand, key);
    }

    /// <summary>
    /// Does something to the order with the slot open here as the one it is about.
    /// </summary>
    /// <remarks>
    /// The tracker's order commands are about the slot the tracker is on, which follows the song
    /// while it plays and is then not the one under the pointer here.
    /// </remarks>
    private void OnSlot(System.Windows.Input.ICommand command, object? about = null)
    {
        Tracker.OrderIndex = Slot;
        command.Execute(about);
        Slot = Math.Max(0, Tracker.OrderIndex);
        Refresh();
    }

    /// <summary>An empty pattern at the end of the song.</summary>
    [RelayCommand]
    private void AddSlot() => OnSlot(Tracker.AddPatternCommand);

    /// <summary>A copy of the open pattern right after it.</summary>
    [RelayCommand]
    private void CopySlot() => OnSlot(Tracker.CopyPatternCommand);

    /// <summary>Takes the open pattern's place in the song out of it.</summary>
    [RelayCommand]
    private void RemoveSlot() => OnSlot(Tracker.RemoveOrderEntryCommand);

    /// <summary>Plays the open pattern again right after itself, without making a copy of it.</summary>
    /// <param name="times">How many times more.</param>
    [RelayCommand]
    private void PlayAgain(int times) => OnSlot(Tracker.RepeatPatternCommand, times);

    /// <summary>Has another of the song's patterns play in the place of the open one.</summary>
    /// <param name="pattern">Which pattern.</param>
    [RelayCommand]
    private void PlayPattern(int pattern) => OnSlot(Tracker.PlayPatternCommand, pattern);

    /// <summary>Takes every note out of the open pattern.</summary>
    [RelayCommand]
    private void EmptyPattern() => OnSlot(Tracker.ClearPatternCommand);

    /// <summary>Has the song go on to the next pattern after the lines picked over the roll.</summary>
    [RelayCommand]
    private void EndAfterLines()
    {
        if (Stretch is not { } picked) return;

        Tracker.EndSlot(Slot, picked.To);
        Refresh();
    }

    /// <summary>Lets the open pattern play to its end again.</summary>
    [RelayCommand]
    private void PlayToTheEnd()
    {
        Tracker.EndSlot(Slot, -1);
        Refresh();
    }

    /// <summary>The last line the open pattern plays here, or below nought for all of them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EndsEarly))]
    private int lastLine = -1;

    /// <summary>Whether the open pattern stops here before its end.</summary>
    public bool EndsEarly => LastLine >= 0;

    /// <summary>Moves a pattern along the song, with everything in it.</summary>
    /// <param name="from">The slot it is in.</param>
    /// <param name="to">The slot it goes to.</param>
    public void MoveSlot(int from, int to)
    {
        Tracker.MoveOrderEntry(from, to);
        Slot = to;
        Refresh();
    }

    /// <summary>Whether the track you are on is an audio track, which has a waveform where the others have notes.</summary>
    public bool IsAudio => Tracker.Song.IsAudio(Track);

    /// <summary>Which tracks are audio tracks.</summary>
    [ObservableProperty] private IReadOnlyList<bool> audioTracks = Array.Empty<bool>();

    /// <summary>The recordings that can be put in the song.</summary>
    public TakeFilter Recordings { get; }

    /// <summary>Whether they are listed beside the tracks.</summary>
    [ObservableProperty] private bool showsRecordings;

    /// <summary>The audio block open under the tracks, or nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasClip))]
    [NotifyPropertyChangedFor(nameof(ClipName))]
    [NotifyPropertyChangedFor(nameof(ClipLevel))]
    [NotifyPropertyChangedFor(nameof(ClipPitch))]
    [NotifyPropertyChangedFor(nameof(ClipFadeIn))]
    [NotifyPropertyChangedFor(nameof(ClipFadeOut))]
    [NotifyPropertyChangedFor(nameof(ClipFits))]
    [NotifyPropertyChangedFor(nameof(ClipTempo))]
    private LaneBlock? clip;

    /// <summary>Whether one is open.</summary>
    public bool HasClip => Clip is not null;

    /// <summary>What the open block plays, or what to do where there is none.</summary>
    public string ClipName => Clip?.Audio?.Name ?? "Double click an audio track to put a recording on it, or drag one from Recordings";

    /// <summary>Where the song has got to in the open block, or below nought.</summary>
    public int ClipLine => Clip is { } open && SongLine >= open.Block.Start && SongLine < open.Block.End ? SongLine - open.Block.Start : -1;

    /// <summary>How loud the open block is, in decibels.</summary>
    public double ClipLevel
    {
        get => _gain.ToDecibels(Clip?.Audio?.Clip.Gain ?? 1);
        set => Shape("an audio block's level", ClipLevel, value, (one, to) => one with { Gain = _gain.ToAmplitude(to) });
    }

    /// <summary>How far off its own pitch it is, in semitones.</summary>
    public double ClipPitch
    {
        get => Clip?.Audio?.Clip.Semitones ?? 0;
        set => Shape("an audio block's pitch", ClipPitch, value, (one, to) => one with { Semitones = to });
    }

    /// <summary>How long it takes to come up, in seconds.</summary>
    public double ClipFadeIn
    {
        get => Clip?.Audio?.Clip.FadeIn ?? 0;
        set => Shape("an audio block's fade in", ClipFadeIn, value, (one, to) => one with { FadeIn = to });
    }

    /// <summary>How long it takes to go down at its end, in seconds.</summary>
    public double ClipFadeOut
    {
        get => Clip?.Audio?.Clip.FadeOut ?? 0;
        set => Shape("an audio block's fade out", ClipFadeOut, value, (one, to) => one with { FadeOut = to });
    }

    /// <summary>Whether the open block follows the song's tempo.</summary>
    /// <remarks>
    /// Its own tempo is looked for as it is switched on. A recording with no beat in it gets the
    /// song's, so it sounds as it did and follows from there.
    /// </remarks>
    public bool ClipFits
    {
        get => Clip?.Audio?.Clip.Fits == true;
        set
        {
            if (Clip?.Audio is not { } audio || value == audio.Clip.Fits) return;

            if (!value)
            {
                Fit(0, gathered: false);
                Tracker.Status = "'" + audio.Name + "' plays at its own speed";

                return;
            }

            if (audio.Picture is not { } picture)
            {
                Tracker.Status = "'" + audio.Name + "' has not been read yet, or its file is not there";
                OnPropertyChanged();

                return;
            }

            double found = _tempos.Find(picture.Peaks, picture.Seconds, Tracker.Song.Bpm);

            Fit(found > 0 ? found : Tracker.Song.Bpm, gathered: false);
            Tracker.Status = found > 0
                ? "'" + audio.Name + "' is " + found.ToString("0.##", CultureInfo.InvariantCulture) + " BPM and follows the song's tempo now"
                : "No steady beat found in '" + audio.Name + "': type its tempo if you know it";
        }
    }

    /// <summary>The tempo of the recording itself, in beats a minute. The song's, for a block at its own speed.</summary>
    public double ClipTempo
    {
        get => Clip?.Audio?.Clip is { Fits: true } fitted ? 60 / (fitted.Line * Tracker.Song.LinesPerBeat) : Tracker.Song.Bpm;
        set
        {
            if (ClipFits && double.IsFinite(value) && Math.Abs(value - ClipTempo) >= 0.005)
                Fit(Math.Clamp(value, TrackerTiming.MinBpm, TrackerTiming.MaxBpm), gathered: true);
        }
    }

    /// <summary>
    /// Fits the open block to the tempo, or lets it have its own speed. It goes on playing the same
    /// piece of the recording, so the block gets longer or shorter, up to the next one on its track.
    /// </summary>
    /// <param name="tempo">The tempo of the recording, or nought for its own speed.</param>
    /// <param name="gathered">Whether it belongs to the step before it.</param>
    private void Fit(double tempo, bool gathered)
    {
        if (Clip is not { Audio: { } audio } open) return;

        double line = audio.SecondsPerLine;
        var was = audio.Clip.From(0, line);
        var now = was with { Line = tempo > 0 ? 60 / (tempo * Tracker.Song.LinesPerBeat) : 0 };
        double plays = Math.Min(open.Block.Length * was.PerLine(line), (audio.Picture?.Seconds ?? double.MaxValue) - was.Skip);
        double lines = plays / now.PerLine(line);
        int length = plays <= 0 ? open.Block.Length : Math.Max(1, (int)(now.Fits ? Math.Round(lines) : Math.Ceiling(lines - 1e-6)));

        foreach (var other in Blocks)
            if (other.Block.Track == open.Block.Track && other.Block.Start >= open.Block.End)
                length = Math.Min(length, other.Block.Start - open.Block.Start);

        Tracker.Arrange("fitting audio to the tempo", song =>
        {
            var block = _edit.Resize(song, open.Block, length);

            _edit.Lay(song, block, now);
            Picked = new[] { block };
        }, gathered);
        Refresh();
    }

    /// <summary>Changes one setting of the open block, a turn of a wheel being one step of undo.</summary>
    /// <remarks>A value that reads the same is no change: a field writes back what it was given.</remarks>
    private void Shape(string what, double was, double wanted, Func<AudioClip, double, AudioClip> to)
    {
        if (Clip is not { Audio: { } audio } open || !double.IsFinite(wanted) || Math.Abs(was - wanted) < 1e-6) return;

        Tracker.Arrange(what, song => _edit.Lay(song, open.Block, to(audio.Clip.From(0, audio.SecondsPerLine), wanted)), gathered: true);
        Refresh();
    }

    /// <summary>Puts a recording on an audio track, as long as it lasts, up to the next whole line.</summary>
    /// <param name="track">The track, which has to be an audio track.</param>
    /// <param name="recording">The recording.</param>
    /// <param name="line">The line of the song it starts on.</param>
    public void PutRecording(int track, Recording recording, int line)
    {
        if (!Tracker.Song.IsAudio(track))
        {
            Tracker.Status = "Recordings go on an audio track: add one with + Audio";

            return;
        }

        var block = new SongBlock(track, Math.Max(0, line), LinesOf(recording));

        Arrange("putting a recording in the song", song =>
        {
            _edit.Lay(song, block, new AudioClip(recording.FilePath));

            return new[] { block };
        });

        Tracker.Status = "Put '" + recording.Name + "' on " + Named(track);
    }

    /// <summary>How many lines a recording lasts at the song's tempo.</summary>
    /// <param name="recording">The recording.</param>
    public int LinesOf(Recording recording) =>
        Math.Max(1, (int)Math.Ceiling(recording.DurationMs / 1000.0 / Tracker.Song.Timing.SecondsPerLine - 1e-6));

    /// <summary>Moves where an audio block starts; what is left of it sounds where it did.</summary>
    /// <param name="block">The block.</param>
    /// <param name="start">The line it is to start on.</param>
    public void TrimBlock(SongBlock block, int start)
    {
        if (start != block.Start) Arrange("where a block starts", song => new[] { _edit.Trim(song, block, start) });
    }

    /// <summary>Draws a recording that was edited again.</summary>
    /// <param name="filePath">The recording.</param>
    public void Redraw(string filePath)
    {
        _pictures.Forget(_paths.Full(filePath));
        Ask();
    }

    /// <summary>One more audio track at the end.</summary>
    [RelayCommand]
    private void AddAudioTrack()
    {
        Tracker.AddAudioTrack();
        Refresh();
        TrackAdded?.Invoke();
    }

    /// <summary>A track was added at the end, by either of the two buttons.</summary>
    public event Action? TrackAdded;

    /// <summary>One more track at the end.</summary>
    [RelayCommand]
    private void AddTrack()
    {
        Tracker.TrackCount++;
        TrackAdded?.Invoke();
    }

    /// <summary>Puts an instrument on a track, new to the song.</summary>
    /// <param name="track">The track.</param>
    /// <param name="choice">What.</param>
    public void Give(int track, InstrumentChoice choice)
    {
        Tracker.PickTrack(track);
        Tracker.PickedMachine = choice;
        Tracker.AddInstrumentCommand.Execute(null);
    }
}
