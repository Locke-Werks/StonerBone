using StonerBone.Core.Cards;

namespace StonerBone.Core.Sim;

/// <summary>Fixed target rules. Nothing here ever asks the player.</summary>
public static class Targeting
{
    /// <summary>Permanents an effect lands on. Dummy and None select no permanent.</summary>
    public static IReadOnlyList<Permanent> Permanents(TargetRule rule, Permanent source, RunState s, Rng rng) =>
        Permanents(rule, source, Engines(s), rng);

    /// <param name="engines">The board's Engines in board order.</param>
    public static IReadOnlyList<Permanent> Permanents(TargetRule rule, Permanent source, IReadOnlyList<Permanent> engines, Rng rng)
    {
        switch (rule)
        {
            case TargetRule.Self:
                return new[] { source };
            case TargetRule.LargestEngine:
            {
                Permanent? best = null;
                foreach (var p in engines)
                    if (best is null || p.Bonus > best.Bonus)
                        best = p; // ties keep the earliest in board order
                return best is null ? Array.Empty<Permanent>() : new[] { best };
            }
            case TargetRule.RandomEngine:
            {
                return engines.Count == 0 ? Array.Empty<Permanent>() : new[] { engines[rng.Next(engines.Count)] };
            }
            case TargetRule.EachEngine:
                return engines.ToArray(); // a snapshot: GrowSelf must not see Engines added mid-loop
            default:
                return Array.Empty<Permanent>();
        }
    }

    private static List<Permanent> Engines(RunState s) => s.Board.Where(p => p.Def.Type == CardType.Engine).ToList();
}
