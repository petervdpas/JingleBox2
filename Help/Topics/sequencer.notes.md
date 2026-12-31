# The sequencer

The same song as TRACKER, as blocks of notes along a ruler of bars.

This is not a second song. The tracks, the instruments, the patterns and the order are
the ones on TRACKER, so a part begun on one page can be carried on with on the other,
and undo goes back through both.

## Blocks

- Drag a block to move it, to another bar or to another track
- Hold `Ctrl` while you drag to leave a copy where it came from
- `Ctrl+D` repeats what is picked right after itself, and again each time you press it
- Drag the right end of a block to make it longer or shorter
- Double click an empty place for a new block, and drag on to say how long it is
- Drag over an empty place to pick several, or `Ctrl` click them one by one
- `Ctrl+C`, `Ctrl+X` and `Ctrl+V` copy, cut and paste, and a paste goes to the marker on
  the track you are on
- `Ctrl+E` splits what is picked at the marker, `Delete` takes it out
- The arrow keys move what is picked, and `Shift` with up or down moves its notes an octave

Blocks go by the bar, and by the beat once you zoom in. `Ctrl` and the wheel zooms, and
so do the two buttons over the tracks. Put a block past the end and the song gets longer.

A block put on top of another one replaces what was under it. On another track it plays
that track's instrument.

## The ruler

Click the bars to put the marker there: play starts from it, and a song that is playing
goes there at once. Drag along the bars to loop the patterns you pass. Right click to
clear the loop.

The cells under the bars are the patterns the song is made of. Drag one to move that
whole stretch of the song, every track with it, and drag its right end to change how
long it is.

Right click one to play it again after itself, to put another pattern in its place, or to empty
it.

A pattern can be in the song twice. Moving or copying a block changes only the place you
are working in. Changing notes on the roll changes that pattern everywhere it plays.

## Repeats

A part can play several times before the song goes on.

- For a whole pattern, right click its cell under the bars and choose **Repeat the pattern**
- For a few bars, drag over them in the bars above the notes, then right click and choose
  **Repeat these bars**. It goes by the beat, and every track repeats
- **Stop repeating these bars** on the same menu lets them play once again

What repeats has a coloured band with how many times it plays. Right click the band to change
that. The song is not drawn longer for it: the song goes back over the band each time.

**Go on to the next pattern after these bars** leaves out the rest of the pattern in this place.
What is left out is darker, and **Play it to the end** brings it back.

These are the repeats of the order list on TRACKER, so both pages show the same. They belong to
one place in the song, and the same pattern somewhere else plays on as it did.

## The tempo

The line under the bars is the song's tempo, with a number at every point.

- Take hold of the line anywhere and drag it. That puts a point there
- Drag a point up or down for its tempo, and sideways for its place
- Double click or right click a point to take it out

Between two points the song speeds up or slows down gradually. For a jump, put two points close
together. With no points the song plays at its BPM.

It is the same tempo as the Tempo lane on MIXER and a `T` typed on TRACKER, so a change in one is
in all of them.

## The tracks

Click the name on a track for its menu. The lines at the top open the machine or plugin it plays
and every effect after it. Below them you choose what plays the track, or take it out. `M` and `S`
are the mute and the solo from the mixer, and so is the level beside them. What the track
goes through folds open at the bottom of the page.

## Playing with the letters

The letters are a keyboard here as they are on TRACKER, and play the track you are on. `Z` is
the C of the octave, `S` and `D` the black keys after it, and the row from `Q` is the octave over
that. `Ctrl+]` and `Ctrl+[`, or `*` and `/` on the number pad, go an octave up and down.

With record on, what you play is written as well, like notes from a MIDI keyboard.

## The notes

The picked block opens underneath, with the rest of its pattern darker.

Three tools above the roll say what a press does.

- Select, `Shift+V`: press a note to pick it and drag to move it, or drag over an empty place to
  pick several. The drag can start past the end of the pattern as well
- Draw, `Shift+B`: the same on a note, and a press on an empty place puts one down, dragged on for
  its length
- Erase, `Shift+E`: takes out every note you drag over

