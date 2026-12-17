using StonerBone.Core;
using StonerBone.Core.Cards;
using StonerBone.Core.Persist;
using StonerBone.Core.Sim;

namespace StonerBone.Core.Tests;

public sealed class PersistTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sb-persist-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private const string PoolJson = """
    [
      { "id": "well",   "name": "Well",   "type": "Well",   "cost": 0, "wellCharge": 1 },
      { "id": "spark",  "name": "Spark",  "type": "Spark",  "cost": 1 },
      { "id": "relic",  "name": "Relic",  "type": "Engine", "cost": 2, "limited": true }
    ]
    """;

    private static readonly CardPool Pool = CardPool.LoadFromJson(PoolJson);

    private static Deck MakeDeck(string id = "d1", int wells = 30, int sparks = 30, int relics = 0)
    {
        var counts = new Dictionary<string, int> { ["well"] = wells, ["spark"] = sparks };
        if (relics > 0) counts["relic"] = relics;
        return new Deck(id, "Test deck", counts,
            new Dictionary<string, AutoPriority> { ["spark"] = AutoPriority.Last, ["well"] = AutoPriority.First });
    }

    private static RunLog MakeLog(string deckId, StatResult damage, StatResult life, bool auto = false) =>
        new(new RunResult(42UL, deckId, damage, life, auto, new DateTime(2026, 12, 16, 1, 2, 3, DateTimeKind.Utc)),
            new Dictionary<string, Num> { ["spark"] = damage.Total },
            new Dictionary<string, Num> { ["well"] = life.Total });

    [Fact]
    public void Deck_roundtrip()
    {
        var store = new SaveStore(_root);
        var deck = MakeDeck();
        store.SaveDeck(deck);

        var loaded = store.LoadDecks(Pool);

        Assert.Empty(loaded.Warnings);
        var d = Assert.Single(loaded.Decks);
        Assert.Equal(deck.Id, d.Id);
        Assert.Equal(deck.Name, d.Name);
        Assert.Equal(deck.Counts, d.Counts);
        Assert.Equal(deck.Priorities, d.Priorities);
    }

    [Fact]
    public void Deck_59_and_251_invalid()
    {
        Assert.True(MakeDeck(wells: 30, sparks: 30).Validate(Pool).IsValid);
        Assert.True(MakeDeck(wells: 125, sparks: 125).Validate(Pool).IsValid);
        Assert.False(MakeDeck(wells: 30, sparks: 29).Validate(Pool).IsValid);
        Assert.False(MakeDeck(wells: 126, sparks: 125).Validate(Pool).IsValid);
    }

    [Fact]
    public void Limited_two_copies_invalid()
    {
        Assert.True(MakeDeck(wells: 30, sparks: 29, relics: 1).Validate(Pool).IsValid);
        var v = MakeDeck(wells: 30, sparks: 28, relics: 2).Validate(Pool);
        Assert.False(v.IsValid);
        Assert.Contains(v.Errors, e => e.Contains("relic"));
    }

    [Fact]
    public void Unknown_card_id_dropped_with_warning()
    {
        var store = new SaveStore(_root);
        var deck = MakeDeck();
        deck.Counts["gone"] = 3;
        deck.Priorities["gone"] = AutoPriority.Hold;
        store.SaveDeck(deck);

        var loaded = store.LoadDecks(Pool);

        var d = Assert.Single(loaded.Decks);
        Assert.False(d.Counts.ContainsKey("gone"));
        Assert.False(d.Priorities.ContainsKey("gone"));
        Assert.Equal(30, d.Counts["well"]);
        var w = Assert.Single(loaded.Warnings);
        Assert.Contains("gone", w);
    }

    [Fact]
    public void Corrupt_json_file_skipped_not_thrown()
    {
        var store = new SaveStore(_root);
        store.SaveDeck(MakeDeck("good"));
        File.WriteAllText(Path.Combine(_root, "decks", "bad.json"), "{ not json at all");

        var loaded = store.LoadDecks(Pool);

        Assert.Equal("good", Assert.Single(loaded.Decks).Id);
        Assert.Contains(loaded.Warnings, w => w.Contains("bad.json"));
    }

    [Fact]
    public void Deck_with_unusable_id_skipped_not_thrown()
    {
        var store = new SaveStore(_root);
        store.SaveDeck(MakeDeck("good"));
        File.WriteAllText(Path.Combine(_root, "decks", "evil.json"),
            """{ "id": "../escape", "name": "Evil", "counts": { "well": 30, "spark": 30 }, "priorities": {} }""");

        var loaded = store.LoadDecks(Pool);

        Assert.Equal("good", Assert.Single(loaded.Decks).Id);
        Assert.Contains(loaded.Warnings, w => w.Contains("evil.json"));
    }

    [Theory]
    [InlineData("con", false)]
    [InlineData("com1", false)]
    [InlineData("deck-con", true)]
    [InlineData("starter-machine", true)]
    public void IsValidId_rejects_reserved_names(string id, bool ok) => Assert.Equal(ok, SaveStore.IsValidId(id));

    [Fact]
    public void Best_uses_record_ordering()
    {
        var store = new SaveStore(_root);
        store.AppendRun(MakeLog("d1", new StatResult(1_000_000, null), new StatResult(5, null)));
        store.AppendRun(MakeLog("d1", new StatResult(7, 9), new StatResult(5, null), auto: true));
        store.AppendRun(MakeLog("d1", new StatResult(3, 4), new StatResult(5, null)));
        store.AppendRun(MakeLog("other", new StatResult(0, 1), new StatResult(5, null)));

        var best = store.Best("d1", r => r.Damage);

        Assert.NotNull(best);
        Assert.Equal(4, best!.Damage.InfiniteTurn);
        Assert.Equal(3, store.LoadRuns("d1").Count);
        Assert.Null(store.Best("missing", r => r.Damage));
    }

    [Fact]
    public void Run_log_roundtrips_huge_numbers_as_strings()
    {
        var store = new SaveStore(_root);
        var huge = new Num(System.Numerics.BigInteger.Pow(10, 400) + 7);
        store.AppendRun(MakeLog("d1", new StatResult(huge, null), new StatResult(1, null)));

        var back = Assert.Single(store.LoadRuns("d1"));

        Assert.Equal(huge, back.Result.Damage.Total);
        Assert.Equal(huge, back.DamageByCard["spark"]);
        Assert.Contains("\"" + huge + "\"", File.ReadAllText(Path.Combine(_root, "runs", "d1.json")));
    }

    [Fact]
    public void AppendRun_on_corrupt_file_keeps_bad_copy_and_new_run()
    {
        var store = new SaveStore(_root);
        Directory.CreateDirectory(Path.Combine(_root, "runs"));
        File.WriteAllText(Path.Combine(_root, "runs", "d1.json"), "[ broken");

        store.AppendRun(MakeLog("d1", new StatResult(5, null), new StatResult(1, null)));

        Assert.Single(store.LoadRuns("d1"));
        var bad = Assert.Single(Directory.GetFiles(Path.Combine(_root, "runs"), "d1.json.bad-*"));
        Assert.Equal("[ broken", File.ReadAllText(bad));
    }

    [Fact]
    public void DeleteDeck_moves_to_trash_and_keeps_runs()
    {
        var store = new SaveStore(_root);
        store.SaveDeck(MakeDeck("d1"));
        store.AppendRun(MakeLog("d1", new StatResult(5, null), new StatResult(1, null)));

        store.DeleteDeck("d1");

        Assert.Empty(store.LoadDecks(Pool).Decks);
        Assert.Single(Directory.GetFiles(Path.Combine(_root, "decks", ".trash")));
        Assert.Single(store.LoadRuns("d1"));
    }

    [Fact]
    public void Non_positive_counts_dropped_on_load()
    {
        var store = new SaveStore(_root);
        var deck = MakeDeck();
        deck.Counts["spark"] = 0;
        deck.Counts["relic"] = -2;
        store.SaveDeck(deck);

        var d = Assert.Single(store.LoadDecks(Pool).Decks);

        Assert.Equal(new[] { "well" }, d.Counts.Keys.ToArray());
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("nul")]
    [InlineData("com1.txt")]
    [InlineData("name.")]
    [InlineData("name ")]
    public void Unsafe_deck_ids_rejected(string id)
    {
        var store = new SaveStore(_root);
        Assert.Throws<ArgumentException>(() => store.SaveDeck(MakeDeck(id)));
    }

    [Fact]
    public void Save_leaves_no_temp_files_and_overwrites()
    {
        var store = new SaveStore(_root);
        store.SaveDeck(MakeDeck("d1", wells: 30, sparks: 30));
        store.SaveDeck(MakeDeck("d1", wells: 40, sparks: 30));

        Assert.Equal(40, Assert.Single(store.LoadDecks(Pool).Decks).Counts["well"]);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "decks"), "*.tmp"));
    }

    [Fact]
    public void Run_ToResult_and_ToLog_require_finished_run_and_copy_state()
    {
        var deck = MakeDeck().Expand(Pool);
        var run = Run.Start(deck, 99UL);
        Assert.Throws<InvalidOperationException>(() => run.ToResult("d1", auto: false));
        Assert.Throws<InvalidOperationException>(() => run.ToLog("d1", auto: false));

        run.State.DamageByCard["spark"] = 12;
        run.State.LifeByCard["well"] = 3;
        run.State.Damage = 12;
        run.State.LifeInfiniteTurn = 6;
        while (!run.IsOver) run.EndTurn();

        var log = run.ToLog("d1", auto: true);

        Assert.Equal(99UL, log.Result.Seed);
        Assert.Equal("d1", log.Result.DeckId);
        Assert.True(log.Result.Auto);
        Assert.Equal(new Num(12), log.Result.Damage.Total);
        Assert.Null(log.Result.Damage.InfiniteTurn);
        Assert.Equal(6, log.Result.Life.InfiniteTurn);
        Assert.Equal(new Num(12), log.DamageByCard["spark"]);
        Assert.Equal(new Num(3), log.LifeByCard["well"]);
    }
}
