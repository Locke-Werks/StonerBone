# StonerBone Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A Windows solitaire card game where you hand-play cards from a tuned 60-250 card deck and watch prompt-free trigger cascades rack up damage and life over a fixed 10-turn run.

**Architecture:** A pure .NET rules engine (`StonerBone.Core`, no Godot dependency) resolves each play to completion and returns an ordered list of `SimEvent`s. A Godot 4 .NET project references Core and only plays that list back. All randomness flows from one seeded RNG per run.

**Tech Stack:** .NET 8, C# 12, xUnit, Godot 4.7 .NET edition, System.Text.Json, System.Numerics.BigInteger, Forge (`lwforge`) for the installer.

**Spec:** `docs/superpowers/specs/2026-12-16-stonerbone-design.md`

## Global Constraints

- Windows desktop, native exe. Godot 4 with C# (.NET).
- No card, name, art or mechanic copied from Magic: The Gathering.
- Card art is fully procedural from type and mechanics. No AI-generated card art.
- No prompts during resolution, ever. Targets come from a fixed rule on the card.
- No timers. A run is exactly 10 turns. Life never drops below 1. Drawing from an empty library does nothing.
- Deck size 60 to 250. Starting pool about 150 cards. No copy limit except cards flagged `Limited` (max 1).
- One Well played per turn. Charge refills to the Wells' total each turn, does not carry over, and is spent only to play cards from hand.
- Event cap hit = Infinite for that stat. Infinite records rank by turn reached (earlier wins), tiebreak by finite totals of the other turns. Any Infinite beats any finite. The cap value never appears in a score.
- Every run has one seed stored in its log. Auto-played runs count toward records.
- Saves under `%APPDATA%\StonerBone\`.
- Git identity `Locke Werks <archon@lockewerks.com>`. No AI attribution in commits or files. No em dashes in any text.
- Own icon at `assets/stonerbone.ico`, 16/24/32/48/64/128/256, 32bpp.

## Review Focus

1. A 250-card engine deck producing millions of triggers in one play: must resolve in under 2 s and playback must not freeze the UI (test in Task 4 and Task 11).
2. Numbers past 10^300: no overflow, display stays short ("4.2e312") (test in Task 1).
3. A deck with zero Wells, or a hand you cannot afford: game proceeds, End Turn always works (test in Task 3).
4. A saved deck that names a card id no longer in the pool: loads with that card dropped and a warning, never crashes (test in Task 6).
5. Two runs with the same seed and same plays produce identical event streams (test in Task 4).

---

## File Structure

```
StonerBone.sln
src/StonerBone.Core/            rules engine, no Godot
  Num.cs                        BigInteger wrapper + formatting
  Rng.cs                        seeded deterministic RNG
  Cards/CardDef.cs              card data model
  Cards/CardPool.cs             loads cards.json
  Cards/cards.json              the ~150 cards (embedded resource)
  Sim/RunState.cs               board, hand, library, life, charge, turn
  Sim/SimEvent.cs               event stream record types
  Sim/Resolver.cs               trigger queue + cap
  Sim/Effects.cs                effect implementations
  Sim/Targeting.cs              fixed target rules
  Sim/Run.cs                    public API: Start, Play, EndTurn
  Auto/AutoPlayer.cs
  Persist/Deck.cs, Records.cs, RunLog.cs, SaveStore.cs
