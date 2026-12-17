namespace StonerBone.Core.Persist;

/// <summary>
/// One stat for one run. InfiniteTurn is the turn the event cap was hit (null when finite).
/// Total is the finite accumulation: the whole stat when finite, the other turns' finite part when infinite.
/// </summary>
public sealed record StatResult(Num Total, int? InfiniteTurn) : IComparable<StatResult>
{
    public bool IsInfinite => InfiniteTurn.HasValue;

    /// <summary>Greater compares as better. Any infinite beats finite; earlier infinite beats later; then higher total.</summary>
    public int CompareTo(StatResult? other)
    {
        if (other is null) return 1;
        if (IsInfinite && other.IsInfinite)
        {
            var byTurn = other.InfiniteTurn!.Value.CompareTo(InfiniteTurn!.Value);
            return byTurn != 0 ? byTurn : Total.CompareTo(other.Total);
        }
        if (IsInfinite) return 1;
        if (other.IsInfinite) return -1;
        return Total.CompareTo(other.Total);
    }
}

public sealed record RunResult(
    ulong Seed, string DeckId, StatResult Damage, StatResult Life, bool Auto, DateTime At);

public static class Records
{
    /// <summary>Best run by the chosen stat. Auto-played runs are included.</summary>
    public static RunResult? Best(IEnumerable<RunResult> runs, Func<RunResult, StatResult> stat)
    {
        RunResult? best = null;
        foreach (var r in runs)
            if (best is null || stat(r).CompareTo(stat(best)) > 0)
                best = r;
        return best;
    }
}
