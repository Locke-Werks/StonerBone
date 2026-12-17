using StonerBone.Core.Cards;
using StonerBone.Core.Sim;
using static StonerBone.Core.Tests.EngineTestKit;

namespace StonerBone.Core.Tests;

public class ResolverTests
{
    [Fact]
    public void Lifegain_engine_converts_to_damage()
    {
        var run = Setup(1, "conduit", "conduit");
        var conduits = run.State.Board.Select(p => p.Uid).ToArray();
        var events = PlayCard(run, "gain5");

        Assert.Equal((Num)25, run.State.Life);
        Assert.Equal((Num)10, run.State.Damage);
        var dmg = events.OfType<DamageDone>().ToList();
        Assert.Equal(new[] { conduits[0], conduits[1] }, dmg.Select(d => d.SourceUid));
        Assert.Equal(new Num[] { 5, 10 }, dmg.Select(d => d.NewTotal));
        Assert.Equal((Num)10, run.State.DamageByCard["conduit"]);
        Assert.Equal((Num)5, run.State.LifeByCard["gain5"]);
    }

    [Fact]
    public void Spark_on_play_effects_carry_the_spark_uid()
    {
        var run = Setup(1);
        var events = PlayCard(run, "gain5");
        var played = Assert.Single(events.OfType<CardPlayed>());
        Assert.Equal("gain5", played.CardId);
        Assert.Equal(played.Uid, Assert.Single(events.OfType<LifeChanged>()).SourceUid);
        Assert.Empty(run.State.Board);
        Assert.Empty(events.OfType<CardEntered>());
    }

    [Fact]
    public void Engine_played_from_hand_enters_with_a_uid()
    {
        var run = Setup(1);
        var events = PlayCard(run, "plain");
        var entered = Assert.Single(events.OfType<CardEntered>());
        Assert.Equal(run.State.Board[0].Uid, entered.Uid);
        Assert.IsType<CardPlayed>(events[0]);
        Assert.Same(entered, events[1]);
    }

    [Fact]
    public void Copy_trigger_fires_twice()
    {
        var run = Setup(1, "conduit", "echo");
        var conduit = run.State.Board[0].Uid;
        var events = PlayCard(run, "gain5");

        Assert.Equal((Num)10, run.State.Damage);
        Assert.Equal(2, events.OfType<TriggerFired>().Count(t => t.SourceUid == conduit));
        Assert.DoesNotContain(events, e => e is CapReached);
    }

    [Fact]
    public void DoubleNext_doubles_the_next_effect()
    {
        var run = Setup(1);
        PlayCard(run, "double_gain5");
        Assert.Equal((Num)30, run.State.Life);
    }

    [Fact]
    public void RandomEngine_uses_run_rng()
    {
        int Pick(ulong seed)
        {
            var run = Setup(seed, "plain", "plain", "plain", "plain", "plain", "plain");
            PlayCard(run, "grow_random");
            var grown = run.State.Board.Where(p => p.Bonus > 0).ToList();
            Assert.Equal((Num)3, Assert.Single(grown).Bonus);
            return run.State.Board.IndexOf(grown[0]);
        }

        for (ulong s = 1; s <= 5; s++) Assert.Equal(Pick(s), Pick(s));
        var picks = Enumerable.Range(1, 30).Select(s => Pick((ulong)s)).Distinct().Count();
        Assert.True(picks > 1, "RandomEngine picked the same engine for every seed.");
    }

    [Fact]
    public void Infinite_loop_hits_cap_and_flags_turn()
    {
        var run = Setup(1, "conduit", "bloodbloom");
        var events = PlayCapped(run, "gain5", 10_000);

        var cap = Assert.IsType<CapReached>(events[^1]);
        Assert.True(cap.DamageInfinite);
        Assert.True(cap.LifeInfinite);
        Assert.Equal(10_001, events.Count);
        Assert.Equal(1, run.State.DamageInfiniteTurn);
        Assert.Equal(1, run.State.LifeInfiniteTurn);
    }

    [Fact]
    public void Cap_flag_only_on_changed_stat()
    {
        var run = Setup(1, "feedback");
        run.State.Turn = 3;
        var events = PlayCapped(run, "ping1", 10_000);

        var cap = Assert.IsType<CapReached>(events[^1]);
        Assert.True(cap.DamageInfinite);
        Assert.False(cap.LifeInfinite);
        Assert.Equal(3, run.State.DamageInfiniteTurn);
        Assert.Null(run.State.LifeInfiniteTurn);
    }

    [Fact]
    public void TurnStart_triggers_resolve_on_end_turn()
    {
        var run = Setup(1, "drip");
        var events = run.EndTurn();
        Assert.Equal((Num)21, run.State.Life);
        Assert.Contains(events, e => e is TriggerFired { On: EventKind.TurnStart });
        Assert.Contains(events, e => e is CardDrawn { SourceUid: 0 });
    }

