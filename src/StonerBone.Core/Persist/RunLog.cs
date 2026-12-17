namespace StonerBone.Core.Persist;

/// <summary>A finished run plus the per-card attribution behind its totals.</summary>
public sealed record RunLog(
    RunResult Result,
    Dictionary<string, Num> DamageByCard,
    Dictionary<string, Num> LifeByCard);
