using StonerBone.Core.Sim;

namespace StonerBone.Core.Playback;

/// <summary>
/// One animated beat. Count is how many source events it stands for. LifeDelta and DamageDelta are
/// exact sums over those events, so a merged step never loses or rounds a total.
/// </summary>
public sealed record PlaybackStep(
    int SourceUid, string CardId, string Label, Num LifeDelta, Num DamageDelta, int Count, bool IsCap = false);

public static class PlaybackBatcher
{
    /// <summary>
    /// Compresses an event stream into steps the UI can animate. The first <paramref name="detailLimit"/>
    /// events get one step each so the opening of a cascade is readable; after that, consecutive events
    /// from the same source merge. Order is never changed, and a cap event is always its own step.
    /// </summary>
    public static List<PlaybackStep> Batch(IReadOnlyList<SimEvent> events, int detailLimit = 60)
    {
        var steps = new List<PlaybackStep>();
        var cards = new Dictionary<int, string>();

        var open = false;
        var runUid = 0;
        var runCount = 0;
        Num runLife = Num.Zero, runDamage = Num.Zero;

        for (var i = 0; i < events.Count; i++)
        {
            var ev = events[i];
            var uid = 0;
            Num life = Num.Zero, damage = Num.Zero;
            var isCap = false;

            switch (ev)
            {
                case CardEntered e: cards[e.Uid] = e.CardId; uid = e.Uid; break;
                case CardPlayed p: cards.TryAdd(p.Uid, p.CardId); uid = p.Uid; break;
                case LifeChanged l: uid = l.SourceUid; life = l.Delta; break;
                case DamageDone d: uid = d.SourceUid; damage = d.Amount; break;
                case TriggerFired t: uid = t.SourceUid; break;
                case CardDrawn c: uid = c.SourceUid; break;
                case ChargeChanged g: uid = g.SourceUid; break;
                case CapReached: isCap = true; break;
            }

            if (isCap)
            {
                Flush();
                steps.Add(new PlaybackStep(0, "", "INFINITE", Num.Zero, Num.Zero, 1, true));
                continue;
            }

            if (i < detailLimit)
            {
                Flush();
                steps.Add(Make(uid, 1, life, damage));
                continue;
            }

            if (open && uid == runUid)
            {
                runCount++;
                runLife += life;
                runDamage += damage;
            }
            else
            {
                Flush();
                open = true;
                runUid = uid;
                runCount = 1;
                runLife = life;
                runDamage = damage;
            }
        }

        Flush();
        return steps;

        void Flush()
        {
            if (!open) return;
            steps.Add(Make(runUid, runCount, runLife, runDamage));
            open = false;
        }

        PlaybackStep Make(int uid, int count, Num life, Num damage)
        {
            var cardId = cards.TryGetValue(uid, out var id) ? id : "";
            var label = count > 1 ? $"{cardId} \u00d7{count}" : cardId;
            return new PlaybackStep(uid, cardId, label, life, damage, count);
        }
    }
}
