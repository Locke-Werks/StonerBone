using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StonerBone.Core.Cards;

public sealed class CardPool
{
    private const string ResourceName = "StonerBone.Core.Cards.cards.json";

    public static readonly JsonSerializerOptions JsonOptions = CreateOptions();

    public IReadOnlyDictionary<string, CardDef> ById { get; }

    private CardPool(Dictionary<string, CardDef> byId) => ById = byId;

    public static CardPool LoadEmbedded() => LoadFromJson(ReadEmbeddedJson());

    public static string ReadEmbeddedJson()
    {
        using var s = typeof(CardPool).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource {ResourceName} is missing.");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    /// <summary>Parses a JSON array of cards. Any failure names the offending card id.</summary>
    public static CardPool LoadFromJson(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException e) { throw new InvalidDataException("Card JSON is not valid: " + e.Message, e); }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("Card JSON must be an array of cards.");

            var byId = new Dictionary<string, CardDef>();
            var index = 0;
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var label = DescribeCard(el, index++);
                if (el.ValueKind == JsonValueKind.Object && !el.TryGetProperty("type", out _))
                    throw new InvalidDataException($"Card '{label}' has no type.");
                CardDef? card;
                try { card = el.Deserialize<CardDef>(JsonOptions); }
                catch (JsonException e) { throw new InvalidDataException($"Card '{label}': {e.Message}", e); }
                if (card is null) throw new InvalidDataException($"Card '{label}' is null.");
                card = Normalize(card);

                if (string.IsNullOrWhiteSpace(card.Id))
                    throw new InvalidDataException($"Card '{label}' has no id.");
                if (card.Cost < 0)
                    throw new InvalidDataException($"Card '{card.Id}' has negative cost {card.Cost}.");
                if (card.Type != CardType.Well && card.WellCharge != 0)
                    throw new InvalidDataException($"Card '{card.Id}' is not a Well but has WellCharge {card.WellCharge}.");
                if (card.Type == CardType.Well && card.WellCharge <= 0)
                    throw new InvalidDataException($"Card '{card.Id}' is a Well with non-positive WellCharge.");
                if (!byId.TryAdd(card.Id, card))
                    throw new InvalidDataException($"Duplicate card id '{card.Id}'.");
            }
            return new CardPool(byId);
        }
    }

    // Omitted JSON members arrive as null; give consumers empty collections instead.
    private static CardDef Normalize(CardDef c) => c with
    {
        Name = c.Name ?? c.Id,
        OnPlay = c.OnPlay ?? new(),
        Triggers = (c.Triggers ?? new())
            .Select(t => t with { Effects = t.Effects ?? new() }).ToList(),
        RulesText = c.RulesText ?? "",
    };

    private static string DescribeCard(JsonElement el, int index) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
            ? id.GetString()!
            : $"#{index}";

    private static JsonSerializerOptions CreateOptions()
    {
        var o = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
        o.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        o.Converters.Add(new NumJsonConverter());
        return o;
    }
}
