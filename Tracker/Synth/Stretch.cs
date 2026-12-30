using System;
using JingleBox2.Tracker.Synth.Interfaces;

namespace JingleBox2.Tracker.Synth;

/// <inheritdoc/>
public sealed class Stretch : IStretch
{
    /// <summary>How long is read on end, in seconds.</summary>
    private const double Together = 0.06;

    /// <summary>How long one stretch goes over into the next, in seconds, and how long into an attack.</summary>
    private const double Over = 0.012, Sharp = 0.002;

    /// <summary>How far either side of where it ought to be a place to go on is looked for, in seconds.</summary>
    /// <remarks>One turn of a note of thirty five hertz from end to end, so there is always a place where a bass goes on.</remarks>
    private const double Around = 0.014;

    /// <summary>How far off it may be and simply be read on, in seconds.</summary>
    private const double Near = 0.003;

    /// <summary>How long after an attack nothing is played again from, in seconds.</summary>
    private const double Struck = 0.01;

    /// <summary>How far where it ought to be may leap before it is somewhere else altogether, in seconds.</summary>
    private const double Leap = 0.03;

    /// <summary>How many frames are passed over in the first look for a place, and from one to the next that is compared.</summary>
    private const int Coarse = 4, Sparse = 8;

    /// <summary>The recording.</summary>
    private readonly SampleData _sample;

    /// <summary>Where it is struck.</summary>
    private readonly long[] _attacks;

    /// <summary>How many frames of the recording go by in one frame of the mix at the pitch it is played at.</summary>
    private readonly double _step;

    /// <summary>How many frames of the mix are read on end, how many of those go over, and how many into an attack.</summary>
    private readonly int _together, _over, _sharp;

    /// <summary>How many frames of the recording each frame that goes over is from the first.</summary>
    private readonly int[] _apart;

    /// <summary>What the sound would be if it were read on, which is what is looked for, and what there is to look in.</summary>
    private readonly float[] _going, _there;

    /// <summary>Where it reads, where it was reading before, and where it ought to have been a frame ago.</summary>
    private double _read = double.NaN, _before, _last;

    /// <summary>The attack that is next, and the first frame that may be played again after the one before it.</summary>
    private int _next;

    /// <inheritdoc cref="_next"/>
    private double _floor;

    /// <summary>How many frames are left of this stretch, of going over into it, and how many that was.</summary>
    private int _left, _fading, _fade = 1;

    /// <summary>A recording to be read at a pitch.</summary>
    /// <param name="sample">The recording.</param>
    /// <param name="speed">How fast its pitch is, one for its own.</param>
    /// <param name="sampleRate">The rate of the mix.</param>
    public Stretch(SampleData sample, double speed, int sampleRate)
    {
        _sample = sample;
        _attacks = sample.Attacks ?? Array.Empty<long>();
        _step = speed * sample.SampleRate / Math.Max(1, sampleRate);
        _together = Math.Max(2, (int)(Together * sampleRate));
        _over = Math.Max(1, (int)(Over * sampleRate));
        _sharp = Math.Max(1, (int)(Sharp * sampleRate));
        _apart = new int[_over];
        for (int at = 0; at < _over; at++) _apart[at] = (int)(at * _step);
        _going = new float[_over];
        _there = new float[2 * Frames(Around) + 2 * Coarse + _apart[^1] + 2];
    }

    /// <summary>So many seconds of the recording in frames.</summary>
    private int Frames(double seconds) => (int)(seconds * _sample.SampleRate);

    /// <inheritdoc/>
    public (float Left, float Right) Next(double wanted, double pace)
    {
        if (double.IsNaN(_read) || Math.Abs(wanted - _last - pace) > Frames(Leap)) Begin(wanted, pace);
        else if (_next < _attacks.Length && wanted >= _attacks[_next]) Strike(wanted, pace);
        else if (_left <= 0) GoOn(wanted, pace);

        _last = wanted;
        _left--;

        float left = Sound(_read, 0), right = Sound(_read, 1);

        if (_fading > 0)
        {
            float old = (float)_fading / _fade;

            left += (Sound(_before, 0) - left) * old;
            right += (Sound(_before, 1) - right) * old;
            _before += _step;
            _fading--;
        }

        _read += _step;

        return (left, right);
    }

    /// <summary>The recording at a place, and silence either side of it.</summary>
    private float Sound(double place, int channel) =>
        place < 0 || place >= _sample.FrameCount ? 0 : _sample.Between(place, channel);

