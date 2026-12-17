using System.Numerics;
using StonerBone.Core.Auto;
using StonerBone.Core.Cards;
using StonerBone.Core.Persist;
using StonerBone.Core.Playback;
using StonerBone.Core.Sim;
using static StonerBone.Core.Tests.EngineTestKit;

namespace StonerBone.Core.Tests;

/// <summary>Behaviour changes from the final branch review: C1, C2, I1, I2, I3.</summary>
public class FinalFixTests
{
    // ---- I2: which stats a cap flags

    [Fact]
    public void Stat_changed_only_early_in_a_capped_resolution_is_not_infinite()
    {
        var run = Setup(1, "feedback");
        var events = PlayCapped(run, "gain_then_ping", 10_000);

        var cap = Assert.IsType<CapReached>(events[^1]);
        Assert.True(cap.DamageInfinite);
        Assert.False(cap.LifeInfinite);
        Assert.Equal(1, run.State.DamageInfiniteTurn);
        Assert.Null(run.State.LifeInfiniteTurn);
    }

    [Fact]
    public void Magnitude_trip_flags_only_the_stat_that_tripped()
    {
        var run = Setup(1);
        run.State.Damage = new Num(BigInteger.Pow(2, 3400));
        run.State.DamageInfiniteTurn = 1;
        run.State.Turn = 2;

        var events = PlayCapped(run, "gain_then_ping", 10_000);

        var cap = Assert.IsType<CapReached>(events[^1]);
        Assert.False(cap.LifeInfinite);
        Assert.Null(run.State.LifeInfiniteTurn);
        Assert.Equal((Num)23, run.State.Life);
    }

    // ---- I1: a cap flags a stat only the first time it goes infinite

    [Fact]
    public void Second_cap_on_an_infinite_stat_flags_nothing_new()
    {
        var run = Setup(1, "feedback");
        PlayCapped(run, "ping1", 10_000);
        run.State.Turn = 4;

        var cap = Assert.IsType<CapReached>(PlayCapped(run, "ping1", 10_000)[^1]);

        Assert.False(cap.DamageInfinite);
        Assert.False(cap.LifeInfinite);
        Assert.Equal(1, run.State.DamageInfiniteTurn);
    }

    [Fact]
    public void Cap_with_no_new_infinite_is_not_a_cap_step()
    {
        var events = new List<SimEvent> { new CardEntered(0, 1, "a"), new DamageDone(1, 1, 1, 1), new CapReached(2, false, false) };

        var steps = PlaybackBatcher.Batch(events);

        Assert.DoesNotContain(steps, s => s.IsCap);
        Assert.Equal(events.Count, steps.Sum(s => s.Count));
    }

    // ---- I3: the Infinite tiebreak leaves out the capped play

    private static Run InfiniteRun(int pingsFirst, int cap)
    {
        var run = Setup(1);
        for (var i = 0; i < pingsFirst; i++) PlayCard(run, "ping1");
        Put(run, "feedback");
        PlayCapped(run, "ping1", cap);
        while (!run.IsOver) run.EndTurn();
        return run;
    }

    [Fact]
    public void Infinite_total_excludes_the_capped_resolution()
    {
        var run = InfiniteRun(3, 10_000);
        var result = run.ToResult("d", false);

        Assert.Equal(1, result.Damage.InfiniteTurn);
        Assert.Equal((Num)3, result.Damage.Total);
        Assert.Null(result.Life.InfiniteTurn);
        Assert.Equal(run.State.Life, result.Life.Total);
    }

    [Fact]
    public void Same_turn_infinite_runs_rank_by_the_other_plays_only()
    {
        // b has the bigger finite part but hits a smaller cap; the cap size must not decide.
        var a = InfiniteRun(1, 10_000).ToResult("d", false);
        var b = InfiniteRun(2, 2_000).ToResult("d", false);

        Assert.True(b.Damage.CompareTo(a.Damage) > 0);
    }

    // ---- C2: steps from permanents that entered in an earlier stream are named

    [Fact]
    public void Known_cards_name_sources_from_earlier_streams()
    {
        var events = new List<SimEvent> { new TriggerFired(10, 9, EventKind.DamageDealt, 1), new DamageDone(11, 9, 2, 2) };

        var steps = PlaybackBatcher.Batch(events, known: new Dictionary<int, string> { [9] = "echo" });

        Assert.All(steps, s => Assert.Equal("echo", s.CardId));
    }

    [Fact]
    public void Uid_zero_gets_an_empty_label_even_when_merged()
    {
        var events = new List<SimEvent>();
        for (var i = 0; i < 5; i++) events.Add(new CardDrawn(i, "x", 0));

        var steps = PlaybackBatcher.Batch(events, detailLimit: 0);

        var step = Assert.Single(steps);
        Assert.Equal(5, step.Count);
        Assert.Equal("", step.Label);
    }

    // ---- C1: Auto routes one action at a time

    private static readonly CardPool TestPool = CardPool.LoadFromJson(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "test_cards.json")));

    [Fact]
    public void Step_resolves_one_action_and_matches_PlayTurn()
    {
        var deck = new Deck("d", "d", new() { ["plain_well"] = 20, ["sip_of_life"] = 20, ["lifegain_to_damage"] = 20 }, new());
        var stepped = Run.Start(deck.Expand(TestPool), 42);
        var whole = Run.Start(deck.Expand(TestPool), 42);

        while (!whole.IsOver)
        {
            var expected = AutoPlayer.PlayTurn(whole, deck);
            var got = new List<SimEvent>();
            while (true)
            {
                var (events, turnEnded) = AutoPlayer.Step(stepped, deck);
                if (!turnEnded) Assert.Single(events.OfType<CardPlayed>());
                got.AddRange(events);
                if (turnEnded) break;
            }
            Assert.Equal(expected, got);
        }
        Assert.True(stepped.IsOver);
    }
}
