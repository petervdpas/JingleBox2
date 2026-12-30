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
- The arrow keys move what is picked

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

A pattern can be in the song twice. Moving or copying a block changes only the place you
are working in. Changing notes on the roll changes that pattern everywhere it plays.

## The tracks

Click the name on a track to choose what plays it, or to take the track out. `M` and `S`
are the mute and the solo from the mixer, and so is the level beside them. What the track
goes through folds open at the bottom of the page.

## The notes

The picked block opens underneath, with the rest of its pattern darker.

- Double click an empty place for a note, and drag on to say how long it is
- Drag a note to move it, with `Ctrl` for a copy, and its right end for its length
- Double click or right click a note to take it out
- Drag over an empty place to pick several
- The arrow keys move the picked notes, and `Shift` with up or down is an octave
- `Ctrl+A`, `C`, `X`, `V` and `D` do for notes what they do for blocks

Draw above the roll, or `B`, makes a single press on an empty place put a note down. Snap is
the step all of it goes by. The stems at the bottom are the velocities: drag one up or
down, and the picked ones go with it.

## What the pattern makes of it

A note's length is written in the pattern as a note off. Notes that sound together each
need a note column of their own, so a track gets wider on TRACKER when you draw a chord.
Eight at once is the most a track can play, and two notes on the same key cannot overlap.

A note held to the end of a pattern is stopped on the first line of the next one. Where
that next pattern also plays somewhere else it is left alone: the note is then drawn
without a right side, and sounds until the next note in its column.

Automation stays on its lines when a block moves.

An instrument set to sustain does not stop when the next note comes, so its notes can be
heard for longer than they are drawn.
