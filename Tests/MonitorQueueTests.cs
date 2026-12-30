using System;
using System.Linq;
using JingleBox2.Audio;
using Xunit;

namespace JingleBox2.Tests;

/// <summary>What is waiting between the capture and the output, and that the output never waits for it.</summary>
public sealed class MonitorQueueTests
{
    /// <summary>Samples counting up from a number, so an order can be read back.</summary>
    private static float[] Counting(int from, int count) => Enumerable.Range(from, count).Select(n => (float)n).ToArray();

    /// <summary>What went in comes out in order, over the end of the ring as well.</summary>
    [Fact]
    public void What_arrives_comes_out_in_order()
    {
        var queue = new MonitorQueue();
        queue.Fresh(100);

        int put = 1, taken = 1;

        for (int round = 0; round < 50; round++)
        {
            Assert.True(queue.Put(Counting(put, 70), 70));
            put += 70;

            var block = new float[23];

            while (queue.Take(block))
            {
                Assert.Equal(Counting(taken, 23), block);
                taken += 23;
            }
        }

        Assert.Equal(put - taken, queue.Held);
    }

    /// <summary>A block there is not enough for is silence, and what there is stays for the next.</summary>
    [Fact]
    public void Too_little_is_silence_and_is_kept()
    {
        var queue = new MonitorQueue();
        queue.Fresh(100);
        queue.Put(Counting(1, 10), 10);

        var block = Counting(500, 16);

        Assert.False(queue.Take(block));
        Assert.All(block, sample => Assert.Equal(0f, sample));
        Assert.Equal(10, queue.Held);

        queue.Put(Counting(11, 10), 10);

        Assert.True(queue.Take(block));
        Assert.Equal(Counting(1, 16), block);
    }

    /// <summary>
    /// A capture ten times a second under an output that takes 1024 frames runs short while the two
    /// find each other and never again.
    /// </summary>
    [Fact]
    public void It_settles()
    {
        var queue = new MonitorQueue();
        queue.Fresh(48000);

        const int Arrives = 9600, Taken = 2048;
        var block = new float[Taken];
        int late = 0;
        long arrived = 0;

        for (int pull = 0; pull < 2000; pull++)
        {
            while (arrived * Arrives <= (long)pull * Taken)
            {
                Assert.True(queue.Put(new float[Arrives], Arrives));
                arrived++;
            }

            if (!queue.Take(block) && pull > 100) late++;
        }

        Assert.Equal(0, late);
        Assert.InRange(queue.Held, 0, Arrives + Taken);
    }

    /// <summary>A queue nobody empties refuses what arrives, and takes it again once emptied.</summary>
    [Fact]
    public void It_does_not_grow_for_ever()
    {
        var queue = new MonitorQueue();
        queue.Fresh(100);

        int kept = 0;
        while (queue.Put(new float[60], 60)) kept++;

        Assert.Equal(2, kept);
        Assert.False(queue.Put(new float[60], 60));

        queue.Take(new float[120]);

        Assert.True(queue.Put(new float[60], 60));

        queue.Fresh(100);
        Assert.Equal(0, queue.Held);
    }

    /// <summary>A block longer than the queue was made for is held whole.</summary>
    [Fact]
    public void A_long_block_is_held_whole()
    {
        var queue = new MonitorQueue();
        queue.Fresh(10);
        queue.Put(Counting(1, 8), 8);
        queue.Take(new float[4]);

        Assert.True(queue.Put(Counting(9, 90), 90));

        var block = new float[94];

        Assert.True(queue.Take(block));
        Assert.Equal(Counting(5, 94), block);
    }

    /// <summary>Nothing, too much of nothing and no buffer at all change nothing.</summary>
    [Fact]
    public void Nonsense_changes_nothing()
    {
        var queue = new MonitorQueue();

        Assert.False(queue.Take(new float[8]));
        Assert.False(queue.Take(Span<float>.Empty));

        queue.Fresh(-5);
        queue.Put(null!, 4);
        queue.Put(new float[4], -1);
        queue.Put(new float[4], 0);

        Assert.Equal(0, queue.Held);

        queue.Put(new float[4], 400);

        Assert.Equal(4, queue.Held);
    }
}
