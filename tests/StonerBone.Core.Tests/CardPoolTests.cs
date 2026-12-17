using System.Numerics;
using System.Text.Json;
using StonerBone.Core;
using StonerBone.Core.Cards;

namespace StonerBone.Core.Tests;

public class CardPoolTests
{
    [Fact]
    public void LoadEmbedded_parses_all()
    {
        var pool = CardPool.LoadEmbedded();
        Assert.Equal(6, pool.ById.Count);

        var engine = pool.ById["lifegain_to_damage"];
        Assert.Equal(CardType.Engine, engine.Type);
        var trig = Assert.Single(engine.Triggers);
        Assert.Equal(EventKind.LifeGained, trig.On);
        Assert.True(trig.OnlyMine);
        var fx = Assert.Single(trig.Effects);
        Assert.Equal(EffectKind.DealDamage, fx.Kind);
        Assert.True(fx.AmountFromEvent);
        Assert.Equal(TargetRule.Dummy, fx.Target);
        Assert.False(string.IsNullOrWhiteSpace(engine.RulesText));
    }

    [Fact]
    public void Ids_unique()
    {
        var pool = CardPool.LoadEmbedded();
        var raw = JsonDocument.Parse(CardPool.ReadEmbeddedJson()).RootElement;
        var ids = raw.EnumerateArray().Select(e => e.GetProperty("id").GetString()).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(ids.Count, pool.ById.Count);
    }

    [Fact]
    public void Duplicate_id_throws_naming_the_id()
    {
        var json = """[{"id":"a","name":"A","type":"Spark","cost":1},{"id":"a","name":"B","type":"Spark","cost":1}]""";
        var ex = Assert.Throws<InvalidDataException>(() => CardPool.LoadFromJson(json));
        Assert.Contains("'a'", ex.Message);
    }

    [Fact]
    public void Missing_type_throws_naming_the_card()
    {
        var json = """[{"id":"no_type","name":"X","cost":1}]""";
        var ex = Assert.Throws<InvalidDataException>(() => CardPool.LoadFromJson(json));
        Assert.Contains("'no_type'", ex.Message);
    }

    [Fact]
    public void Negative_cost_throws_naming_the_card()
    {
        var json = """[{"id":"neg_cost","name":"X","type":"Spark","cost":-1}]""";
        var ex = Assert.Throws<InvalidDataException>(() => CardPool.LoadFromJson(json));
        Assert.Contains("'neg_cost'", ex.Message);
    }

    [Fact]
    public void Non_well_with_WellCharge_throws_naming_the_card()
    {
        var json = """[{"id":"odd_spark","name":"X","type":"Spark","cost":1,"wellCharge":2}]""";
        var ex = Assert.Throws<InvalidDataException>(() => CardPool.LoadFromJson(json));
        Assert.Contains("'odd_spark'", ex.Message);
    }

    [Fact]
    public void Every_well_has_positive_WellCharge()
    {
        var pool = CardPool.LoadEmbedded();
        var wells = pool.ById.Values.Where(c => c.Type == CardType.Well).ToList();
        Assert.NotEmpty(wells);
        Assert.All(wells, w => Assert.True(w.WellCharge > 0, w.Id));
    }

    [Fact]
    public void Well_with_zero_charge_is_rejected()
    {
        var json = """[{"id":"w","name":"W","type":"Well","cost":0,"wellCharge":0}]""";
        var ex = Assert.Throws<InvalidDataException>(() => CardPool.LoadFromJson(json));
        Assert.Contains("'w'", ex.Message);
    }

    [Fact]
    public void Unknown_enum_in_json_throws_with_card_id_in_message()
    {
        var json = """[{"id":"broken_card","name":"X","type":"Banana","cost":1}]""";
        var ex = Assert.Throws<InvalidDataException>(() => CardPool.LoadFromJson(json));
        Assert.Contains("broken_card", ex.Message);
    }

    [Fact]
    public void Unknown_effect_enum_throws_with_card_id_in_message()
    {
        var json = """[{"id":"bad_fx","name":"X","type":"Spark","cost":1,"onPlay":[{"kind":"Explode","amount":1,"target":"Self"}]}]""";
        var ex = Assert.Throws<InvalidDataException>(() => CardPool.LoadFromJson(json));
        Assert.Contains("bad_fx", ex.Message);
    }

    [Fact]
    public void Fixture_file_loads_same_cards_as_embedded()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "test_cards.json");
        var fixture = CardPool.LoadFromJson(File.ReadAllText(path));
        var embedded = CardPool.LoadEmbedded();
        Assert.Equal(embedded.ById.Keys.OrderBy(k => k), fixture.ById.Keys.OrderBy(k => k));
    }

    [Fact]
    public void Num_round_trips_past_long_range()
    {
        var big = new Num(BigInteger.Pow(10, 40) + 7);
        var json = JsonSerializer.Serialize(big, CardPool.JsonOptions);
        Assert.Equal(big, JsonSerializer.Deserialize<Num>(json, CardPool.JsonOptions));
        Assert.Equal((Num)5, JsonSerializer.Deserialize<Num>("5", CardPool.JsonOptions));
        Assert.Equal(big, JsonSerializer.Deserialize<Num>("\"" + big + "\"", CardPool.JsonOptions));
    }
}
