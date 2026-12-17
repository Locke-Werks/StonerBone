using StonerBone.Core;

namespace StonerBone.Core.Tests;

public class RngTests
{
    [Fact]
    public void Rng_same_seed_same_sequence()
    {
        var a = new Rng(7);
        var b = new Rng(7);
        Assert.Equal(Enumerable.Range(0, 100).Select(_ => a.Next(1000)), Enumerable.Range(0, 100).Select(_ => b.Next(1000)));
    }

    [Fact]
    public void Rng_different_seed_differs() =>
        Assert.NotEqual(new Rng(1).Next(int.MaxValue), new Rng(2).Next(int.MaxValue));

    // Values from an independent Python implementation of SplitMix64 + xoshiro256** with the same rejection rule.
    [Fact]
    public void Rng_matches_reference_stream()
    {
        var r = new Rng(42);
        Assert.Equal(new[] { 924769650, 790293900, 370360328, 1562688306, 1589253991 },
            Enumerable.Range(0, 5).Select(_ => r.Next(int.MaxValue)).ToArray());
    }

    [Fact]
    public void Seed_is_exposed() => Assert.Equal(12345UL, new Rng(12345).Seed);

    [Fact]
    public void Next_stays_in_range()
    {
        var r = new Rng(99);
        for (int i = 0; i < 5000; i++)
        {
            var v = r.Next(6);
            Assert.InRange(v, 0, 5);
        }
        Assert.Equal(0, r.Next(1));
    }

    [Fact]
    public void Shuffle_is_deterministic_and_a_permutation()
    {
        var a = Enumerable.Range(0, 50).ToList();
        var b = Enumerable.Range(0, 50).ToList();
        new Rng(5).Shuffle(a);
        new Rng(5).Shuffle(b);
        Assert.Equal(a, b);
        Assert.NotEqual(Enumerable.Range(0, 50), a);
        Assert.Equal(Enumerable.Range(0, 50), a.OrderBy(x => x));
    }

    [Fact]
    public void Seed_zero_still_produces_varied_output()
    {
        var r = new Rng(0);
        var set = Enumerable.Range(0, 50).Select(_ => r.Next(1_000_000)).Distinct().Count();
        Assert.True(set > 40);
    }
}
