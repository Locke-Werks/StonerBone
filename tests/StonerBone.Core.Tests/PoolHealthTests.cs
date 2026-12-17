using System.Text.Json;
using System.Text.RegularExpressions;
using StonerBone.Core.Cards;
using StonerBone.Core.Sim;
using Xunit.Abstractions;

namespace StonerBone.Core.Tests;

/// <summary>Balance harness for the shipped card pool.</summary>
public class PoolHealthTests(ITestOutputHelper output)
{
    private static readonly CardPool Pool = CardPool.LoadEmbedded();

    private static readonly Regex Banned = new(
        "mana|land|creature|tap|cast|graveyard|planeswalker|sorcery|instant|enchantment|artifact|\u2014",
        RegexOptions.IgnoreCase);

    [Fact]
    public void Pool_has_140_to_160_cards() =>
        Assert.InRange(Pool.ById.Count, 140, 160);

    [Fact]
    public void Pool_shape_matches_design()
    {
        var all = Pool.ById.Values.ToList();
        Assert.InRange(all.Count(c => c.Type == CardType.Well), 22, 28);
        Assert.InRange(all.Count(c => c.Type == CardType.Engine), 80, 90);
        Assert.InRange(all.Count(c => c.Type == CardType.Spark), 36, 44);
        Assert.InRange(all.Count(c => c.Limited), 6, 10);
        Assert.True(all.Count(DrawsOrDigs) >= 30);
        Assert.All(all.Where(c => c.Type == CardType.Well), w => Assert.InRange(w.WellCharge, 1, 3));
    }

    [Fact]
    public void No_banned_terms_in_names_or_text()
    {
        // Substring match on purpose: "island" or "broadcast" would still read as the banned word.
        var hits = Pool.ById.Values
            .Where(c => Banned.IsMatch(c.Name) || Banned.IsMatch(c.RulesText))
            .Select(c => c.Id).ToList();
        Assert.Empty(hits);
        Assert.All(Pool.ById.Values, c => Assert.False(string.IsNullOrWhiteSpace(c.RulesText), c.Id));
    }

    [Fact]
    public void Tokens_only_copy_their_own_card()
    {
        // A token def is only guaranteed to exist when it is the card that made it.
        foreach (var c in Pool.ById.Values)
            foreach (var fx in c.OnPlay.Concat(c.Triggers.SelectMany(t => t.Effects)))
                if (fx.Kind == EffectKind.CreateToken) Assert.Equal(c.Id, fx.TokenId);
    }

    [Fact]
    public void Every_card_survives_1000_random_runs()
    {
        var ids = Pool.ById.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        var seen = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
        var infinite = 0;
        // Runs are independent and fully seeded, so they can run side by side. Capped plays allocate
        // a million events each, so a few workers beat many fighting the garbage collector.
        Parallel.For(0, 1000, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 8) }, s =>
        {
            var seed = (ulong)s;
            var rng = new Random(s);
            var size = rng.Next(60, 251);
            var deck = new List<CardDef>(size);
            var limitedUsed = new HashSet<string>();
            while (deck.Count < size)
            {
                var c = Pool.ById[ids[rng.Next(ids.Count)]];
                if (c.Limited && !limitedUsed.Add(c.Id)) continue;
                deck.Add(c);
                seen[c.Id] = true;
            }
            // Once a run is Infinite nearly every later play hits the cap again, which costs seconds
            // each on a big board and proves nothing new, so the run stops there.
            var run = PlayOut(deck, seed, stopWhenInfinite: true);
            if (IsInfinite(run)) Interlocked.Increment(ref infinite);
            Assert.True(run.IsOver || IsInfinite(run));
            Assert.True(run.State.Life >= 1);
        });
        output.WriteLine($"{infinite} of 1000 random runs went infinite.");
        Assert.Equal(ids.Count, seen.Count);
    }

    [Fact]
    public void Big_deck_sees_enough_cards()
    {
        var drawers = Pool.ById.Values.Where(c => c.Type != CardType.Well && DrawsOrDigs(c) && !c.Limited)
            .OrderBy(c => c.Id, StringComparer.Ordinal).ToList();
        var wells = Pool.ById.Values.Where(c => c.Type == CardType.Well && !c.Limited)
            .OrderBy(c => c.Id, StringComparer.Ordinal).ToList();
        var deck = new List<CardDef>();
        for (var i = 0; deck.Count < 60; i++) deck.Add(wells[i % wells.Count]);
        for (var i = 0; deck.Count < 250; i++) deck.Add(drawers[i % drawers.Count]);

        long total = 0;
        for (ulong seed = 0; seed < 200; seed++)
        {
            var run = PlayOut(deck, seed);
            total += 250 - run.State.Library.Count;
        }
        var avg = total / 200.0;
        output.WriteLine($"Average cards seen: {avg:F1}");
        Assert.True(avg >= 60, $"Average cards seen {avg:F1}.");
    }

    [Fact]
    public void Some_seed_reaches_infinite()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "combo_deck.json");
        var counts = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(path))!;
        var deck = counts.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .SelectMany(kv => Enumerable.Repeat(Pool.ById[kv.Key], kv.Value)).ToList();
        Assert.Equal(250, deck.Count);
        Assert.All(counts, kv => Assert.True(!Pool.ById[kv.Key].Limited || kv.Value == 1, kv.Key));

        var hits = 0;
        for (ulong seed = 0; seed < 50; seed++)
        {
            var run = PlayOut(deck, seed, stopWhenInfinite: true);
            if (IsInfinite(run)) hits++;
        }
        output.WriteLine($"{hits} of 50 combo seeds went infinite.");
        Assert.True(hits > 0);
    }

    private static bool DrawsOrDigs(CardDef c) =>
        c.OnPlay.Concat(c.Triggers.SelectMany(t => t.Effects))
            .Any(fx => fx.Kind is EffectKind.Draw or EffectKind.Dig);

    /// <summary>Greedy player: a Well first, then the costliest card it can afford, until nothing fits.</summary>
    internal static Run PlayOut(IReadOnlyList<CardDef> deck, ulong seed, bool stopWhenInfinite = false)
    {
        var run = Run.Start(deck, seed);
        while (!run.IsOver && !(stopWhenInfinite && IsInfinite(run)))
        {
            while (true)
            {
                var best = -1;
                for (var i = 0; i < run.State.Hand.Count; i++)
                {
                    if (run.CanPlay(i) != PlayCheck.Ok) continue;
                    if (best < 0 || Rank(run.State.Hand[i]) > Rank(run.State.Hand[best])) best = i;
                }
                if (best < 0) break;
                run.Play(best);
                if (stopWhenInfinite && IsInfinite(run)) return run;
            }
            run.EndTurn();
        }
        return run;
    }

    private static bool IsInfinite(Run run) =>
        run.State.DamageInfiniteTurn is not null || run.State.LifeInfiniteTurn is not null;

    private static int Rank(CardDef c) => c.Type == CardType.Well ? 1000 : c.Cost;
}
