using StonerBone.Core.Auto;
using StonerBone.Core.Cards;
using StonerBone.Core.Persist;
using StonerBone.Core.Sim;

namespace StonerBone.Core.Tests;

public class AutoPlayerTests
{
    private static readonly CardPool Pool = CardPool.LoadFromJson(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "test_cards.json")));

    private static Deck MakeDeck(Dictionary<string, int> counts, Dictionary<string, AutoPriority>? prio = null) =>
        new("d", "d", counts, prio ?? new());

    private static Run StartWithHand(Deck deck, params string[] hand)
    {
        var run = Run.Start(deck.Expand(Pool), 7);
        run.State.Hand.Clear();
        foreach (var id in hand) run.State.Hand.Add(Pool.ById[id]);
        return run;
    }

    private static List<string> PlayedIds(IEnumerable<SimEvent> events) =>
        events.OfType<CardPlayed>().Select(p => p.CardId).ToList();

    [Fact]
    public void Plays_well_first()
    {
        var deck = MakeDeck(new() { ["plain_well"] = 30, ["sip_of_life"] = 30 });
        var run = StartWithHand(deck, "sip_of_life", "plain_well", "plain_well");
        run.State.Charge = 5;

        var played = PlayedIds(AutoPlayer.PlayTurn(run, deck));

        Assert.Equal("plain_well", played[0]);
        Assert.Equal(1, played.Count(id => id == "plain_well")); // one Well per turn
    }

    [Fact]
    public void Hold_cards_never_played()
    {
        var deck = MakeDeck(new() { ["plain_well"] = 30, ["sip_of_life"] = 30 },
            new() { ["sip_of_life"] = AutoPriority.Hold });
        var run = StartWithHand(deck, "sip_of_life", "sip_of_life", "plain_well");
        run.State.Charge = 5;

        var played = PlayedIds(AutoPlayer.PlayTurn(run, deck));

        Assert.DoesNotContain("sip_of_life", played);
        Assert.True(run.State.Hand.Count(c => c.Id == "sip_of_life") >= 2); // the end-of-turn draw may add a third
    }

    [Fact]
    public void Orders_by_priority_then_higher_cost_first()
    {
        var deck = MakeDeck(new() { ["sip_of_life"] = 30, ["lifegain_to_damage"] = 15, ["spark_of_ruin"] = 15 },
            new() { ["sip_of_life"] = AutoPriority.Last, ["spark_of_ruin"] = AutoPriority.First });
        var run = StartWithHand(deck, "sip_of_life", "lifegain_to_damage", "spark_of_ruin");
        run.State.Charge = 10;

        var played = PlayedIds(AutoPlayer.PlayTurn(run, deck));

        Assert.Equal(new[] { "spark_of_ruin", "lifegain_to_damage", "sip_of_life" }, played);
    }

    [Fact]
    public void Stops_when_unaffordable_and_ends_turn()
    {
        var deck = MakeDeck(new() { ["lifegain_to_damage"] = 60 });
        var run = StartWithHand(deck, "lifegain_to_damage", "lifegain_to_damage");
        run.State.Charge = 1;

        var events = AutoPlayer.PlayTurn(run, deck);

        Assert.Empty(PlayedIds(events));
        Assert.Equal(2, run.State.Turn);
    }

    [Fact]
    public void Full_auto_run_completes_ten_turns()
    {
        var deck = MakeDeck(new() { ["plain_well"] = 20, ["sip_of_life"] = 20, ["lifegain_to_damage"] = 20 });
        var run = Run.Start(deck.Expand(Pool), 42);
        var turns = 0;
        while (!run.IsOver)
        {
            AutoPlayer.PlayTurn(run, deck);
            turns++;
            Assert.True(turns <= 10);
        }
        Assert.Equal(10, turns);
    }
}
