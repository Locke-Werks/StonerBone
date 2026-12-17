using StonerBone.Core.Cards;
using StonerBone.Core.Sim;
using static StonerBone.Core.Tests.EngineTestKit;

namespace StonerBone.Core.Tests;

public class DeterminismTests
{
    private static List<SimEvent> FullRun(ulong seed)
    {
        var deck = new List<CardDef>();
        foreach (var (id, n) in new[] { ("big_well", 10), ("conduit", 8), ("echo", 4), ("drip", 6),
                     ("grow_random", 8), ("gain5", 12), ("ping1", 6), ("double_gain5", 6) })
            deck.AddRange(Enumerable.Repeat(C(id), n));

        var run = Run.Start(deck, seed);
        var all = new List<SimEvent>();
        while (!run.IsOver)
        {
            // Fixed policy: play the first playable card until none is, then end the turn.
            int i;
            while ((i = Enumerable.Range(0, run.State.Hand.Count).FirstOrDefault(k => run.CanPlay(k) == PlayCheck.Ok, -1)) >= 0)
                all.AddRange(run.Play(i));
            all.AddRange(run.EndTurn());
        }
        return all;
    }

    [Fact]
    public void Same_seed_same_plays_identical_streams()
    {
        var a = FullRun(42);
        var b = FullRun(42);
        Assert.NotEmpty(a);
        Assert.Equal(a, b);
        Assert.NotEqual(a, FullRun(43));
        Assert.Equal(Enumerable.Range(a[0].Seq, a.Count), a.Select(e => e.Seq));
    }
}
