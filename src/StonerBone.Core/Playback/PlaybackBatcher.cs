using StonerBone.Core.Sim;

namespace StonerBone.Core.Playback;

/// <summary>
/// One animated beat. Count is how many source events it stands for. LifeDelta and DamageDelta are
/// exact sums over those events, so a merged step never loses or rounds a total.
/// </summary>
public sealed record PlaybackStep(
    int SourceUid, string CardId, string Label, Num LifeDelta, Num DamageDelta, int Count, bool IsCap = false,
    StepKind Kind = StepKind.Stat, StepTarget Target = StepTarget.None, bool IsToken = false);

/// <summary>What sort of beat a step is, so the UI can pick an animation for it.</summary>
public enum StepKind { Trigger, Played, Entered, Drawn, Stat, Charge, Cap }

/// <summary>Which counters a step moves.</summary>
[Flags]
public enum StepTarget { None = 0, Life = 1, Damage = 2 }

public static class PlaybackBatcher
{
    /// <summary>
    /// Compresses an event stream into steps the UI can animate. The first <paramref name="detailLimit"/>
    /// events get one step each so the opening of a cascade is readable; after that, consecutive events
    /// from the same source merge. Order is never changed. A cap that made a stat infinite is always
    /// its own step; a cap that made nothing newly infinite is an ordinary beat.
    /// </summary>
    /// <param name="known">Uid to card id for permanents already on the board, which entered in an earlier stream.</param>
    public static List<PlaybackStep> Batch(IReadOnlyList<SimEvent> events, int detailLimit = 60,
        IReadOnlyDictionary<int, string>? known = null)
    {
        var steps = new List<PlaybackStep>();
        var cards = known is null ? new Dictionary<int, string>() : new Dictionary<int, string>(known);

        var played = new HashSet<int>();

        var open = false;
        var runUid = 0;
        var runCount = 0;
        var runKind = StepKind.Stat;
        var runTarget = StepTarget.None;
        var runToken = false;
        Num runLife = Num.Zero, runDamage = Num.Zero;

        for (var i = 0; i < events.Count; i++)
        {
            var ev = events[i];
            var uid = 0;
            Num life = Num.Zero, damage = Num.Zero;
            var isCap = false;
            var kind = StepKind.Stat;
            var token = false;

            switch (ev)
            {
                case CardEntered e:
                    token = !played.Contains(e.Uid) && (known is null || !known.ContainsKey(e.Uid));
                    cards[e.Uid] = e.CardId; uid = e.Uid; kind = StepKind.Entered; break;
                case CardPlayed p:
                    played.Add(p.Uid); cards.TryAdd(p.Uid, p.CardId); uid = p.Uid; kind = StepKind.Played; break;
                case LifeChanged l: uid = l.SourceUid; life = l.Delta; kind = StepKind.Stat; break;
                case DamageDone d: uid = d.SourceUid; damage = d.Amount; kind = StepKind.Stat; break;
                case TriggerFired t: uid = t.SourceUid; kind = StepKind.Trigger; break;
                case CardDrawn c: uid = c.SourceUid; kind = StepKind.Drawn; break;
                case ChargeChanged g: uid = g.SourceUid; kind = StepKind.Charge; break;
                case CapReached c: isCap = c.DamageInfinite || c.LifeInfinite; break;
            }

            var target = TargetOf(life, damage);

            if (isCap)
            {
                Flush();
                steps.Add(new PlaybackStep(0, "", "INFINITE", Num.Zero, Num.Zero, 1, true, StepKind.Cap));
                continue;
            }

            if (i < detailLimit)
            {
                Flush();
                steps.Add(Make(uid, 1, life, damage, kind, target, token));
                continue;
            }

            if (open && uid == runUid)
            {
                runCount++;
                runLife += life;
                runDamage += damage;
                runTarget |= target;
                runToken |= token;
            }
            else
            {
                Flush();
                open = true;
                runUid = uid;
                runCount = 1;
                runLife = life;
                runDamage = damage;
                runKind = kind;
                runTarget = target;
                runToken = token;
            }
        }

        Flush();
        return steps;

        static StepTarget TargetOf(Num life, Num damage) =>
            (life != Num.Zero ? StepTarget.Life : StepTarget.None)
            | (damage != Num.Zero ? StepTarget.Damage : StepTarget.None);

        void Flush()
        {
            if (!open) return;
            steps.Add(Make(runUid, runCount, runLife, runDamage, runKind, runTarget, runToken));
            open = false;
        }

        PlaybackStep Make(int uid, int count, Num life, Num damage, StepKind kind, StepTarget target, bool token)
        {
            var cardId = uid != 0 && cards.TryGetValue(uid, out var id) ? id : "";
            var label = cardId.Length == 0 ? "" : count > 1 ? $"{cardId} \u00d7{count}" : cardId;
            return new PlaybackStep(uid, cardId, label, life, damage, count, false, kind, target, token);
        }
    }
}
