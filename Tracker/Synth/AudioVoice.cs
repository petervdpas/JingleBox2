using System;
using JingleBox2.Tracker.Records;
using JingleBox2.Tracker.Synth.Interfaces;

namespace JingleBox2.Tracker.Synth;

/// <summary>An audio block sounding: a recording played straight through, with its fades.</summary>
/// <remarks>
/// No envelope, no filter and no key. It goes on until it is cut or the recording runs out, so it is
/// never the voice taken away when the mix is full: the oldest voice is what is taken, and a
/// recording is usually that.
///
/// What a line of the song says about it is written from the clock thread by <see cref="Shape"/>
/// and taken up at the next block of audio. <see cref="Render"/> allocates nothing and waits on
/// nothing.
/// </remarks>
public sealed class AudioVoice : IVoice
{
    /// <summary>How long a start in the middle of a recording takes to come up, and a cut to go down, in seconds.</summary>
    public const double Soft = 0.004;

    /// <summary>How far one that is fitted may be from where the song has it before it is put there, in seconds.</summary>
    /// <remarks>Past what the sizes of the audio blocks come to, or it would be put right on every line.</remarks>
    private const double Adrift = 0.06;

    /// <summary>What a line said last: how long the block goes on, its fades, and where it is and how fast it goes if it is fitted.</summary>
    private sealed record Said(double Left, double FadeIn, double FadeOut, double At, double Pace);

    /// <summary>The recording.</summary>
    private readonly SampleData _sample;

    /// <summary>How many frames of the recording go by in one frame of the mix.</summary>
    private double _speed;

    /// <summary>What reads it where it is fitted to the tempo, or nothing where it is read at its own speed.</summary>
    private readonly Stretch? _stretch;

    /// <summary>How long a frame of the mix lasts.</summary>
    private readonly double _frame;

    /// <summary>What to take up at the next block, or nothing new.</summary>
    private Said? _told;

    /// <summary>What holds now.</summary>
    private Said _now;

    /// <summary>How long the block goes on from here, in seconds.</summary>
    private double _left = double.PositiveInfinity;

    /// <summary>Where in the recording it is, in frames.</summary>
    private double _position;

    /// <summary>How long the block has been going, counted from its own start, in seconds.</summary>
    private double _into;

    /// <summary>How long it has been sounding, in seconds.</summary>
    private double _sounded;

    /// <summary>Whether it started in the middle, where the recording may not be silent.</summary>
    private readonly bool _middle;

    /// <summary>How much of a cut is left, in seconds, or not a number while it is not being cut.</summary>
    private double _cut = double.NaN;

    /// <summary>Whether a cut was asked for.</summary>
    private volatile bool _cutting;

    /// <summary>Whether it is over.</summary>
    private volatile bool _over;

    /// <summary>A block starting to sound.</summary>
    /// <param name="sample">The recording.</param>
    /// <param name="track">The track.</param>
    /// <param name="from">Where in the recording to start, in seconds.</param>
    /// <param name="speed">How fast to read it, one for as it was recorded.</param>
    /// <param name="into">How long the block has been going by then, in seconds.</param>
    /// <param name="sampleRate">The rate of the mix.</param>
    /// <param name="fits">Whether it follows the tempo, which leaves <paramref name="speed"/> its pitch alone.</param>
    public AudioVoice(SampleData sample, int track, double from, double speed, double into, int sampleRate, bool fits = false)
    {
        _sample = sample;
        Track = track;
        _frame = 1.0 / Math.Max(1, sampleRate);
        _speed = speed * sample.SampleRate * _frame;
        _position = Math.Max(0, from * sample.SampleRate);
        _into = into;
        _middle = _position >= 1;
        _now = new Said(double.PositiveInfinity, 0, 0, from, speed);
        _stretch = fits ? new Stretch(sample, speed, sampleRate) : null;
    }

