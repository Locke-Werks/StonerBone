using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using StonerBone.Core.Cards;

namespace StonerBone.Core.Persist;

public sealed record DeckLoadResult(IReadOnlyList<Deck> Decks, IReadOnlyList<string> Warnings);

/// <summary>Decks and run logs as JSON under a root folder. Num is stored as a decimal string.</summary>
public sealed class SaveStore
{
    private static readonly JsonSerializerOptions Json = CreateOptions();

    private readonly string _root;

    public SaveStore(string? root = null) =>
        _root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StonerBone");

    public string Root => _root;
    private string DecksDir => Path.Combine(_root, "decks");
    private string RunsDir => Path.Combine(_root, "runs");

    public void SaveDeck(Deck deck) =>
        WriteAtomic(Path.Combine(DecksDir, SafeName(deck.Id) + ".json"), JsonSerializer.Serialize(deck, Json));

    public void DeleteDeck(string deckId)
    {
        var path = Path.Combine(DecksDir, SafeName(deckId) + ".json");
        if (!File.Exists(path)) return;
        var trash = Path.Combine(DecksDir, ".trash");
        Directory.CreateDirectory(trash);
        File.Move(path, Path.Combine(trash, $"{SafeName(deckId)}.{DateTime.UtcNow.Ticks}.json"));
    }

    /// <summary>
    /// Reads every saved deck. A card id missing from the pool is dropped with a warning, and a
    /// file that cannot be parsed is skipped with a warning. Neither throws.
    /// </summary>
    public DeckLoadResult LoadDecks(CardPool pool)
    {
        var decks = new List<Deck>();
        var warnings = new List<string>();
        if (!Directory.Exists(DecksDir)) return new DeckLoadResult(decks, warnings);

        foreach (var path in Directory.EnumerateFiles(DecksDir, "*.json").OrderBy(p => p, StringComparer.Ordinal))
        {
            var file = Path.GetFileName(path);
            Deck? deck;
            try { deck = JsonSerializer.Deserialize<Deck>(File.ReadAllText(path), Json); }
            catch (Exception e)
            {
                warnings.Add($"Skipped deck file '{file}': {e.Message}");
                continue;
            }
            if (deck is null || string.IsNullOrWhiteSpace(deck.Id) || deck.Counts is null)
            {
                warnings.Add($"Skipped deck file '{file}': not a deck.");
                continue;
            }
            // Its records would be keyed by this id, and saving them would throw later.
            if (!IsValidId(deck.Id))
            {
                warnings.Add($"Skipped deck file '{file}': id '{deck.Id}' cannot be used as a file name.");
                continue;
            }

            var counts = new Dictionary<string, int>();
            foreach (var (id, count) in deck.Counts)
            {
                if (count <= 0) warnings.Add($"Deck '{deck.Name}': dropped '{id}' with count {count}.");
                else if (pool.ById.ContainsKey(id)) counts[id] = count;
                else warnings.Add($"Deck '{deck.Name}': dropped unknown card '{id}'.");
            }
            var priorities = (deck.Priorities ?? new())
                .Where(kv => counts.ContainsKey(kv.Key))
                .ToDictionary(kv => kv.Key, kv => kv.Value);
            decks.Add(deck with { Name = deck.Name ?? deck.Id, Counts = counts, Priorities = priorities });
        }
        return new DeckLoadResult(decks, warnings);
    }

    public void AppendRun(RunLog log)
    {
        var path = Path.Combine(RunsDir, SafeName(log.Result.DeckId) + ".json");
        List<RunLog> runs;
        try { runs = ReadRuns(path); }
        catch (JsonException)
        {
            // Never overwrite history we could not read: keep it beside the new file.
            File.Move(path, path + ".bad-" + DateTime.UtcNow.Ticks);
            runs = new List<RunLog>();
        }
        runs.Add(log);
        WriteAtomic(path, JsonSerializer.Serialize(runs, Json));
    }

    /// <summary>All logged runs for a deck, oldest first. An unreadable file yields no runs.</summary>
    public IReadOnlyList<RunLog> LoadRuns(string deckId)
    {
        var path = Path.Combine(RunsDir, SafeName(deckId) + ".json");
        try { return ReadRuns(path); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return new List<RunLog>();
        }
    }

    // Strict: a missing file is empty, an unparseable one throws JsonException, I/O errors propagate.
    private static List<RunLog> ReadRuns(string path)
    {
        if (!File.Exists(path)) return new List<RunLog>();
        var runs = JsonSerializer.Deserialize<List<RunLog>>(File.ReadAllText(path), Json)
            ?? throw new JsonException("Run file is null.");
        if (runs.Any(r => r is null || r.Result is null)) throw new JsonException("Run file holds an empty run.");
        return runs;
    }

    public RunResult? Best(string deckId, Func<RunResult, StatResult> stat) =>
        Records.Best(LoadRuns(deckId).Select(r => r.Result), stat);

    // Temp file in the same folder, then replace, so a crash leaves the old file or the new one.
    private static void WriteAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, text);
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    private static readonly HashSet<string> Reserved = new()
    {
        "CON", "PRN", "AUX", "NUL", "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>True when the id can name a deck or run file on every platform this ships to.</summary>
    public static bool IsValidId(string? id) =>
        !(string.IsNullOrWhiteSpace(id) || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id.Contains("..")
          || id.EndsWith('.') || id.EndsWith(' ') || id.StartsWith('.')
          || Reserved.Contains(id.Split('.')[0].Trim().ToUpperInvariant()));

    private static string SafeName(string id)
    {
        if (!IsValidId(id)) throw new ArgumentException($"'{id}' cannot be used as a file name.", nameof(id));
        return id;
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var o = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
        };
        o.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        o.Converters.Add(new NumStringConverter());
        return o;
    }

    private sealed class NumStringConverter : JsonConverter<Num>
    {
        public override Num Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
                throw new JsonException($"Expected a decimal string for Num, found {reader.TokenType}.");
            var text = reader.GetString() ?? "";
            if (!BigInteger.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign,
                    System.Globalization.CultureInfo.InvariantCulture, out var v))
                throw new JsonException($"'{text}' is not an integer.");
            return new Num(v);
        }

        public override void Write(Utf8JsonWriter writer, Num value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}
