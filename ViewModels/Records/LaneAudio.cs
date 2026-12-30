using JingleBox2.Audio.Records;
using JingleBox2.Tracker.Records;

namespace JingleBox2.ViewModels.Records;

/// <summary>What an audio block plays, as it is drawn.</summary>
/// <param name="Name">What the recording is called.</param>
/// <param name="Clip">What it plays and how.</param>
/// <param name="Picture">The recording's picture, or nothing until it has been read.</param>
/// <param name="SecondsPerLine">How long a line lasts, which is how much of the recording goes in one.</param>
public sealed record LaneAudio(string Name, AudioClip Clip, WavePicture? Picture, double SecondsPerLine);
