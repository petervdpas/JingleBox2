# JingleBox2 privacy policy

Last changed: 30 December 2026

JingleBox2 keeps everything you make with it on your own computer. There is no account, no advertising, no analytics and no telemetry. The author receives nothing from the application: not your recordings, not your settings, not your crash reports.

This policy covers JingleBox2 itself, on Windows and on Linux, as published at <https://github.com/petervdpas/JingleBox2>.

## Sound from your microphone and other inputs

JingleBox2 records audio, so it can hear the input you choose: a microphone, a line input, or what another program or an output is playing.

- The input is open while the RECORD or MIXER page is showing, so that the level meter can move, and while you are recording. Sound read only for the meter is held in memory for a fraction of a second and is not written to disc.
- Sound is written to disc only when you press record.
- A recording can contain other people's voices. Whether you may record them, and what you do with the recording, is your responsibility.

## What is stored, why, and for how long

Everything is in one folder: `%APPDATA%\JingleBox2` on Windows, `~/.config/JingleBox2` on Linux. The files are not encrypted, and anybody who can read your user account's files can read them.

| Where | What it is and why it is kept | How long it stays |
| --- | --- | --- |
| `recordings/` | The takes you saved, so that pads and songs can play them | Until you delete them |
| `scratch/` | The take you just made and have not named yet | Until you save it, record the next one, or close the application. After a crash it is cleared at the next start |
| `edits/` | A working copy of a take while you edit it | While you edit. A copy left by a crash is cleared the next time you edit a take |
| `deleted/` | Takes you deleted, so that undo can bring them back | Until you delete the files yourself. Undo reaches only what you deleted since the application started |
| `songs/` | Your songs, and a copy named `(recovered)` of a song with unsaved work, kept in case of a crash | Songs until you delete them. The recovered copy goes when you save, or close the application normally |
| `rack/`, `instruments/`, `controllers/`, `templates/` | Your sound devices, presets, instruments and controller settings | Until you delete them |
| `config.json` and the other settings files | Your settings: pad names, the files and stream addresses the pads play, the names of your audio and MIDI devices, plugin folders | Until you delete them |
| `crashes/` | A report of a run that ended badly: the time, the version, your system, processor and memory, the plugins involved, and the last things the application did. It can contain file names and folder paths | Until you delete them |
| `startup.log` | Short notes about the application starting | Until you delete it |
| `jinglebox.log`, `jinglebox.log.old` | What the application is doing, for finding faults. **Off unless you switch it on.** It can contain file names, folder paths and device names | The file starts again at a few megabytes, and one older file is kept. Both go when you clear the log in SETTINGS |

Files you export, or a song you pack, are written where you choose and stay there. A packed song contains the recordings it uses.

## What leaves your computer

JingleBox2 never uploads your recordings, songs, settings, logs or crash reports. It uses the network for these things only:

- **Looking for a new release.** Once at each start, the application asks GitHub which release is the newest. GitHub sees your IP address and the name JingleBox2, as with any web request, and nothing else is sent. This is on by default; you can switch it off, see below. GitHub's handling of the request is covered by the [GitHub Privacy Statement](https://docs.github.com/site-policy/privacy-policies/github-privacy-statement).
- **Internet streams.** When a pad plays a stream address you gave it, the application connects to that server. The server sees your IP address and the request.
- **Ableton Link.** Off unless you choose it as the clock. While it is on, the application exchanges tempo and beat timing, and play and stop if you share them, with other Link programs on your local network. No audio is sent.
- **Links you click.** These open in your own web browser.

**Plugins are other people's programs.** A VST3 or CLAP plugin you install runs with your user account's rights and may store data or use the network on its own. Its maker's privacy policy applies to it, not this one.

## Sharing

The author does not collect, sell or share your data, because the author does not have it. It reaches somebody else only when you hand it over, for example by sending a packed song or by attaching a log or a crash report to an issue. Issues on GitHub are public, so read a log or a report before you attach it.

## Your controls

- **Recording:** choose the input on RECORD. Your operating system's privacy settings can also refuse microphone access.
- **The release check:** in SETTINGS, untick "Look for a new release when JingleBox2 starts".
- **The log:** in SETTINGS, untick "Write down what the app is doing", and clear the log there.
- **Deleting a take for good:** delete it on RECORD, then remove it from the `deleted` folder.
- **Deleting everything:** close JingleBox2 and delete the `JingleBox2` folder named above. Uninstalling the application does not remove that folder, so that a reinstall does not cost you your work.
- **A copy of your data:** the files are yours, in that folder. Copy them whenever you like.

## Changes and questions

Changes to this policy are published in this file, and its history is public in the repository. Questions can be asked at <https://github.com/petervdpas/JingleBox2/issues>.
