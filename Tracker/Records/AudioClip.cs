using System;

namespace JingleBox2.Tracker.Records;

/// <summary>What an audio block plays: which recording, from where in it, and how.</summary>
/// <remarks>
/// It plays at its own speed whatever the tempo is, and then a pitch other than its own is the
/// recording read faster or slower, so it is also shorter or longer. Or it is fitted to the
/// tempo, with <paramref name="Line"/> of it going in every line however long that lasts, and then
/// its pitch and its length have nothing to do with each other.
///
/// **A block is written into every pattern it lies in**, so one that goes on past the end of a
/// pattern is several of these that meet, and <see cref="Lead"/> is how many of its lines came
/// before this part. In lines and not in seconds, so the parts still meet after the tempo is changed.
/// </remarks>
/// <param name="File">The recording.</param>
/// <param name="Skip">How far into the recording the block starts, in seconds.</param>
/// <param name="Lead">How many lines of the block came before this part of it.</param>
/// <param name="Gain">How loud, one for as it was recorded.</param>
/// <param name="Semitones">How far off its own pitch.</param>
/// <param name="FadeIn">How long it takes to come up at the start of the block, in seconds.</param>
/// <param name="FadeOut">How long it takes to go down at the end of it, in seconds.</param>
/// <param name="Line">How much of the recording goes in one line, in seconds, or nought for one at its own speed.</param>
/// <param name="Instrument">The id of the song's instrument that is this recording: see <see cref="Interfaces.IBlockInstruments"/>.</param>
public sealed record AudioClip(string File, double Skip = 0, int Lead = 0, double Gain = 1, double Semitones = 0,
    double FadeIn = 0, double FadeOut = 0, double Line = 0, string Instrument = "")
{
    /// <summary>The loudest a block can be made, which is six decibels up, as far as a fader and a note together go.</summary>
    public const double MaxGain = 2;

    /// <summary>The furthest off its own pitch, either way.</summary>
    public const double MaxSemitones = 24;

    /// <summary>The longest a fade can be, in seconds.</summary>
    public const double MaxFade = 30;

    /// <summary>The most of a recording that goes in one line, in seconds.</summary>
    public const double MaxLine = 60;

    /// <summary>Whether it follows the tempo.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Fits => Line > 0;

    /// <summary>How much of the recording goes by in a line, in seconds.</summary>
    /// <param name="secondsPerLine">How long a line lasts.</param>
    public double PerLine(double secondsPerLine) => Fits ? Line : secondsPerLine * Speed;

    /// <summary>How fast the recording is read, one for as it was recorded.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double Speed => Math.Pow(2, Semitones / 12);

    /// <summary>Where in the recording this part is, so many of its own lines in, in seconds.</summary>
    /// <param name="lines">How many lines into this part.</param>
    /// <param name="secondsPerLine">How long a line lasts.</param>
    public double At(double lines, double secondsPerLine) => Skip + (Lead + lines) * PerLine(secondsPerLine);

    /// <summary>What is left of it from a line on, as a block of its own.</summary>
    /// <remarks>Its fade in belongs to the start it no longer has.</remarks>
    /// <param name="lines">How many lines into this part.</param>
    /// <param name="secondsPerLine">How long a line lasts.</param>
    public AudioClip From(int lines, double secondsPerLine) =>
        Lead + lines == 0 ? this : this with { Skip = At(lines, secondsPerLine), Lead = 0, FadeIn = 0 };

    /// <summary>Whether it is the same block going on where another part of it stopped.</summary>
    /// <param name="before">The part before it.</param>
    /// <param name="length">How many lines that part is.</param>
    public bool Continues(AudioClip before, int length) => this == before with { Lead = before.Lead + length };

    /// <summary>The same with every number held to what it can be.</summary>
    public AudioClip Clamped() => this with
    {
        Instrument = Instrument ?? "",
        Skip = double.IsFinite(Skip) ? Math.Max(0, Skip) : 0,
        Lead = Math.Max(0, Lead),
        Gain = double.IsFinite(Gain) ? Math.Clamp(Gain, 0, MaxGain) : 1,
        Semitones = double.IsFinite(Semitones) ? Math.Clamp(Semitones, -MaxSemitones, MaxSemitones) : 0,
        FadeIn = double.IsFinite(FadeIn) ? Math.Clamp(FadeIn, 0, MaxFade) : 0,
        FadeOut = double.IsFinite(FadeOut) ? Math.Clamp(FadeOut, 0, MaxFade) : 0,
        Line = double.IsFinite(Line) ? Math.Clamp(Line, 0, MaxLine) : 0
    };
}
