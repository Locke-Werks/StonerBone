using StonerBone.Core;
using StonerBone.Core.Cards;
using StonerBone.Core.Sim;

namespace StonerBone.Core.Tests;

public class RunFlowTests
{
    private static readonly CardPool Pool = CardPool.LoadFromJson(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "test_cards.json")));

    private static CardDef C(string id) => Pool.ById[id];

    private static List<CardDef> Many(string id, int n) => Enumerable.Repeat(C(id), n).ToList();

    private static CardDef PayLifeSpark(int amount) => C("sip_of_life") with
    {
        Id = "pay_life_" + amount,
        OnPlay = new() { new EffectDef(EffectKind.PayLife, amount, TargetRule.Self) },
    };

    private static int IndexOf(Run r, string id) => r.State.Hand.FindIndex(c => c.Id == id);

    [Fact]
    public void Start_draws_seven_life_twenty_turn_one()
    {
        var run = Run.Start(Many("plain_well", 30), 1);
        Assert.Equal(7, run.State.Hand.Count);
        Assert.Equal(23, run.State.Library.Count);
        Assert.Equal((Num)20, run.State.Life);
        Assert.Equal((Num)0, run.State.Damage);
        Assert.Equal(1, run.State.Turn);
        Assert.False(run.IsOver);
    }

    [Fact]
    public void Charge_refills_to_well_total_each_turn()
    {
        var run = Run.Start(Many("deep_well", 30), 1);
        Assert.Equal(0, run.State.Charge);
        run.Play(0);
        Assert.Equal(3, run.State.Charge);
        Assert.Equal(3, run.State.MaxCharge);
        run.EndTurn();
        Assert.Equal(2, run.State.Turn);
        Assert.Equal(3, run.State.Charge);
        Assert.False(run.State.WellPlayedThisTurn);
        run.Play(0);
        Assert.Equal(6, run.State.MaxCharge);
        run.EndTurn();
        Assert.Equal(6, run.State.Charge);
    }

    [Fact]
    public void Unspent_charge_does_not_carry()
    {
        var run = Run.Start(Many("plain_well", 30), 1);
        run.Play(0);
        Assert.Equal(1, run.State.Charge);
        run.EndTurn();
        Assert.Equal(1, run.State.Charge);
    }

    [Fact]
    public void Second_well_same_turn_rejected()
    {
        var run = Run.Start(Many("plain_well", 30), 1);
        run.Play(0);
        Assert.Equal(PlayCheck.WellAlreadyPlayed, run.CanPlay(0));
        Assert.Throws<InvalidOperationException>(() => run.Play(0));
        run.EndTurn();
        Assert.Equal(PlayCheck.Ok, run.CanPlay(0));
    }

    [Fact]
    public void Unaffordable_card_rejected()
    {
        var run = Run.Start(Many("spark_of_ruin", 30), 1);
        Assert.Equal(PlayCheck.NotEnoughCharge, run.CanPlay(0));
        Assert.Throws<InvalidOperationException>(() => run.Play(0));
    }

    [Fact]
    public void Draw_from_empty_library_is_noop()
    {
        var draw = C("sip_of_life") with
        {
            Id = "draw_five",
            Cost = 0,
            OnPlay = new() { new EffectDef(EffectKind.Draw, 5, TargetRule.Self) },
        };
        var deck = new List<CardDef> { draw };
        deck.AddRange(Many("plain_well", 6));
        var run = Run.Start(deck, 3);
        Assert.Empty(run.State.Library);
        var before = run.State.Hand.Count;
        run.Play(IndexOf(run, "draw_five"));
        Assert.Equal(before - 1, run.State.Hand.Count);
        run.EndTurn();
        Assert.Equal(before - 1, run.State.Hand.Count);
    }

    [Fact]
    public void Life_never_below_one()
    {
        var spark = PayLifeSpark(999) with { Cost = 0 };
        var run = Run.Start(Many("plain_well", 9).Prepend(spark).ToList(), 2);
        run.Play(IndexOf(run, spark.Id));
        Assert.Equal((Num)1, run.State.Life);
    }

    [Fact]
    public void Zero_well_deck_can_still_end_ten_turns()
    {
        var run = Run.Start(Many("spark_of_ruin", 60), 5);
        for (var t = 1; t <= 10; t++)
        {
            Assert.Equal(t, run.State.Turn);
            Assert.Equal(PlayCheck.NotEnoughCharge, run.CanPlay(0));
            run.EndTurn();
        }
        Assert.True(run.IsOver);
    }

    [Fact]
    public void IsOver_after_tenth_EndTurn_and_Play_rejected()
    {
        var run = Run.Start(Many("plain_well", 60), 5);
        for (var t = 1; t < 10; t++)
        {
            run.EndTurn();
            Assert.False(run.IsOver);
        }
        Assert.Equal(10, run.State.Turn);
        run.EndTurn();
        Assert.True(run.IsOver);
        Assert.Equal(10, run.State.Turn);
        Assert.Equal(PlayCheck.RunOver, run.CanPlay(0));
        Assert.Throws<InvalidOperationException>(() => run.Play(0));
        Assert.Throws<InvalidOperationException>(() => run.EndTurn());
    }

    [Fact]
    public void Same_seed_same_opening_hand()
    {
        var deck = Pool.ById.Values.SelectMany(c => Enumerable.Repeat(c, 10)).ToList();
        var a = Run.Start(deck, 99);
        var b = Run.Start(deck, 99);
        Assert.Equal(a.State.Hand.Select(c => c.Id), b.State.Hand.Select(c => c.Id));
    }

    [Fact]
    public void Playing_engine_puts_it_on_board_and_spark_does_not()
    {
        var deck = Many("lifegain_to_damage", 20).Concat(Many("deep_well", 20)).Concat(Many("sip_of_life", 20)).ToList();
        var run = Run.Start(deck, 4);
        for (var t = 0; t < 4 && IndexOf(run, "deep_well") < 0; t++) run.EndTurn();
        run.Play(IndexOf(run, "deep_well"));
        run.EndTurn();
        var engine = IndexOf(run, "lifegain_to_damage");
        Assert.True(engine >= 0);
        run.Play(engine);
        Assert.Contains(run.State.Board, p => p.Def.Id == "lifegain_to_damage");
        var spark = IndexOf(run, "sip_of_life");
        Assert.True(spark >= 0);
        var boardCount = run.State.Board.Count;
        run.Play(spark);
        Assert.Equal(boardCount, run.State.Board.Count);
        Assert.Equal((Num)23, run.State.Life);
    }
}
