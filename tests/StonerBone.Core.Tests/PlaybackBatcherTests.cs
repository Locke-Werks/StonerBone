using System.Diagnostics;
using System.Numerics;
using StonerBone.Core;
using StonerBone.Core.Cards;
using StonerBone.Core.Playback;
using StonerBone.Core.Sim;
using Xunit.Abstractions;

namespace StonerBone.Core.Tests;

public class PlaybackBatcherTests(ITestOutputHelper output)
{
    [Fact]
    public void Under_limit_one_step_per_event()
    {
        var events = new List<SimEvent>
        {
            new CardEntered(1, 5, "bloodbloom"),
            new LifeChanged(2, 5, 3, 3),
            new DamageDone(3, 5, 2, 2),
            new LifeChanged(4, 5, 1, 4),
        };

        var steps = PlaybackBatcher.Batch(events);

        Assert.Equal(4, steps.Count);
        Assert.All(steps, s => Assert.Equal(1, s.Count));
        Assert.Equal("bloodbloom", steps[1].Label);
        Assert.Equal("bloodbloom", steps[1].CardId);
        Assert.Equal((Num)3, steps[1].LifeDelta);
        Assert.Equal((Num)2, steps[2].DamageDelta);
    }

    [Fact]
    public void Over_limit_merges_same_source()
    {
        var events = new List<SimEvent> { new CardEntered(0, 7, "bloodbloom"), new CardEntered(1, 8, "echo") };
        var seq = 2;
        for (var i = 0; i < 100; i++) events.Add(new LifeChanged(seq++, 7, 1, i + 1));
        for (var i = 0; i < 10; i++) events.Add(new DamageDone(seq++, 8, 1, i + 1));
        for (var i = 0; i < 5; i++) events.Add(new LifeChanged(seq++, 7, 1, i + 1));

        var steps = PlaybackBatcher.Batch(events, detailLimit: 10);

        // 10 detail steps, then the rest of uid 7's run (92), uid 8's run (10), uid 7 again (5).
        Assert.Equal(13, steps.Count);
        Assert.All(steps.Take(10), s => Assert.Equal(1, s.Count));
        Assert.Equal(92, steps[10].Count);
        Assert.Equal("bloodbloom \u00d792", steps[10].Label);
        Assert.Equal(7, steps[10].SourceUid);
        Assert.Equal(10, steps[11].Count);
        Assert.Equal("echo \u00d710", steps[11].Label);
        Assert.Equal(7, steps[12].SourceUid);
        Assert.Equal(5, steps[12].Count);
    }

    [Fact]
    public void Totals_preserved_after_batching()
    {
        var big = BigInteger.Pow(10, 320);
        var events = new List<SimEvent> { new CardEntered(0, 1, "a"), new CardEntered(1, 2, "b") };
        var seq = 2;
        BigInteger life = 0, dmg = 0;
        for (var i = 0; i < 500; i++)
        {
            var uid = i % 3 == 0 ? 2 : 1;
            var amt = i % 50 == 0 ? big : new BigInteger(i + 1);
            if (i % 2 == 0) { events.Add(new LifeChanged(seq++, uid, new Num(amt), Num.Zero)); life += amt; }
            else { events.Add(new DamageDone(seq++, uid, new Num(amt), Num.Zero)); dmg += amt; }
            events.Add(new TriggerFired(seq++, uid, default, 1));
        }

        var steps = PlaybackBatcher.Batch(events, detailLimit: 20);

        var sumLife = steps.Aggregate(Num.Zero, (a, s) => a + s.LifeDelta);
        var sumDmg = steps.Aggregate(Num.Zero, (a, s) => a + s.DamageDelta);
        Assert.Equal(life, sumLife.Value);
        Assert.Equal(dmg, sumDmg.Value);
        Assert.Equal(events.Count, steps.Sum(s => s.Count));
        Assert.True(steps.Count < events.Count);
    }