    /// <summary>Starts reading somewhere, from nothing or from somewhere else.</summary>
    private void Begin(double wanted, double pace)
    {
        int found = Array.BinarySearch(_attacks, (long)wanted);

        _next = found >= 0 ? found + 1 : ~found;
        _floor = _next > 0 ? _attacks[_next - 1] + Frames(Struck) : 0;

        if (double.IsNaN(_read)) _read = wanted;
        else Go(wanted, _over);

        _left = Reach(wanted, pace);
    }

    /// <summary>An attack is due: it is read from there, unless that is where it is being read.</summary>
    private void Strike(double wanted, double pace)
    {
        while (_next < _attacks.Length && wanted >= _attacks[_next]) _next++;

        _floor = _attacks[_next - 1] + Frames(Struck);

        if (Math.Abs(_read - wanted) > Frames(Near)) Go(wanted, _sharp);

        _left = Reach(wanted, pace);
    }

    /// <summary>Goes over to another place.</summary>
    private void Go(double place, int over)
    {
        _before = _read;
        _read = place;
        _fading = _fade = over;
    }

    /// <summary>How many frames of the mix it is until the next attack is due.</summary>
    private double Due(double wanted, double pace) =>
        _next < _attacks.Length ? (_attacks[_next] - wanted) / Math.Max(1e-9, pace) : double.PositiveInfinity;

    /// <summary>How many frames can be read on end without running into an attack before it is due.</summary>
    private int Reach(double wanted, double pace)
    {
        if (_next >= _attacks.Length) return _together;

        double room = (_attacks[_next] - _read) / _step;

        if (room >= Due(wanted, pace) - 1) return _together;

        return room <= _over ? _over : Math.Clamp((int)(room - _over), 1, _together);
    }

    /// <summary>Reads on where that is near enough, and otherwise from the place near where it ought to be that goes on best.</summary>
    private void GoOn(double wanted, double pace)
    {
        double due = Due(wanted, pace), middle = wanted + (pace - _step) * Math.Min(due, _together) / 2;
        double ceiling = double.PositiveInfinity;

        if (_next < _attacks.Length) ceiling = Math.Max(_floor, _attacks[_next] - (Math.Min(due, _together) + _over) * _step);

        if (Math.Abs(_read - middle) > Frames(Near) || _read > ceiling && _read < _attacks[_next] && (_attacks[_next] - _read) / _step < due - 1)
            Go(Place(Math.Max(_floor, Math.Min(middle, ceiling)), ceiling), _over);

        _left = Reach(wanted, pace);
    }

    /// <summary>The place near one where the sound is most like what it was going to be.</summary>
    /// <param name="middle">Where it ought to be.</param>
    /// <param name="ceiling">The furthest it may be.</param>
    private double Place(double middle, double ceiling)
    {
        double loud = 0;

        for (int at = 0; at < _over; at++)
        {
            _going[at] = Both((long)_read + _apart[at]);
            loud += _going[at] * _going[at];
        }

        if (loud < 1e-6) return middle;

        long first = (long)Math.Max(middle - Frames(Around), _floor), last = (long)Math.Min(middle + Frames(Around), ceiling);
        int places = (int)(last - first);

        if (places < Coarse) return middle;

        for (int at = 0; at <= places + _apart[^1]; at++) _there[at] = Both(first + at);

        int best = 0;
        double most = double.NegativeInfinity;

        for (int place = 0; place <= places; place += Coarse)
        {
            double like = Alike(place, Sparse);
            if (like > most) (best, most) = (place, like);
        }

        int near = best;
        most = double.NegativeInfinity;

        for (int place = Math.Max(0, near - Coarse); place <= Math.Min(places, near + Coarse); place++)
        {
            double like = Alike(place, 2);
            if (like > most) (best, most) = (place, like);
        }

        return first + best + (_read - (long)_read);
    }

    /// <summary>How alike the sound at a place is to what it was going to be.</summary>
    private double Alike(int place, int every)
    {
        float both = 0, loud = 1e-9f;

        for (int at = 0; at < _going.Length; at += every)
        {
            float there = _there[place + _apart[at]];

            both += there * _going[at];
            loud += there * there;
        }

        return both / Math.Sqrt(loud);
    }

    /// <summary>Both sides of a frame together.</summary>
    private float Both(long frame) => _sample.At(frame, 0) + _sample.At(frame, 1);
}
