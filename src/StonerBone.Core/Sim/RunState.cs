using StonerBone.Core.Cards;

namespace StonerBone.Core.Sim;

public sealed class Permanent
{
    public int Uid { get; init; }
    public CardDef Def { get; init; } = null!;
    public Num Bonus { get; set; }
}

public sealed class RunState
{
    public const int StartingLife = 20;
    public const int StartingHand = 7;
    public const int TotalTurns = 10;

    public List<CardDef> Library { get; } = new();
    public List<CardDef> Hand { get; } = new();
    public List<Permanent> Board { get; } = new();

    public Num Life { get; set; } = StartingLife;
    public Num Damage { get; set; }

    public int Charge { get; set; }
    public int MaxCharge { get; set; }
    public int Turn { get; set; }
    public bool WellPlayedThisTurn { get; set; }

    /// <summary>Turn on which damage / life hit the event cap and became Infinite. Unused until Task 4.</summary>
    public int? DamageInfiniteTurn { get; set; }
    public int? LifeInfiniteTurn { get; set; }
}