tests/StonerBone.Core.Tests/    xUnit
game/                           Godot project (project.godot, scenes, C# scripts)
  Art/CardArt.cs + card_art.gdshader
  Screens/MainMenu, DeckBuilder, Play, Records
  Playback/Playback.cs
assets/stonerbone.ico
installer/installer.toml
```

---

### Task 1: Repo, solution, Num and Rng

**Files:** Create `.gitignore`, `StonerBone.sln`, `src/StonerBone.Core/StonerBone.Core.csproj` (net8.0 classlib), `tests/StonerBone.Core.Tests/*.csproj` (xunit, refs Core), `Num.cs`, `Rng.cs`, tests `NumTests.cs`, `RngTests.cs`.

**Interfaces:**
- Produces: `readonly struct Num : IComparable<Num>` wrapping `BigInteger`, with `+ - * ` operators, `Num.Zero`, implicit from `long`, `string ToDisplay()`. `sealed class Rng(ulong seed)` with `int Next(int maxExclusive)`, `void Shuffle<T>(IList<T>)`, `ulong Seed { get; }`. Algorithm: SplitMix64 seeding xoshiro256**.

- [ ] **Step 1:** `git init`, run `git config user.name && git config user.email`, set repo-local values to `Locke Werks` / `archon@lockewerks.com` if they differ. `.gitignore` covers `bin/ obj/ .godot/ *.user .reliquary-project`.
- [ ] **Step 2: Failing tests**
```csharp
[Theory]
[InlineData(999, "999")]
[InlineData(48211, "48,211")]
[InlineData(1_234_567, "1.23M")]
[InlineData(4_500_000_000_000, "4.50T")]
public void ToDisplay_formats(long v, string s) => Assert.Equal(s, ((Num)v).ToDisplay());
[Fact] public void ToDisplay_huge_uses_exponent() =>
    Assert.Equal("4.20e312", new Num(BigInteger.Parse("42" + new string('0', 311))).ToDisplay());
[Fact] public void Rng_same_seed_same_sequence() { var a = new Rng(7); var b = new Rng(7);
    Assert.Equal(Enumerable.Range(0,100).Select(_=>a.Next(1000)), Enumerable.Range(0,100).Select(_=>b.Next(1000))); }
[Fact] public void Rng_different_seed_differs() =>
    Assert.NotEqual(new Rng(1).Next(int.MaxValue), new Rng(2).Next(int.MaxValue));
```
Display rule: under 1,000,000 → comma grouped; up to 10^15 → 3 significant digits with K/M/B/T; beyond → `d.dde<exp>`.
- [ ] **Step 3:** `dotnet test` fails. **Step 4:** implement. **Step 5:** `dotnet test` passes.
- [ ] **Step 6:** Commit `Add solution skeleton, Num and seeded Rng`.

### Task 2: Card model and pool loading

**Files:** `Cards/CardDef.cs`, `Cards/CardPool.cs`, `Cards/cards.json` (start with 6 test cards), `CardPoolTests.cs`.

**Interfaces:**
- Produces:
```csharp
enum CardType { Well, Engine, Spark }
enum EventKind { Entered, Played, LifeGained, DamageDealt, CardDrawn, ChargeProduced, TurnStart, TurnEnd }
enum TargetRule { Self, Dummy, LargestEngine, RandomEngine, EachEngine, None }
enum EffectKind { GainLife, DealDamage, Draw, Dig, ProduceCharge, PayLife, CopyTrigger, DoubleNext, CreateToken, GrowSelf }
record EffectDef(EffectKind Kind, Num Amount, TargetRule Target, string? TokenId = null, bool AmountFromEvent = false);
record TriggerDef(EventKind On, bool OnlyMine, List<EffectDef> Effects);
record CardDef(string Id, string Name, CardType Type, int Cost, int WellCharge, bool Limited,
               List<EffectDef> OnPlay, List<TriggerDef> Triggers, string RulesText);
class CardPool { static CardPool LoadEmbedded(); IReadOnlyDictionary<string, CardDef> ById; }
```
`AmountFromEvent`: effect amount equals the triggering event's amount (how lifegain converts to damage). `RulesText` is written per card in cards.json, not generated.

- [ ] Tests: `LoadEmbedded_parses_all`, `Ids_unique`, `Every_well_has_positive_WellCharge`, `Unknown_enum_in_json_throws_with_card_id_in_message`.
- [ ] Fail, implement (System.Text.Json, `JsonStringEnumConverter`), pass, commit `Add card model and pool loader`.

### Task 3: RunState and turn flow

**Files:** `Sim/RunState.cs`, `Sim/Run.cs`, `RunFlowTests.cs`.

**Interfaces:**
- Consumes: `CardPool`, `Rng`, `Num`.
- Produces:
```csharp
class Permanent { int Uid; CardDef Def; Num Bonus; }
class RunState { List<CardDef> Library, Hand; List<Permanent> Board; Num Life, Damage; int Charge, MaxCharge, Turn; bool WellPlayedThisTurn; int? DamageInfiniteTurn, LifeInfiniteTurn; }
class Run {
  static Run Start(IReadOnlyList<CardDef> deck, ulong seed);   // shuffle, draw 7, life 20, Turn 1 start
  RunState State { get; }
  PlayCheck CanPlay(int handIndex);                              // Ok, NotEnoughCharge, WellAlreadyPlayed, RunOver
  IReadOnlyList<SimEvent> Play(int handIndex);                   // throws if CanPlay != Ok
  IReadOnlyList<SimEvent> EndTurn();                             // turn end triggers, then next turn start (refill, draw) unless turn 10
  bool IsOver { get; }                                           // true after EndTurn on turn 10
}
```
- [ ] Tests: `Start_draws_seven_life_twenty_turn_one`, `Charge_refills_to_well_total_each_turn`, `Unspent_charge_does_not_carry`, `Second_well_same_turn_rejected`, `Draw_from_empty_library_is_noop`, `Life_never_below_one` (PayLife 999 at 20 life → 1), `Zero_well_deck_can_still_end_ten_turns`, `IsOver_after_tenth_EndTurn_and_Play_rejected`.
- [ ] Fail, implement (Play/EndTurn delegate resolution to Task 4's Resolver; stub returns empty list here), pass, commit `Add run state and turn flow`.

### Task 4: Resolver, events, effects, targeting, cap

**Files:** `Sim/SimEvent.cs`, `Sim/Resolver.cs`, `Sim/Effects.cs`, `Sim/Targeting.cs`, `ResolverTests.cs`, `DeterminismTests.cs`, `PerfTests.cs`.

**Interfaces:**
- Produces:
```csharp
abstract record SimEvent(int Seq);
record CardEntered(int Seq, int Uid, string CardId) : SimEvent(Seq);
record TriggerFired(int Seq, int SourceUid, EventKind On, int Depth) : SimEvent(Seq);
record LifeChanged(int Seq, int SourceUid, Num Delta, Num NewLife) : SimEvent(Seq);
record DamageDone(int Seq, int SourceUid, Num Amount, Num NewTotal) : SimEvent(Seq);
record CardDrawn(int Seq, string CardId) : SimEvent(Seq);
record ChargeChanged(int Seq, int NewCharge) : SimEvent(Seq);
record CapReached(int Seq, bool DamageInfinite, bool LifeInfinite) : SimEvent(Seq);
class Resolver { const int EventCap = 5_000_000; IReadOnlyList<SimEvent> Resolve(RunState s, Rng rng, Action<Resolver> seed); }
```
Algorithm: FIFO queue of pending (trigger, triggering event) pairs. Processing an effect emits events; each emitted event enqueues every matching trigger on the board in board order. Stop when queue empties or events emitted reaches `EventCap`; on cap emit `CapReached` with each stat marked infinite if that stat changed during this resolution, and set `RunState.DamageInfiniteTurn` / `LifeInfiniteTurn` to the current turn if not already set. `DoubleNext` doubles the amount of the next effect fired by any permanent this resolution. `CopyTrigger` re-enqueues the triggering trigger once.

- [ ] Tests: `Lifegain_engine_converts_to_damage` (exact totals), `Copy_trigger_fires_twice`, `RandomEngine_uses_run_rng`, `Infinite_loop_hits_cap_and_flags_turn`, `Cap_flag_only_on_changed_stat`, `Same_seed_same_plays_identical_streams` (record equality over full run), `Engine_deck_250_resolves_under_2s` (synthetic 250-card deck, worst play, Stopwatch < 2000 ms in Release).
- [ ] Fail, implement, pass, commit `Add trigger resolver with event cap`.

### Task 5: Scoring and records ordering

**Files:** `Persist/Records.cs`, `RecordsTests.cs`.

**Interfaces:**
- Produces: `record StatResult(Num Total, int? InfiniteTurn) : IComparable<StatResult>`; `record RunResult(ulong Seed, string DeckId, StatResult Damage, StatResult Life, bool Auto, DateTime At)`; instance method `RunResult Run.ToResult(string deckId, bool auto)` (valid once `IsOver`).
Ordering: both infinite → lower turn wins, then higher Total (finite part accumulated in other turns); one infinite → it wins; neither → higher Total.
- [ ] Tests: `Infinite_beats_any_finite`, `Earlier_infinite_beats_later`, `Same_turn_infinite_tiebreak_by_total`, `Finite_by_total`, `Auto_runs_count` (best-of includes Auto=true).
- [ ] Fail, implement, pass, commit `Add score ordering and run results`.

### Task 6: Decks, run logs, save store

**Files:** `Persist/Deck.cs`, `Persist/RunLog.cs`, `Persist/SaveStore.cs`, `PersistTests.cs`.

**Interfaces:**
- Produces: `record Deck(string Id, string Name, Dictionary<string,int> Counts, Dictionary<string,AutoPriority> Priorities)`; `enum AutoPriority { First, Normal, Hold, Last }`; `DeckValidation Deck.Validate(CardPool)` (60-250, Limited max 1); `record RunLog(RunResult Result, Dictionary<string, Num> DamageByCard, Dictionary<string, Num> LifeByCard)`; `class SaveStore(string root)` with `SaveDeck/LoadDecks/DeleteDeck/AppendRun/LoadRuns(deckId)/Best(deckId)`. Default root `%APPDATA%\StonerBone`. Num serializes as a decimal string.
- [ ] Tests: `Deck_roundtrip`, `Deck_59_and_251_invalid`, `Limited_two_copies_invalid`, `Unknown_card_id_dropped_with_warning` (LoadDecks returns deck minus the card plus a warning string), `Corrupt_json_file_skipped_not_thrown`, `Best_uses_record_ordering`.
- [ ] Fail, implement (temp dir root in tests), pass, commit `Add deck and run persistence`.

### Task 7: AutoPlayer

**Files:** `Auto/AutoPlayer.cs`, `AutoPlayerTests.cs`.

**Interfaces:** `static IReadOnlyList<SimEvent> AutoPlayer.PlayTurn(Run run, Deck deck)` plays cards until nothing affordable, then calls `EndTurn`. Order: unplayed Well first if any, then by priority (First, Normal, Last; Hold never), ties by higher cost first.
- [ ] Tests: `Plays_well_first`, `Hold_cards_never_played`, `Stops_when_unaffordable_and_ends_turn`, `Full_auto_run_completes_ten_turns`.
- [ ] Fail, implement, pass, commit `Add auto player`.

### Task 8: The card pool (~150 cards) and balance harness

**Files:** `Cards/cards.json` (replace test set; test fixtures move to `tests/.../fixtures/test_cards.json`), `tests/.../PoolHealthTests.cs`.

Content rules: about 25 Wells (charge 1-3, some with small on-play draw), 85 Engines, 40 Sparks. Themes that cross-connect: lifegain, damage, draw, tokens, charge, copy/double. At least 30 cards carry draw or dig. About 8 `Limited` cards (the doublers and copiers). Names and rules text original; no MTG terms (no "mana", "land", "creature", "tap", "cast", "graveyard").

- [ ] Tests: `Pool_has_140_to_160_cards`, `No_banned_terms_in_names_or_text`, `Every_card_survives_1000_random_runs` (random valid 60-250 decks, seeds 0..999, no exceptions), `Big_deck_sees_enough_cards` (a 250-card deck built from the draw-heavy cards sees at least 60 cards on average over 200 seeds), `Some_seed_reaches_infinite` (a known combo deck fixture goes infinite on at least one seed).
- [ ] Fail where applicable, write cards, pass, commit `Add starting card pool`.

### Task 9: Godot project and procedural card art

**Files:** `game/project.godot`, `game/StonerBone.Game.csproj` (refs Core), `game/Art/CardArt.cs`, `game/Art/card_art.gdshader`, `game/Art/CardView.tscn`.

Install Godot 4.7 .NET edition first: the machine has the standard edition, which cannot run C#. `winget install GodotEngine.GodotEngine.Mono`, then confirm `godot --version` reports `.mono`.

**Interfaces:** `CardView : Control` with `void Bind(CardDef def)`. Art: shader uniforms derived from a stable hash of `Id` (FNV-1a) plus type: Well = slow concentric rings, Engine = rotating radial symmetry with fold count from trigger count, Spark = burst lines. Palette by dominant effect kind (lifegain green-teal, damage red-orange, draw blue-violet, charge gold, copy/double magenta). Frame shows name, cost, type, rules text, large and readable at 1080p.
- [ ] Step: `godot --headless --build-solutions --quit` exits 0.
- [ ] Step: a debug scene `ArtGallery.tscn` lays out all pool cards. Take a screenshot, check that every card renders, that two cards with different ids look different, and that the text is legible.
- [ ] Commit `Add Godot project and procedural card art`.

### Task 10: Play screen

**Files:** `game/Screens/Play.tscn`, `Play.cs`, `HandView.cs`, `BoardView.cs`, `Hud.cs`.

Behavior: hand along the bottom; drag a card onto the board or double-click to play; an unplayable card is dimmed, with the reason on hover (`PlayCheck`). HUD: turn N/10, Charge x/y, life, damage, chain counter, speed buttons [1x][Fast][Skip], [Auto] toggle, [End Turn]. Input is ignored while playback runs, except speed buttons. On run over, a results panel shows damage and life (Infinite shown as "∞ on turn N"), whether each is a new best, and top 5 contributing cards from the run log; then Play Again (new seed) or Back.
- [ ] Step: launch, play a full 10-turn run by hand with the default deck; confirm drag and double-click both play, dimmed cards refuse, results appear. Screenshot.
- [ ] Commit `Add play screen`.

### Task 11: Cascade playback

**Files:** `game/Playback/Playback.cs`, `FloatText.cs`, `PlaybackBatcher.cs` (pure C#, testable in Core.Tests via link) and test `PlaybackBatcherTests.cs`.

**Interfaces:** `PlaybackBatcher.Batch(IReadOnlyList<SimEvent>, int detailLimit = 60) -> List<PlaybackStep>` where `PlaybackStep(int SourceUid, string Label, Num LifeDelta, Num DamageDelta, int Count)`. The first `detailLimit` events are one step each; after that consecutive events from the same source merge into one step ("Bloodbloom ×38"). Speed: 1x = 120 ms per step, Fast = 15 ms, Skip = apply final state at once. Counters tween; chain counter climbs; screen shake scales with log10 of step damage; `CapReached` plays a distinct big moment and shows ∞.
- [ ] Tests: `Under_limit_one_step_per_event`, `Over_limit_merges_same_source`, `Totals_preserved_after_batching`, `Two_million_events_batch_under_500ms`.
- [ ] Step: run the infinite combo fixture deck in game; confirm no frame hitch over 100 ms (Godot profiler) and Skip ends playback within one frame.
- [ ] Commit `Add cascade playback`.

### Task 12: Deckbuilder

**Files:** `game/Screens/DeckBuilder.tscn`, `DeckBuilder.cs`.

Behavior: left, the full pool as a scrollable grid with text search and type/effect filters; right, the deck list with counts, total and validity (60-250, Limited). Click adds one, right-click removes one. Per-card Auto priority dropdown in the deck list. Charge curve bar chart. Save, Save As, Delete (no modal confirm; Delete moves the file to `decks/.trash`). Ships with one prebuilt 250-card deck named "Starter Machine" so the first launch can play immediately.
- [ ] Step: build a 61-card deck, save, restart the game, load it, play it. Screenshot.
- [ ] Commit `Add deckbuilder`.

### Task 13: Main menu and records screen

**Files:** `game/Screens/MainMenu.tscn/.cs`, `Records.tscn/.cs`.

Menu: Play (pick deck), Decks, Records, Quit. Records: per deck best damage and best life, last 20 runs with seed, date and Auto flag, each expandable to its per-card contribution.
- [ ] Step: complete two runs, confirm both appear and the best updates. Commit `Add menu and records`.

### Task 14: Icon, export, installer

**Files:** `assets/stonerbone.ico`, `game/export_presets.cfg`, `installer/installer.toml`, `.github/workflows/release.yml`.

- [ ] Icon: render a 1024px image procedurally with the card-art shader (keeps the no-AI-art rule), convert with Pillow to a multi-image .ico at 16/24/32/48/64/128/256. Set it as Godot's Windows export icon and the boot splash.
- [ ] Windows export preset, `godot --headless --export-release "Windows Desktop" build/StonerBone.exe` exits 0.
- [ ] Read `C:\Users\vexam\projects\Forge\docs\config-schema.md` and `docs\using-forge-in-ci.md`; write `installer.toml` (per-user install, Start menu shortcut, `icon = "assets/stonerbone.ico"`), pin `FORGE_VERSION` v0.4.1. Sign the exe (per `azure signing creds.txt`) before forging.
- [ ] Release workflow on tag: build, export, sign, forge, attach installer.
- [ ] Step: install the built installer locally, launch from the installed path, confirm window up.
- [ ] Commit `Add icon, export preset and installer`.