With Select or Draw in the hand:

- `Shift` with a click picks one more note, or lets go of one that is picked. `Shift` with a
  drag over an empty place picks several, also while drawing
- `Ctrl` while you drag notes leaves a copy where they were
- `Shift` while you drag goes off the grid, for a note a little early or late. It works on the
  ends of a note too
- Either end of a note stretches it, and every picked note with it
- Double click an empty place for a note, or a note to take it out
- Right click for the menu. It also puts the marker there, which is where Paste and Split work

What is picked follows the keys:

- Arrow keys move it, and `Shift` with up or down is an octave
- `Shift` with left or right makes it shorter or longer
- `Alt` with left or right moves it a little off the grid
- `Ctrl` with up or down makes it louder or softer
- `Ctrl+A`, `C`, `X`, `V` and `D` do for notes what they do for blocks
- `Ctrl+E` splits at the marker, and `Ctrl+J` joins picked notes on the same key
- `Esc` lets go of everything and takes Select

Snap is the step all of it goes by. Quantize, or `Shift+Q`, puts notes on that grid, and `Shift+L` holds
each note until the next one starts. Both take every note where none is picked.

The stems at the bottom are the velocities: drag one up or down, and the picked ones go with
it by the same amount.

## Commands on notes

Right click a note and choose **Command...** for what a tracker can do to it: a roll, an
arpeggio, a slide from the note before, a cut, a pan. It goes on every picked note, and its name
is written on them. A roll shows a line at every hit.

A roll or an arpeggio lasts as long as the note does, and grows with it when you stretch it.
**Take the command off** removes it. On TRACKER the same commands stand as letters and digits.

## Audio tracks

A track holds either notes or recordings, never both. + Audio adds one for recordings, at the
bottom. Put a recording on it by double clicking an empty place, by right clicking and choosing
Put a recording here, or by dragging one from the Recordings list.

A recording is a block like any other: move it, copy it, split it, repeat it. Drag either end
to trim it. The recording's own file is never changed.

Click a block to see its waveform underneath, with four settings that are that block's alone:
level, pitch, fade in and fade out.

A recording keeps its own speed until you say otherwise. A higher pitch then also plays
faster, so the recording ends sooner, and a change of the song's tempo does nothing to it.

Fit to tempo makes a block follow the song's tempo, a tempo that moves along the way included.
Its pitch stays what it was, and Pitch then changes only the pitch. The recording's own tempo is
looked for as you switch it on, and the block gets as many lines as the recording needs, up to
the next block on the track. If the tempo was not found right, correct it under Recorded at:
half or twice of what it is can be the same rhythm. Speech and other sounds without a steady
beat get the song's own tempo, so they sound as they did and follow from there.

It works best on a loop that starts on the beat. The further the two tempos are apart, the more
you can hear of it, in held notes and voices before drums.

The recording is an instrument of the song as well: it is in the list on TRACKER with a number,
once however many blocks play it. Type notes with that number on a track for notes and they play
it too. Put another recording in the instrument and its blocks play that one. What you set on the
instrument is for those notes; level, pitch and fades of a block stay the block's own.

On TRACKER the track shows that number and the name on the line where the block starts, and takes
no notes. Its level, effects, mute and solo are on MIXER like those of every other track.
Packing a song puts these recordings in with it.

## What the pattern makes of it

A note with a delay in the pattern is drawn where it sounds, a little past its line, and
keeps that when you move it. Quantize takes the delay off. The delay column itself is on
TRACKER, under the right click menu of a track.

A note's length is written in the pattern as a note off. Notes that sound together each
need a note column of their own, so a track gets wider on TRACKER when you draw a chord.
Eight at once is the most a track can play, and two notes on the same key cannot overlap.

A note held to the end of a pattern is stopped on the first line of the next one. Where
that next pattern also plays somewhere else it is left alone: the note is then drawn
without a right side, and sounds until the next note in its column.

Automation stays on its lines when a block moves.

An instrument set to sustain does not stop when the next note comes, so its notes can be
heard for longer than they are drawn.
