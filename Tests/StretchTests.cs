using System;
using System.Linq;
using JingleBox2.Tracker.Synth;
using Xunit;

namespace JingleBox2.Tests;

/// <summary>A recording read faster and slower at its own pitch, measured sample by sample.</summary>
public class StretchTests
{
    /// <summary>The rate of the mix.</summary>
    private const int Rate = 44100;

    /// <summary>Reads so many seconds of a recording.</summary>
    private static float[] Read(SampleData sample, double pace, double seconds, double speed = 1, bool right = false)
    {
        var stretch = new Stretch(sample, speed, Rate);
        double step = pace * sample.SampleRate / Rate;

        return Enumerable.Range(0, (int)(seconds * Rate)).Select(at =>
        {
            var (one, other) = stretch.Next(at * step, step);
            return right ? other : one;
        }).ToArray();
    }

    /// <summary>A steady tone.</summary>
    private static SampleData Tone(double hertz, int rate = Rate) =>
        new(Enumerable.Range(0, 5 * rate).Select(at => (short)(16000 * Math.Sin(2 * Math.PI * hertz * at / rate))).ToArray(), 1, rate);

    /// <summary>How high a tone is, by how often it comes up through nought.</summary>
    private static double Hertz(float[] heard) =>
        Enumerable.Range(1, heard.Length - 1).Count(at => heard[at - 1] < 0 && heard[at] >= 0) * (double)Rate / heard.Length;

    /// <summary>At the speed it was recorded it is the recording and nothing else.</summary>
    [Fact]
    public void At_its_own_speed_nothing_changes()
    {
        var random = new Random(1);
        var samples = Enumerable.Range(0, Rate).Select(_ => (short)random.Next(-20000, 20000)).ToArray();
        var heard = Read(new SampleData(samples, 1, Rate), 1, 0.9);

        for (int at = 0; at < heard.Length; at++) Assert.Equal(samples[at] / 32768f, heard[at], 5);
    }

    /// <summary>The pitch stays, from a bass to a whistle, the level does not wobble and nothing clicks.</summary>
    [Theory]
    [InlineData(55, 0.8)]
    [InlineData(55, 1.25)]
    [InlineData(440, 0.67)]
    [InlineData(440, 1.5)]
    [InlineData(3000, 0.9)]
    [InlineData(3000, 1.1)]
    public void The_pitch_stays(double hertz, double pace)
    {
        var heard = Read(Tone(hertz), pace, 2);

        Assert.InRange(Hertz(heard), hertz * 0.99, hertz * 1.01);

        int turn = (int)(Rate / hertz) + 1;
        for (int at = 0; at + turn < heard.Length; at += turn) Assert.InRange(heard.Skip(at).Take(turn).Max(), 0.41f, 0.5f);

        double steepest = 0.49 * 2 * Math.PI * hertz / Rate;
        for (int at = 1; at < heard.Length; at++) Assert.InRange(Math.Abs(heard[at] - heard[at - 1]), 0, steepest * 1.4 + 0.01);
    }

    /// <summary>A pitch of its own changes the pitch and not the speed, at another sample rate too.</summary>
    [Fact]
    public void Pitch_on_its_own()
    {
        Assert.InRange(Hertz(Read(Tone(440), 1, 2, speed: 1.5)), 653, 667);
        Assert.InRange(Hertz(Read(Tone(440, 22050), 0.8, 2)), 436, 444);
    }

    /// <summary>Every beat lands where the tempo has it, and is heard once: none is passed over and none is heard twice.</summary>
    [Theory]
    [InlineData(0.5)]
    [InlineData(0.75)]
    [InlineData(0.93)]
    [InlineData(1.07)]
    [InlineData(1.33)]
    [InlineData(1.9)]
    public void The_beats_are_on_time(double pace)
    {
        var samples = new short[5 * Rate];

        for (int beat = 0; beat < 10; beat++)
            for (int at = 0; at < 2000; at++)
                samples[beat * Rate / 2 + at] = (short)(25000 * Math.Exp(-at / 300.0) * Math.Sin(2 * Math.PI * 200 * at / Rate));

        var data = new SampleData(samples, 1, Rate);
        data.Attacks = new AttackFinder().Find(data);
        Assert.Equal(10, data.Attacks.Length);

        var heard = Read(data, pace, 3.9 / pace);

        for (int beat = 0; beat < 8; beat++)
        {
            int due = (int)(beat * Rate / 2 / pace), from = Math.Max(0, due - Rate / 10);
            int first = Enumerable.Range(from, Rate / 5).First(at => Math.Abs(heard[at]) > 0.2);

            Assert.InRange((first - due) / (double)Rate, -0.004, 0.004);
        }

        int struck = 0;
        for (int at = Rate / 20, quiet = 0; at < heard.Length; at++)
        {
            if (Math.Abs(heard[at]) > 0.4 && quiet > Rate / 100) struck++;
            quiet = Math.Abs(heard[at]) > 0.4 ? 0 : quiet + 1;
        }

        Assert.Equal(7, struck);
    }

    /// <summary>Both sides are spliced at the same places, so what is in the middle stays there.</summary>
    [Fact]
    public void Both_sides_together()
    {
        var one = Tone(330);
        var both = new SampleData(Enumerable.Range(0, 5 * Rate).SelectMany(at =>
        {
            short value = (short)(one.At(at, 0) * 32768);
            return new[] { value, (short)(value / 2) };
        }).ToArray(), 2, Rate);

        var left = Read(both, 0.8, 1);
        var right = Read(both, 0.8, 1, right: true);

        for (int at = 0; at < left.Length; at++) Assert.InRange(right[at] - left[at] / 2, -0.0002, 0.0002);
    }

    /// <summary>A steady tone has no attacks after its start, a bass as little as a whistle, and silence has none.</summary>
    [Theory]
    [InlineData(38)]
    [InlineData(440)]
    [InlineData(5000)]
    public void A_steady_tone_is_struck_once(double hertz)
    {
        Assert.Single(new AttackFinder().Find(Tone(hertz)));
        Assert.Empty(new AttackFinder().Find(new SampleData(new short[Rate], 1, Rate)));
        Assert.Empty(new AttackFinder().Find(new SampleData(Array.Empty<short>(), 2, Rate)));
    }

    /// <summary>Past either end of the recording and at a mad speed it is quiet, and it gives numbers.</summary>
    [Fact]
    public void Outside_the_recording()
    {
        var stretch = new Stretch(Tone(440), 1, Rate);

        for (int at = 0; at < Rate; at++)
        {
            var (left, right) = stretch.Next(4.9 * Rate + at * 20.0, 20);
            Assert.True(float.IsFinite(left) && float.IsFinite(right));
        }

        Assert.Equal((0f, 0f), stretch.Next(1e9, 20));
    }

    /// <summary>It makes nothing for the collector to clear while it plays.</summary>
    [Fact]
    public void Nothing_is_allocated()
    {
        var voice = new AudioVoice(Tone(200), 0, 0, 1, 0, Rate, fits: true);
        var buffer = new float[1024];
        voice.Shape(10, 0, 0, 0, 0.8);
        voice.Render(buffer, 512);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int block = 0; block < 50; block++) voice.Render(buffer, 512);

        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
    }
}