    /// <summary>Says how long the block goes on from now, and what its fades are.</summary>
    /// <param name="left">How long until the end of the block, in seconds.</param>
    /// <param name="fadeIn">How long it takes to come up, in seconds.</param>
    /// <param name="fadeOut">How long it takes to go down, in seconds.</param>
    /// <param name="at">Where in the recording the song is, in seconds. For one that is fitted.</param>
    /// <param name="pace">How many seconds of the recording go by in one second. For one that is fitted.</param>
    public void Shape(double left, double fadeIn, double fadeOut, double at = 0, double pace = 1) =>
        System.Threading.Volatile.Write(ref _told, new Said(left, fadeIn, fadeOut, at, pace));

    /// <inheritdoc/>
    public int Track { get; }

    /// <inheritdoc/>
    public int Column => 0;

    /// <inheritdoc/>
    public string Audition => "";

    /// <inheritdoc/>
    public Note Note => Note.Empty;

    /// <inheritdoc/>
    public float Gain { get; set; } = 1;

    /// <inheritdoc/>
    public float Pan { get; set; }

    /// <inheritdoc/>
    /// <remarks>Kept and not heard: a pitch wheel bends notes, and this is not one.</remarks>
    public float Bend { get; set; }

    /// <inheritdoc/>
    public float Level { get; private set; }

    /// <inheritdoc/>
    public bool IsFinished => _over;

    /// <inheritdoc/>
    public bool Stays => true;

    /// <inheritdoc/>
    public void HoldFor(double seconds) { }

    /// <inheritdoc/>
    public void NoteOff() => _cutting = true;

    /// <inheritdoc/>
    public void Cut() => _cutting = true;

    /// <inheritdoc/>
    public void Kill() => _over = true;

    /// <summary>Takes up what a line said.</summary>
    private void TakeUp(Said told)
    {
        (_now, _left) = (told, told.Left);

        if (_stretch is null) return;

        double at = told.At * _sample.SampleRate;

        _speed = told.Pace * _sample.SampleRate * _frame;
        if (Math.Abs(at - _position) > Adrift * _sample.SampleRate) _position = at;
    }

    /// <inheritdoc/>
    public void Render(float[] buffer, int frames)
    {
        Level = 0;

        if (_over) return;
        if (System.Threading.Interlocked.Exchange(ref _told, null) is { } told) TakeUp(told);
        if (_cutting && double.IsNaN(_cut)) _cut = Soft;

        double left = _left, fadeIn = _now.FadeIn, fadeOut = _now.FadeOut;
        double seconds = _frame / _speed;
        float leftGain = Gain * (Pan <= 0 ? 1 : 1 - Pan), rightGain = Gain * (Pan >= 0 ? 1 : 1 + Pan);
        int second = _sample.Channels >= 2 ? 1 : 0;

        for (int frame = 0; frame < frames; frame++)
        {
            if (_position >= _sample.FrameCount || _cut <= 0)
            {
                _over = true;
                break;
            }

            double shape = 1;

            if (_into < fadeIn) shape = _into / fadeIn;

            if (fadeOut > 0)
            {
                double ends = Math.Min(left, (_sample.FrameCount - _position) * seconds);

                if (ends < fadeOut) shape = Math.Min(shape, Math.Max(0, ends / fadeOut));
            }

            if (_middle && _sounded < Soft) shape *= _sounded / Soft;

            if (!double.IsNaN(_cut))
            {
                shape *= _cut / Soft;
                _cut -= _frame;
            }

            var (one, other) = _stretch?.Next(_position, _speed) ?? (_sample.Between(_position, 0), _sample.Between(_position, second));
            float a = (float)(one * shape) * leftGain;
            float b = (float)(other * shape) * rightGain;

            buffer[2 * frame] += a;
            buffer[2 * frame + 1] += b;

            Level = Math.Max(Level, Math.Max(Math.Abs(a), Math.Abs(b)));

            _position += _speed;
            _into += _frame;
            _sounded += _frame;
            left -= _frame;
        }

        _left = left;
    }
}
