using StonerBone.Core.Cards;

namespace StonerBone.Core.Persist;

public enum AutoPriority { First, Normal, Hold, Last }

public sealed record DeckValidation(bool IsValid, IReadOnlyList<string> Errors);

public sealed record Deck(
    string Id,
    string Name,
    Dictionary<string, int> Counts,
    Dictionary<string, AutoPriority> Priorities)
{
    public const int MinSize = 60;
    public const int MaxSize = 250;

    public int Size => Counts.Values.Sum();

    public DeckValidation Validate(CardPool pool)
    {
        var errors = new List<string>();
        if (Size < MinSize || Size > MaxSize)
            errors.Add($"Deck has {Size} cards; it needs {MinSize} to {MaxSize}.");
        foreach (var (id, count) in Counts)
        {
            if (count < 0) errors.Add($"Card '{id}' has a negative count.");
            if (!pool.ById.TryGetValue(id, out var def))
                errors.Add($"Card '{id}' is not in the card pool.");
            else if (def.Limited && count > 1)
                errors.Add($"Card '{id}' is Limited and can appear once, not {count} times.");
        }
        return new DeckValidation(errors.Count == 0, errors);
    }

    /// <summary>The deck as a flat card list for Run.Start. Unknown ids are skipped.</summary>
    public List<CardDef> Expand(CardPool pool)
    {
        var list = new List<CardDef>(Size);
        foreach (var (id, count) in Counts.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            if (pool.ById.TryGetValue(id, out var def))
                for (var i = 0; i < count; i++) list.Add(def);
        return list;
    }
}
