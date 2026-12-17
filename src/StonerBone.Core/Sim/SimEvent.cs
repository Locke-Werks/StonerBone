using StonerBone.Core.Cards;

namespace StonerBone.Core.Sim;

/// <summary>One step of a resolved play, in order. Seq is run-global so streams from separate resolutions concatenate cleanly.</summary>
public abstract record SimEvent(int Seq);

/// <summary>A card was played (from hand or by Dig). Sparks get a Uid here even though they never stay on the board.</summary>
public sealed record CardPlayed(int Seq, int Uid, string CardId) : SimEvent(Seq);

/// <summary>A permanent (or token) entered the board.</summary>
public sealed record CardEntered(int Seq, int Uid, string CardId) : SimEvent(Seq);

public sealed record TriggerFired(int Seq, int SourceUid, EventKind On, int Depth) : SimEvent(Seq);

public sealed record LifeChanged(int Seq, int SourceUid, Num Delta, Num NewLife) : SimEvent(Seq);

public sealed record DamageDone(int Seq, int SourceUid, Num Amount, Num NewTotal) : SimEvent(Seq);

/// <summary>SourceUid is 0 for the turn's own draw.</summary>
public sealed record CardDrawn(int Seq, string CardId, int SourceUid = 0) : SimEvent(Seq);

public sealed record ChargeChanged(int Seq, int NewCharge, int SourceUid = 0) : SimEvent(Seq);

public sealed record CapReached(int Seq, bool DamageInfinite, bool LifeInfinite) : SimEvent(Seq);
