using StonerBone.Core.Cards;
using StonerBone.Core.Persist;
using StonerBone.Core.Sim;

namespace StonerBone.Core.Auto;

public static class AutoPlayer
{
    /// <summary>Plays affordable cards in priority order, then ends the turn. Returns every event in order.</summary>
    public static IReadOnlyList<SimEvent> PlayTurn(Run run, Deck deck)
    {
        var events = new List<SimEvent>();
        while (!run.IsOver)
        {
            var pick = PickNext(run, deck);
            if (pick < 0) break;
            events.AddRange(run.Play(pick));
        }
        if (!run.IsOver) events.AddRange(run.EndTurn());
        return events;
    }

    // Recomputed after every play because the hand can change mid-turn (draws, digs).
    private static int PickNext(Run run, Deck deck)
    {
        var best = -1;
        var bestKey = (int.MaxValue, int.MaxValue, 0);
        for (var i = 0; i < run.State.Hand.Count; i++)
        {
            var card = run.State.Hand[i];
            var priority = deck.Priorities.TryGetValue(card.Id, out var p) ? p : AutoPriority.Normal;
            if (priority == AutoPriority.Hold) continue;
            if (run.CanPlay(i) != PlayCheck.Ok) continue;

            var wellRank = card.Type == CardType.Well ? 0 : 1;
            var prioRank = priority switch { AutoPriority.First => 0, AutoPriority.Normal => 1, _ => 2 };
            var key = (wellRank, prioRank, -card.Cost);
            if (best < 0 || key.CompareTo(bestKey) < 0) { best = i; bestKey = key; }
        }
        return best;
    }
}