    [Fact]
    public void Magnitude_ceiling_counts_as_cap()
    {
        var run = Setup(1, "doubler", "conduit", "bloodbloom");
        var events = PlayCard(run, "gain5");

        var cap = Assert.IsType<CapReached>(events[^1]);
        Assert.True(cap.DamageInfinite);
        Assert.True(cap.LifeInfinite);
        Assert.True(events.Count < 100_000, $"{events.Count} events: the ceiling should trip long before the event cap.");
        Assert.True(run.State.Life.Value.GetBitLength() > Resolver.MagnitudeCapBits
                    || run.State.Damage.Value.GetBitLength() > Resolver.MagnitudeCapBits);
        Assert.Equal(1, run.State.DamageInfiniteTurn);
    }

    [Fact]
    public void PayLife_negative_amount_does_nothing()
    {
        var run = Setup(1);
        var card = C("gain5") with { Id = "neg_pay", OnPlay = new() { new EffectDef(EffectKind.PayLife, -50, TargetRule.Self) } };
        run.State.Hand.Add(card);
        var events = run.Play(0);
        Assert.Equal((Num)20, run.State.Life);
        Assert.Empty(events.OfType<LifeChanged>());
    }

    [Fact]
    public void Own_Entered_trigger_fires_for_itself()
    {
        var run = Setup(1);
        var events = PlayCard(run, "greeter");
        var uid = run.State.Board[0].Uid;
        Assert.Contains(events, e => e is TriggerFired { On: EventKind.Entered } t && t.SourceUid == uid);
        Assert.Equal((Num)21, run.State.Life);
    }

    // ---- Task 3 review follow-ups -------------------------------------------------------

    [Fact]
    public void CanPlay_reports_run_over_before_checking_index()
    {
        var run = Setup(1);
        for (var i = 0; i < RunState.TotalTurns; i++) run.EndTurn();
        Assert.True(run.IsOver);
        Assert.Equal(PlayCheck.RunOver, run.CanPlay(99));
    }

    [Fact]
    public void Huge_draw_clamps_to_library()
    {
        var run = Setup(1);
        var big = C("gain5") with
        {
            Id = "huge_draw",
            OnPlay = new() { new EffectDef(EffectKind.Draw, new Num(System.Numerics.BigInteger.Pow(10, 40)), TargetRule.Self) },
        };
        var lib = run.State.Library.Count;
        run.State.Hand.Add(big);
        var events = run.Play(0);
        Assert.Empty(run.State.Library);
        Assert.Equal(lib, events.OfType<CardDrawn>().Count());
    }

    [Fact]
    public void Huge_charge_saturates()
    {
        var run = Setup(1);
        var big = C("gain5") with
        {
            Id = "huge_charge",
            OnPlay = new() { new EffectDef(EffectKind.ProduceCharge, new Num(System.Numerics.BigInteger.Pow(10, 40)), TargetRule.Self) },
        };
        run.State.Hand.Add(big);
        run.Play(0);
        Assert.Equal(int.MaxValue, run.State.Charge);
        run.State.Hand.Add(big);
        run.Play(0);
        Assert.Equal(int.MaxValue, run.State.Charge);
    }

    [Fact]
    public void Token_creation_that_would_pass_512_permanents_creates_nothing()
    {
        var pool = CardPool.LoadFromJson("""
            [{"id":"spawn","name":"Spawn","type":"Spark","cost":0,
              "onPlay":[{"kind":"CreateToken","amount":100,"target":"Self","tokenId":"spawn"}]}]
            """);
        var spawn = pool.ById["spawn"];
        var run = Setup(3);
        run.State.TokenDefs["spawn"] = spawn;
        for (var i = 0; i < 5; i++)
        {
            run.State.Hand.Add(spawn);
            run.Play(run.State.Hand.Count - 1);
        }
        Assert.Equal(500, run.State.Board.Count);

        run.State.Hand.Add(spawn);
        var events = run.Play(run.State.Hand.Count - 1);
        Assert.Equal(500, run.State.Board.Count);
        Assert.DoesNotContain(events, e => e is CardEntered);
    }

    [Fact]
    public void Random_engine_targeting_skips_non_engines()
    {
        var run = Setup(5, "gain5", "conduit");
        var grow = CardPool.LoadFromJson("""
            [{"id":"g","name":"G","type":"Spark","cost":0,
              "onPlay":[{"kind":"GrowSelf","amount":3,"target":"RandomEngine"}]}]
            """).ById["g"];
        run.State.Hand.Add(grow);
        run.Play(0);
        var conduit = run.State.Board.Single(p => p.Def.Id == "conduit");
        Assert.Equal((Num)3, conduit.Bonus);
    }
}
