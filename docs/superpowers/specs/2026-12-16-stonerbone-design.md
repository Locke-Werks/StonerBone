# StonerBone: design

Working title. A single-player Windows card game about building combo engines and watching them go off.

## Intent

The player's favorite way to play MTG Arena is building a huge (250-card) synergy deck and playing it against the bot to see how much life they can gain and how much damage they can deal. Winning is irrelevant. The draws are fun for three reasons: the cascade when the engine fires, shuffle variance (the same deck plays out differently every game), and the hands-on act of choosing a card and dragging or double-clicking it into play.

This game keeps those three things and drops the rest. It is meant to be played relaxed, slowly, and while impaired, so it must never punish slowness or demand fine reaction time.

## Goals

- Cascades that are a pleasure to watch: chains of triggers, climbing counters, numbers going absurd.
- One long-lived deck you keep tuning. Same deck, different game every run because of draw order.
- Hands-on card play: drag or double-click from hand, sequencing matters.
- Zero trigger prompts. Once a card is played, everything that follows resolves on its own.
- Scores comparable across runs so you can chase your own records.

## Non-goals

- No opponent that fights back, no AI strategy, no PvP, no online anything.
- No unlocks, currency, packs or progression. Every card is available from the start.
- No timers or time pressure of any kind.

## Anti-goals (failure even if it works)

- Any "choose a target / choose one" prompt during resolution.
- A large cascade that takes minutes of real time to watch with no way to speed it up.
- Slowdown or stutter at scale (hundreds of permanents, millions of triggers).
- Any card, name, art or mechanic copied from Magic: The Gathering. Mechanics are original.

## Constraints

- Windows desktop, native exe.
- Godot 4 with C# (.NET). Decided.
- Card art is fully procedural, generated from each card's type and mechanics (user decision). No AI-generated card art.
- Ship as a Forge installer, signed, with its own multi-resolution icon (house rules).

## Approaches considered

1. **Godot 4 + C# (chosen).** Built-in particles, tweens and screen shake for the cascade; C# is fast enough for a rules engine handling millions of events. Costs about 100 MB of runtime and the UI toolkit is middling for a large deckbuilder.
2. TypeScript + PixiJS in Tauri. Best for deckbuilder UI and iteration; heavy simulation in JS is the weak spot.
3. Rust + Bevy. Fastest engine, slowest to make look good. Wrong trade for a payoff-driven game.

The user picked 1.

## The game

### Run structure
- Solitaire against the **Dummy**, an endless target that never acts.
- A run is a **fixed 10 turns**. This makes scores comparable.
- Score is two separate records: **total damage dealt** and **final life**.
- Start: shuffle, draw an opening hand (builder's call on size, around 7), starting life (builder's call, around 20).

### Turn
1. Untap / refresh, Wells produce Charge, draw a card.
2. Player plays cards from hand by **dragging onto the board or double-clicking**, in any order, as long as Charge allows. Holding cards is allowed.
3. Each played card resolves fully, including every trigger it causes, before the next card can be played.
4. Player presses **End Turn**. End-of-turn triggers resolve.

An optional **Auto** toggle plays a turn for the player using per-card priorities set in the deckbuilder (play first / hold / play last). It is a convenience; manual play is the default.

### Charge and Wells (builder's call)
- Wells are drawn and played from hand, one Well per turn.
- Charge refills to the Wells' total each turn and does not carry over.
- Charge is spent only to play cards from hand, never mid-chain.

### Life
- Cards may spend life as a cost. Life never drops below 1, and the run cannot be lost. The 10 turns always play out.

### Infinite loops (user decision)
- When a resolution hits the event cap, the run earns an **Infinite** result for that stat (damage or life).
- Infinite records rank by **the turn they went infinite** (earlier is better), then by the remaining turns' totals as a tiebreak.
- Finite records rank by total, as normal. Any Infinite beats any finite.
- The cap number never appears in a score, so raising it later invalidates nothing.

### Deck size viability (user decision)
- Big decks must compete within the 10-turn format. The card pool carries heavy draw and dig (draw, look-at-top-N-and-play, draw-on-play effects as a recurring theme), so a 250-card deck churns through itself.
- Running out of library: drawing from an empty library does nothing.

### Seeding (builder's call)
- Every run is driven by a single seed (shuffle and all randomness). Seed is stored with the run log. Auto-played runs count toward records.

### Card types
- **Wells:** resource cards. Produce Charge every turn.
- **Engines:** stay on the board, fire on events.
- **Sparks:** one-shot effects that start or extend chains.

### Events engines can listen to (starting set)
Card enters the board, card played, life gained, damage dealt, card drawn, Charge produced, turn start, turn end. Effects can gain life, deal damage to the Dummy, draw, produce Charge, copy or double other triggers, and create tokens.

### No prompts
Any effect that needs a target picks it by a fixed rule printed on the card (e.g. "your largest Engine", "a random Engine", "each Engine"). Where a card could plausibly offer a choice, the deckbuilder can store a per-card default instead. Nothing asks the player during resolution.

### Decks
- 60 to 250 cards.
- No copy limit except a small set of cards marked as limited (builder's call on which, decided by playtesting).
- Starting card pool about 150 original cards, designed so that synergies cross-connect (lifegain feeds damage feeds draw feeds Charge).
- Multiple saved decks. Records are kept per deck.

### Records and run log
Best damage and best life per deck. Each run keeps a log showing which cards contributed how much, so the player can see what carried it.

## Architecture

**The simulation is separate from the presentation.** A pure C# rules engine resolves a play to completion at full speed and emits an event stream. The presentation layer plays that stream back.

- Small chains animate trigger by trigger.
- Large chains switch to a summarized view: batched triggers ("Bloodbloom ×38"), spinning counters, a chain counter.
- Playback speed control: 1x, fast, and skip-to-result. Skipping is free because the result is already computed.
- The engine must handle infinite or near-infinite loops: a hard cap on events per resolution, with the cap reached shown as a celebrated outcome rather than an error. Numbers use a type that cannot overflow at absurd scale (builder's call: BigInteger or double with large-number formatting).

Sketch of the play screen:

```
TURN 7          Charge 9/9           Dummy: -48,211
[Engine][Engine][Engine][Engine][Well][Well]...
  Bloodbloom triggers x38  -> +1,140 life
    Overflow Siphon x38    -> 1,140 dmg
      Echo Chamber doubles -> 2,280 dmg   CHAIN 112
Life: 3,412                [1x] [Fast] [Skip]   [Auto] [End Turn]
HAND: [card][card][card][card]
```

## Left to the builder

- Exact numbers: opening hand, starting life, Charge curve, event cap.
- The specific 150-card list, within the design above.
- Deckbuilder layout (search, filters, curve view).
- Visual style and audio, provided cascades read clearly and feel good.
- Save format and location (per-user app data).
