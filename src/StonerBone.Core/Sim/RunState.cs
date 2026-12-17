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

    /// <summary>Next uid for a card entering play (permanents, tokens and Sparks alike).</summary>
    public int NextUid { get; set; } = 1;

    /// <summary>Next SimEvent.Seq. Run-global so every stream in a run is one ordered sequence.</summary>
    public int NextSeq { get; set; }

    /// <summary>Card defs a CreateToken effect may name, by id.</summary>
    public Dictionary<string, CardDef> TokenDefs { get; } = new();

    /// <summary>Damage dealt and life gained per card id, from DamageDone and positive LifeChanged.</summary>
    public Dictionary<string, Num> DamageByCard { get; } = new();
    public Dictionary<string, Num> LifeByCard { get; } = new();

    /// <summary>
    /// Damage and life without the resolutions that capped while the stat was infinite. The tiebreak
    /// between two runs infinite on the same turn compares these, so the cap size never scores.
    /// </summary>
    public Num DamageFinite { get; set; }
    public Num LifeFinite { get; set; } = StartingLife;

    /// <summary>Turn on which damage / life hit the event cap and became Infinite.</summary>
    public int? DamageInfiniteTurn { get; set; }
    public int? LifeInfiniteTurn { get; set; }
}
