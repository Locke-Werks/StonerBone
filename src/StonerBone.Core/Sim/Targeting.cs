using StonerBone.Core.Cards;

namespace StonerBone.Core.Sim;

/// <summary>Fixed target rules. Nothing here ever asks the player.</summary>
public static class Targeting
{
    /// <summary>Permanents an effect lands on. Dummy and None select no permanent.</summary>
    public static IReadOnlyList<Permanent> Permanents(TargetRule rule, Permanent source, RunState s, Rng rng)
    {
        switch (rule)
        {
            case TargetRule.Self:
                return new[] { source };
            case TargetRule.LargestEngine:
            {
                Permanent? best = null;
                foreach (var p in s.Board)
                    if (p.Def.Type == CardType.Engine && (best is null || p.Bonus > best.Bonus))
                        best = p; // ties keep the earliest in board order
                return best is null ? Array.Empty<Permanent>() : new[] { best };
            }
            case TargetRule.RandomEngine:
            {
                var engines = Engines(s);
                return engines.Count == 0 ? Array.Empty<Permanent>() : new[] { engines[rng.Next(engines.Count)] };
            }
            case TargetRule.EachEngine:
                return Engines(s);
            default:
                return Array.Empty<Permanent>();
        }
    }

    private static List<Permanent> Engines(RunState s) => s.Board.Where(p => p.Def.Type == CardType.Engine).ToList();
}
