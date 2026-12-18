# StonerBone Card Animations Design

## Intent

Play feels like reading a ticker. The user wants the cascade to look physical, the way MTG Arena's stack does: trigger cards pile up over everything, then resolve and drain away. Rule from the user: nothing blinks or appears instantly except text.

Reference: user-supplied capture (C:\Users\vexam\OneDrive\Videos\ZCR\ZCR_2026-12-17_17-24-56.mp4). Observed: stack anchored right edge, cards about 3x board size, each new card offset down-left (staggered fan); source card flares, a glowing streak arcs from source to stack; the card scales up in flight and lands with a glowing frame; on resolve the top card flashes, a beam/burst travels to its target, the target flares and its number counts up, the card fades and the pile slides back. Only motion grammar is replicated: no Arena art, layout or assets.

## Goals

- Stack: right-edge staggered fan, max about 8 visible cards, overflow shown as pile thickness plus a count.
- Trigger: source card flares, streak from source to stack, card scales up in flight, lands with glow.
- Resolve: top card flashes, beam or burst to target (life total, damage counter, board card), target reacts, card fades, pile slides.
- Big cascades: past the existing batcher detail limit, the stack becomes one glowing pile whose count spins up and drains.
- Draw: deck to hand slide; hand fans to make room.
- Play: card lifts and scales, arcs to board, lands with a glow; board cards slide to make room.
- Damage: target shakes with red sparks. Life gain: green pulse. Stat numbers roll, never jump.
- Tokens grow out of their source; cards leaving the board shrink and fade.
- Speed modes: 1x full; Fast same animations about 4x; Skip collapses the whole cascade into one stack-and-drain of about 1 s. Nothing pops in either mode. Text is the only thing allowed to change instantly.

## Non-goals

- No changes to rules, Core engine semantics, scoring or records.
- No sound (separate work).
- No Arena art, frames, fonts or UI layout.

## Anti-goals

- Frame drops during big cascades. 60 fps target; existing perf tests stay green.
- Per-event node allocation: a 1M-event cascade must not create 1M nodes.
- Animations that block input when the user wants to play the next card (playing a card while a stack drains queues normally, as today).

## Approaches

1. Tween-driven animation layer (chosen): one overlay CanvasLayer above the play screen; temporary pooled CardView copies and pooled effect sprites moved with Godot Tweens; playback emits cue events that the layer turns into motion. Cheap to tune in code, deterministic, GC-friendly with pools.
2. AnimationPlayer resources per effect: editor-authored, harder to parameterize per target and slower to tune from code.
3. Particle and shader-heavy effects: prettier ceiling, heavier GPU and harder to bound at 1M events.

## Decided how

- Godot 4.7.2 + C#, existing game/ project. New code lives under game/Animation/.
- Playback (game/Playback) emits typed cues (TriggerFired, Resolved with target, CardDrawn, CardPlayed, TokenCreated, CardLeft, StatChanged); the animation layer subscribes. Core's PlaybackBatcher may gain fields needed for targets but no rule changes.
- Fixed pools for card copies and effect sprites, sized at startup.

## Left to the builder

Exact easing curves, durations, glow colors, spark visuals, pool sizes, how the count-pile looks, and how hand fanning is computed. Tune by screenshots against the reference capture.
