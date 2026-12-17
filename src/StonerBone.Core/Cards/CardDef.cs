namespace StonerBone.Core.Cards;

public enum CardType { Well, Engine, Spark }

public enum EventKind { Entered, Played, LifeGained, DamageDealt, CardDrawn, ChargeProduced, TurnStart, TurnEnd }

public enum TargetRule { Self, Dummy, LargestEngine, RandomEngine, EachEngine, None }

public enum EffectKind { GainLife, DealDamage, Draw, Dig, ProduceCharge, PayLife, CopyTrigger, DoubleNext, CreateToken, GrowSelf }

/// <param name="AmountFromEvent">Amount equals the triggering event's amount (how lifegain converts to damage).</param>
public record EffectDef(
    EffectKind Kind,
    Num Amount,
    TargetRule Target,
    string? TokenId = null,
    bool AmountFromEvent = false);

public record TriggerDef(EventKind On, bool OnlyMine, List<EffectDef> Effects);

public record CardDef(
    string Id,
    string Name,
    CardType Type,
    int Cost,
    int WellCharge,
    bool Limited,
    List<EffectDef> OnPlay,
    List<TriggerDef> Triggers,
    string RulesText);