    [Fact]
    public void Cap_reached_is_its_own_step_and_never_merges()
    {
        var events = new List<SimEvent> { new CardEntered(0, 1, "a") };
        for (var i = 0; i < 30; i++) events.Add(new LifeChanged(i + 1, 1, 1, i + 1));
        events.Add(new CapReached(31, true, false));

        var steps = PlaybackBatcher.Batch(events, detailLimit: 5);

        var last = steps[^1];
        Assert.True(last.IsCap);
        Assert.Equal("INFINITE", last.Label);
        Assert.Equal(1, last.Count);
        Assert.False(steps[^2].IsCap);
    }

    [ReleaseFact]
    [Trait("Category", "Perf")]
    public void Two_million_events_batch_under_500ms()
    {
        var events = new List<SimEvent>(2_000_002) { new CardEntered(0, 1, "bloodbloom"), new CardEntered(1, 2, "echo") };
        var one = (Num)1;
        for (var i = 0; i < 2_000_000; i++)
        {
            var uid = (i / 1000) % 2 + 1;
            events.Add(i % 2 == 0 ? new LifeChanged(i + 2, uid, one, one) : new DamageDone(i + 2, uid, one, one));
        }

        var sw = Stopwatch.StartNew();
        var steps = PlaybackBatcher.Batch(events);
        sw.Stop();

        output.WriteLine($"{events.Count:N0} events -> {steps.Count:N0} steps in {sw.ElapsedMilliseconds} ms");
        Assert.True(sw.ElapsedMilliseconds < 500, $"Took {sw.ElapsedMilliseconds} ms.");
        Assert.Equal(1_000_000, steps.Aggregate(Num.Zero, (a, s) => a + s.LifeDelta).Value);
    }

    [Fact]
    public void Detail_steps_carry_kind_and_target()
    {
        var events = new List<SimEvent>
        {
            new CardPlayed(1, 5, "bloodbloom"), new CardEntered(2, 5, "bloodbloom"),
            new TriggerFired(3, 5, EventKind.Entered, 1), new LifeChanged(4, 5, 3, 3),
            new DamageDone(5, 5, 2, 2), new CardDrawn(6, "echo", 5),
        };
        var s = PlaybackBatcher.Batch(events);
        Assert.Equal(new[] { StepKind.Played, StepKind.Entered, StepKind.Trigger, StepKind.Stat, StepKind.Stat, StepKind.Drawn }, s.Select(x => x.Kind));
        Assert.Equal(StepTarget.Life, s[3].Target);
        Assert.Equal(StepTarget.Damage, s[4].Target);
        Assert.False(s[1].IsToken);
    }

    [Fact]
    public void Entered_without_play_is_token()
    {
        var s = PlaybackBatcher.Batch(new List<SimEvent> { new CardEntered(1, 9, "spore") });
        Assert.True(s[0].IsToken);
    }

    [Fact]
    public void Entered_of_known_permanent_is_not_token()
    {
        var known = new Dictionary<int, string> { [9] = "spore" };
        var s = PlaybackBatcher.Batch(new List<SimEvent> { new CardEntered(1, 9, "spore") }, known: known);
        Assert.False(s[0].IsToken);
    }

    [Fact]
    public void Merged_run_ors_targets()
    {
        var events = new List<SimEvent>();
        var seq = 0;
        for (var i = 0; i < 70; i++) events.Add(new LifeChanged(seq++, 7, 1, i + 1));
        events.Add(new DamageDone(seq++, 7, 1, 1));
        var tail = PlaybackBatcher.Batch(events, detailLimit: 60).Last();
        Assert.Equal(StepTarget.Life | StepTarget.Damage, tail.Target);
    }

    [Fact]
    public void Cap_step_has_cap_kind()
    {
        var s = PlaybackBatcher.Batch(new List<SimEvent> { new CapReached(1, true, false) });
        Assert.Equal(StepKind.Cap, s[0].Kind);
    }
}
