using StonerBone.Core;
using StonerBone.Core.Persist;

namespace StonerBone.Core.Tests;

public class RecordsTests
{
    private static StatResult Fin(long total) => new(total, null);
    private static StatResult Inf(int turn, long total = 0) => new(total, turn);

    private static RunResult Run(StatResult damage, bool auto = false) =>
        new(1UL, "deck", damage, Fin(10), auto, new DateTime(2026, 12, 16, 0, 0, 0, DateTimeKind.Utc));

    [Fact]
    public void Infinite_beats_any_finite()
    {
        Assert.True(Inf(10).CompareTo(Fin(long.MaxValue)) > 0);
        Assert.True(Fin(long.MaxValue).CompareTo(Inf(10)) < 0);
    }

    [Fact]
    public void Earlier_infinite_beats_later()
    {
        Assert.True(Inf(3).CompareTo(Inf(7, 1_000_000)) > 0);
        Assert.True(Inf(7, 1_000_000).CompareTo(Inf(3)) < 0);
    }

    [Fact]
    public void Same_turn_infinite_tiebreak_by_total()
    {
        Assert.True(Inf(5, 200).CompareTo(Inf(5, 100)) > 0);
        Assert.Equal(0, Inf(5, 100).CompareTo(Inf(5, 100)));
    }

    [Fact]
    public void Finite_by_total()
    {
        Assert.True(Fin(500).CompareTo(Fin(400)) > 0);
        Assert.True(Fin(400).CompareTo(Fin(500)) < 0);
        Assert.Equal(0, Fin(400).CompareTo(Fin(400)));
    }

    [Fact]
    public void Auto_runs_count()
    {
        var human = Run(Fin(100));
        var auto = Run(Fin(900), auto: true);
        var best = Records.Best(new[] { human, auto }, r => r.Damage);
        Assert.Same(auto, best);
        Assert.True(best!.Auto);
    }

    [Fact]
    public void Best_of_empty_is_null() =>
        Assert.Null(Records.Best(Array.Empty<RunResult>(), r => r.Damage));
}
