# Card Animations Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Replace the ticker-style cascade with physical card motion: a right-edge trigger stack that fills and drains, flights from source to stack and from stack to target, animated draw, play, token and leave, with nothing popping in except text.

**Architecture:** Core's `PlaybackBatcher` tags each step with what kind of beat it is and what it hits. `CascadePlayback` keeps owning pacing, HUD counters and Skip, and additionally emits typed cues through an `ICueSink`. A new `AnimationLayer` (CanvasLayer under `game/Animation/`) turns cues into Tweens on pooled card copies and pooled effect sprites. `BoardView` and `HandView` stop snapping: new children start hidden and are revealed by cues, removed ones shrink out, layout changes slide.

**Tech Stack:** .NET 8, C# 12, xUnit, Godot 4.7.2 .NET (Tween, CanvasLayer, Line2D; no particle nodes), Forge `lwforge` v0.4.1, Azure Trusted Signing.

**Spec:** `docs/superpowers/specs/2026-12-17-card-animations-design.md`. Reference frames: `C:/Users/vexam/AppData/Local/Temp/claude/s/047007930040/scratchpad/vid/sheet_01.jpg` .. `sheet_10.jpg`.

## Global Constraints

- Godot 4.7.2 + C#, existing `game/` project. New code lives under `game/Animation/`.
- No changes to rules, Core engine semantics, scoring or records. Core changes are limited to `src/StonerBone.Core/Playback/`.
- No sound. No Arena art, frames, fonts or UI layout.
- Nothing blinks or appears instantly except text. This holds at 1x, Fast and Skip.
- Speeds: 1x full; Fast same animations about 4x; Skip collapses the cascade into one stack-and-drain of about 1 s.
- Stack: right edge, staggered fan offset down-left, cards about 3x board tile size, max about 8 visible, overflow shown as pile thickness plus a count.
- Fixed pools for card copies and effect sprites, sized at startup. A 1M-event cascade must not create 1M nodes.
- 60 fps target. `dotnet test -c Release` stays green, Perf category included.
- Commits as `Locke Werks <archon@lockewerks.com>`, no AI trailers, no em dashes in code, comments or messages. File content goes through Write/Edit, never heredocs.
- `--autotest-cascade` must keep printing `skip finished playback: True`: Skip still ends logical playback (and calls done) inside the press; the 1 s collapse is cosmetic and runs after done.

## Review Focus

1. Skip pressed mid-flight: every pooled copy in motion must land or fade, never freeze half way or vanish in one frame; board and hand children hidden for a pending reveal must end visible. Test: Task 8 autotest asserts zero hidden board tiles and hand cards 1.2 s after Skip.
2. A new run (`Start`) or leaving the screen while animations run: `Cancel` must return every pooled node to the pool with no tween still writing to it. Test: Task 3 `Reset()` contract, checked in Task 8 by pool `InUse == 0` after `Start(deck)`.
3. 1M-event cascade at Fast: active node count stays bounded. Test: Task 8 logs `GetTree().GetNodeCount()` max during cascade and fails if it exceeds baseline plus pool sizes plus 64.
4. Source card not on board (a Spark, or a tile scrolled out of view): flights must start from a clamped board point, as `CascadePlayback.Origin` does today. Test: Task 4 uses `AnimationLayer.SourcePoint(cardId)` which falls back to board center; Task 8 screenshot covers a Spark play.
5. Hand of 100+ cards and draw-heavy turns: hand fan tweens must not allocate a tween per card per frame. Test: Task 7 retargets one existing tween per card; Task 8 keeps printing `max hand layout` under 8 ms.

---

## File Structure

- `src/StonerBone.Core/Playback/PlaybackBatcher.cs` (modify): `StepKind`, `StepTarget`, two new `PlaybackStep` fields.
- `tests/StonerBone.Core.Tests/PlaybackBatcherTests.cs` (modify): tests for the new fields.
- `game/Animation/Cues.cs` (create): cue records and `ICueSink`.
- `game/Animation/AnimTiming.cs` (create): speed to duration scaling, shared easing constants.
- `game/Animation/CardCopyPool.cs` (create): pooled `CardView` copies.
- `game/Animation/EffectPool.cs` (create): pooled glow, streak and spark nodes.
- `game/Animation/AnimationLayer.cs` (create): CanvasLayer, owns pools, dispatches cues, geometry lookups.
- `game/Animation/StackView.cs` (create): the right-edge fan and the count pile.
- `game/Animation/StatFx.cs` (create): shake plus red sparks, green pulse on HUD and tiles.
- `game/Playback/Playback.cs` (modify): emits cues, hands shake and floats to the layer where they overlap.
- `game/Screens/BoardView.cs` (modify): hidden-until-revealed tiles, shrink-out, sliding layout.
- `game/Screens/HandView.cs` (modify): hidden-until-revealed draws, tweened fan.
- `game/Screens/Hud.cs` (modify): stat label anchors for flights.
- `game/Screens/Play.cs` (modify): wiring in `BuildUi`, autotest additions.

---

### Task 1: Step kind and target in the batcher

**Files:**
- Modify: `src/StonerBone.Core/Playback/PlaybackBatcher.cs`
- Test: `tests/StonerBone.Core.Tests/PlaybackBatcherTests.cs`

**Interfaces:**
- Produces:
  - `public enum StepKind { Trigger, Played, Entered, Drawn, Stat, Charge, Cap }`
  - `[Flags] public enum StepTarget { None = 0, Life = 1, Damage = 2 }`
  - `PlaybackStep` gains trailing optional params `StepKind Kind = StepKind.Stat, StepTarget Target = StepTarget.None, bool IsToken = false` (positional record, appended after `IsCap` so existing call sites compile).

Rules: a detail step takes its kind from its event (`TriggerFired` Trigger, `CardPlayed` Played, `CardEntered` Entered, `CardDrawn` Drawn, `LifeChanged`/`DamageDone` Stat, `ChargeChanged` Charge, cap Cap). `Target` is the OR of Life when LifeDelta is nonzero and Damage when DamageDelta is nonzero. A merged run takes the kind of its first event and ORs targets. `IsToken` is true on an Entered step whose uid had no prior `CardPlayed` in this stream and was not in `known`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void Detail_steps_carry_kind_and_target()
{
    var events = new List<SimEvent>
    {
        new CardPlayed(1, 5, "bloodbloom"), new CardEntered(2, 5, "bloodbloom"),
        new TriggerFired(3, 5, EventKind.Enter, 1), new LifeChanged(4, 5, 3, 3),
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
public void Merged_run_ors_targets()
{
    var events = new List<SimEvent>();
    var seq = 0;
    for (var i = 0; i < 70; i++) events.Add(new LifeChanged(seq++, 7, 1, i + 1));
    events.Add(new DamageDone(seq++, 7, 1, 1));
    var tail = PlaybackBatcher.Batch(events, detailLimit: 60).Last();
    Assert.Equal(StepTarget.Life | StepTarget.Damage, tail.Target);
}
```

Use the real `EventKind` member that exists in Core for the trigger; read `src/StonerBone.Core/Sim` for its name.

- [ ] **Step 2: Run to see them fail**

Run: `dotnet test tests/StonerBone.Core.Tests -c Release --filter "FullyQualifiedName~PlaybackBatcherTests"`
Expected: build error, `StepKind` not defined.

- [ ] **Step 3: Implement the fields in `PlaybackBatcher.Batch`**

Track a `HashSet<int> played` for `CardPlayed` uids and the run's first kind and ORed target beside `runLife`/`runDamage`. Cap steps get `Kind = StepKind.Cap`.

- [ ] **Step 4: Run the whole suite**

Run: `dotnet test tests/StonerBone.Core.Tests -c Release`
Expected: all pass, Perf included.

- [ ] **Step 5: Commit**

`git add src/StonerBone.Core/Playback/PlaybackBatcher.cs tests/StonerBone.Core.Tests/PlaybackBatcherTests.cs` then `git commit -m "Tag playback steps with kind, target and token"`

---

### Task 2: Cue types and emission from CascadePlayback

**Files:**
- Create: `game/Animation/Cues.cs`, `game/Animation/AnimTiming.cs`
- Modify: `game/Playback/Playback.cs`

**Interfaces:**
- Consumes: Task 1 `StepKind`, `StepTarget`, `PlaybackStep.IsToken`.
- Produces (namespace `StonerBone.Game.Animation`):
  - `public abstract record Cue;`
  - `TriggerFired(string CardId, int Count)`, `Resolved(string CardId, StepTarget Target, Num Life, Num Damage, int Count)`, `CardDrawn(string CardId)`, `CardPlayed(string CardId)`, `TokenCreated(string CardId, string SourceCardId)`, `CardLeft(string CardId)`, `StatChanged(StepTarget Target, Num Delta)`, `CascadeBegin(int StepCount)`, `CascadeEnd(bool Skipped, long TotalTriggers)`, all `sealed record ... : Cue`. Name them `TriggerCue`, `ResolveCue`, `DrawCue`, `PlayCue`, `TokenCue`, `LeaveCue`, `StatCue`, `BeginCue`, `EndCue` to avoid clashing with Core's `SimEvent` records.
  - `public interface ICueSink { void Cue(Cue cue); void Reset(); PlaybackSpeed Speed { set; } }`
  - `public static class AnimTiming { public static double Scale(PlaybackSpeed s); }` returning 1.0 for Normal, 0.25 for Fast, 0.25 for Skip (the collapse uses its own fixed 1 s budget). Holds the shared constants: `Flight = 0.32`, `Land = 0.14`, `Resolve = 0.28`, `Drain = 0.22` seconds at 1x.
  - `CascadePlayback.Cues` property: `ICueSink? Cues { get; set; }` (null keeps today's behaviour exactly).

Emission rules inside `CascadePlayback`:
- `Begin()` emits `BeginCue(StepCount)`.
- `ConsumeBeat()` emits per consumed step, capped at 4 cues per frame like `Pulse` is today (beats past the cap fold into the next `TriggerCue.Count`). Trigger steps emit `TriggerCue`; a Stat step following a trigger from the same source emits `ResolveCue`; Played emits `PlayCue`; Entered with `IsToken` emits `TokenCue` with the source being the last trigger's card id; Drawn emits `DrawCue`.
- `Finish()` emits `EndCue(skipped: _speed == Skip, _chain)` before invoking done.
- `CardLeft` comes from `BoardView` (Task 6), not from playback, since Core has no leave event.
- `Cancel()` calls `Cues?.Reset()`.

- [ ] **Step 1: Create the two files with the types above.**
- [ ] **Step 2: Add emission to `Playback.cs` per the rules.** Existing ticker, floats, pulse and cap moment stay untouched in this task.
- [ ] **Step 3: Build**

Run: `dotnet build game/StonerBone.Game.csproj -c Debug`
Expected: 0 errors.

- [ ] **Step 4: Regression run of the cascade autotest**

Run (PowerShell): `& "C:/Users/vexam/tools/Godot_v4.7.2-stable_mono_win64/Godot_v4.7.2-stable_mono_win64_console.exe" --path game -- --autotest-cascade --shots=$env:TEMP/sb-shots/t2`
Expected: log contains `skip finished playback: True` and `infinite reached: True`, max playback tick under 4 ms.

- [ ] **Step 5: Commit** `git commit -m "Emit animation cues from cascade playback"`

---

### Task 3: AnimationLayer and pools

**Files:**
- Create: `game/Animation/CardCopyPool.cs`, `game/Animation/EffectPool.cs`, `game/Animation/AnimationLayer.cs`
- Modify: `game/Screens/Play.cs` (`BuildUi` only), `game/Screens/Hud.cs`

**Interfaces:**
- Consumes: Task 2 `ICueSink`, cue records, `AnimTiming`.
- Produces:
  - `CardCopyPool(Node parent, PackedScene scene, int size)`; `CardView? Take(CardDef def)` (null when exhausted: caller degrades to an effect-only animation); `void Give(CardView v)`; `int InUse`. Copies are bound with `CardView.Bind`, `MouseFilter` ignored via `HandCard.IgnoreMouse`. Size 24.
  - `EffectPool(Node parent)` with `Glow TakeGlow()`, `Line2D TakeStreak()`, `Node2D TakeSparks()` and matching `Give` methods, `int InUse`. Sizes: 24 glows, 16 streaks, 16 spark bursts. Glow is a `TextureRect` with a radial gradient texture built once in code, additive `CanvasItemMaterial`. Spark burst is a `Node2D` drawing 10 short line segments in `_Draw`, animated by one tween on a `progress` property.
  - `public partial class AnimationLayer : CanvasLayer, ICueSink` with `Layer = 5` (above the play screen, below the results panel's ZIndex path; verify results still draw on top, raise results to its own CanvasLayer 6 if not).
  - `void Attach(Hud hud, BoardView board, HandView hand, Func<string, CardDef?> defOf)`.
  - Geometry: `Vector2 SourcePoint(string cardId)` (board tile center, clamped to board rect, board center fallback, same rule as `CascadePlayback.Origin`), `Vector2 StatPoint(StepTarget t)` (from `Hud.LifeLabel` / `Hud.DamageLabel` global rect centers), `Vector2 DeckPoint` (bottom-left corner of the hand strip), `Rect2 StackRect` (right 22% of the viewport between HUD bottom and hand top).
  - `void Reset()` kills every tween it created, returns all pooled nodes, and leaves `InUse == 0` on both pools.
  - `CardCopyPool.InUse` and `EffectPool.InUse` exposed through `AnimationLayer.PooledInUse` for the autotest.
- `Hud.cs`: no new state; `LifeLabel`/`DamageLabel` already exist and are what `StatPoint` reads.

- [ ] **Step 1: Write the pools.** All nodes created in the constructor; `Take` never calls `new` on a Node.
- [ ] **Step 2: Write `AnimationLayer` with `Cue` dispatching to empty handlers per cue type, `Reset`, geometry helpers.**
- [ ] **Step 3: Wire in `Play.BuildUi`:** create the layer after `CascadePlayback`, `Attach`, then `cascade.Cues = layer`. `Hud.SpeedChosen` also sets `layer.Speed`.
- [ ] **Step 4: Build and run the cascade autotest** (command as Task 2, shots to `t3`). Expected: same pass lines as Task 2.
- [ ] **Step 5: Commit** `git commit -m "Add animation layer with pooled card copies and effects"`

---

### Task 4: The trigger stack

**Files:**
- Create: `game/Animation/StackView.cs`
- Modify: `game/Animation/AnimationLayer.cs` (TriggerCue, ResolveCue, BeginCue, EndCue handlers)

**Interfaces:**
- Consumes: Task 3 pools and geometry.
- Produces: `public partial class StackView : Control` with `void Push(CardDef def, Vector2 from)`, `void ResolveTop(Vector2 to, Color beam)`, `void SetOverflow(long count)`, `void Drain(double seconds)`, `int Visible` (cards currently fanned), `long Pending` (count shown on the pile).

Behaviour (spec values, the rest left to the builder and tuned by screenshot):
- Card copies at 3x board tile scale (`BoardView` tile scale is 0.42, so 1.26 of `CardView.CardSize`, clamped so the fan fits `StackRect`).
- Fan anchored at the right edge; each new card offset down-left from the previous.
- Max 8 visible. Beyond that, the oldest visible card merges into the pile: pile thickness grows (up to 6 offset back plates drawn as plain StyleBox panels) and a text count shows `Pending`.
- Push: source flare (glow on `from`), streak `Line2D` arcing from `from` to slot, card copy flies along the arc scaling from tile size to stack size over `Flight`, lands with a glow frame over `Land`.
- ResolveTop: top card flashes (modulate up and back), streak or burst travels to `to`, card fades out, remaining cards slide one slot back over `Drain`.
- Past `CascadePlayback.DetailLimit` steps the stack stops pushing individual copies and switches to pile mode: one glowing pile, `SetOverflow` spins the count up as triggers arrive and down as resolves land.
- `EndCue(Skipped: true)`: run a 1 s collapse: all visible cards and the pile slide together into one stack, then drain off to the right while the count spins to 0. `EndCue(false)`: drain whatever remains over `Drain` per card, capped at 0.6 s total.
- Resolve target: `StatPoint(Damage)` when Target has Damage, else `StatPoint(Life)` when it has Life, else `SourcePoint(cardId)`.

- [ ] **Step 1: Implement `StackView` and the handlers.**
- [ ] **Step 2: Add screenshot hooks to the cascade autotest in `Play.cs`:** `Shot("anim-stack-fan.png")` the first frame `StackView.Visible >= 5`; `Shot("anim-stack-pile.png")` the first frame `Pending > 8`. These lines go beside the existing `midShot` logic. (This is the only Play.cs change in this task.)
- [ ] **Step 3: Run the autotest** (shots to `t4`), then open both PNGs with the Read tool and compare against `sheet_02.jpg` and `sheet_05.jpg`: fan on the right, offset down-left, count visible on the pile. Expected log lines as Task 2.
- [ ] **Step 4: Commit** `git commit -m "Animate triggers onto a right-edge stack and drain it"`

---

### Task 5: Stat reactions

**Files:**
- Create: `game/Animation/StatFx.cs`
- Modify: `game/Animation/AnimationLayer.cs` (StatCue handler), `game/Playback/Playback.cs` (shake ownership)

**Interfaces:**
- Consumes: Task 3 `EffectPool`, `StatPoint`.
- Produces: `public sealed class StatFx` with `void Damage(Control target, Vector2 at, double log10)`, `void Heal(Control target, Vector2 at)`.

Behaviour: damage shakes the target control (HUD damage label, or the tile when the resolve hit a tile) and fires a red spark burst; life gain pulses green (modulate tween on the label plus a green glow). Numbers roll: `CascadePlayback.TweenHud` already approaches the target; reduce its rate so a single beat rolls over about 0.3 s at 1x (`delta * 6` instead of `delta * 14`), keeping Skip's instant final values since Skip ends playback. Screen shake stays in `CascadePlayback`; StatFx shakes only its target control.

- [ ] **Step 1: Implement StatFx and the handler.**
- [ ] **Step 2: Change the HUD approach rate in `Playback.cs`.**
- [ ] **Step 3: Autotest run** (shots to `t5`) with an added `Shot("anim-stat-hit.png")` taken 3 frames after the first `ResolveCue` that has Damage (count it via a public `AnimationLayer.ResolvesSeen`). Read the PNG: red sparks at the damage label.
- [ ] **Step 4: Commit** `git commit -m "Shake and spark on damage, pulse on life, roll the counters"`

---

### Task 6: Board enter, leave and slide

**Files:**
- Modify: `game/Screens/BoardView.cs`, `game/Animation/AnimationLayer.cs` (PlayCue, TokenCue handlers)

**Interfaces:**
- Consumes: Task 3 `CardCopyPool`, `SourcePoint`.
- Produces on `BoardView`:
  - `event Action<string>? TileLeft` raised per removed card id during `Refresh` (the layer turns it into a `LeaveCue` handler).
  - `bool HidePending` set by playback before `Refresh`: when true, newly created tiles start `Modulate.A = 0` and are listed in `PendingReveal`.
  - `void Reveal(string cardId, bool grow)` makes a pending tile visible: `grow` scales it from 0.2 at its pivot over `Land`; without grow it fades in over `Land`.
  - `void RevealAll()` reveals every pending tile with a fade (called on `EndCue`).

Behaviour: removed tiles are reparented into an overlay-free wrapper position (keep them in the flow with `CustomMinimumSize` tweened to zero width) while they shrink and fade over 0.25 s, then free. Remaining tiles slide because the flow reflows as the shrinking tile's minimum size tweens down; new tiles enter with minimum size tweened from zero so neighbours slide apart. `PlayCue`: the layer flies a card copy from the hand position (Task 7 provides `HandView.LastPlayedRect`; until then use `DeckPoint`) in an arc, lifting and scaling to 1.1 then landing at the tile rect, then calls `Reveal(id, false)` and gives the copy back. `TokenCue`: `Reveal(id, grow: true)` with pivot at the source tile, plus a glow at the source.

`CascadePlayback.Start` calls `_refreshStatic()`; set `board.HidePending = true` around that call through a new `Action<bool> setHidePending` parameter on `Attach` (append it; Play passes `b => _board.HidePending = b`).

- [ ] **Step 1: Implement BoardView changes.**
- [ ] **Step 2: Implement the two handlers and the `Attach` parameter.**
- [ ] **Step 3: Autotest run** (shots to `t6`) with `Shot("anim-board-enter.png")` the frame after the first `PlayCue`. Read it: card copy mid-arc over the board, target slot open.
- [ ] **Step 4: Commit** `git commit -m "Grow, slide and shrink board tiles instead of snapping"`

---

### Task 7: Hand draw, fan and play lift

**Files:**
- Modify: `game/Screens/HandView.cs`, `game/Animation/AnimationLayer.cs` (DrawCue handler)

**Interfaces:**
- Consumes: Task 3 geometry, Task 6 `PlayCue` handler.
- Produces on `HandView`:
  - `bool HidePending` as on BoardView: new `HandCard`s start transparent and are queued in draw order.
  - `bool RevealNext(string cardId, Vector2 from)` slides the next pending card with this def from `from` to its slot over `Flight`, returns false when none is pending.
  - `void RevealAll()`.
  - `Rect2 LastPlayedRect` captured in `PlayRequested` dispatch before the card leaves the hand.

Behaviour: `Layout()` stops assigning `Position` directly. Each `HandCard` gets one persistent `Tween` field; Layout kills and recreates only that card's tween toward the new slot over 0.18 s at 1x (scaled by `AnimTiming`). Hover lift keeps its current instant feel (it is input feedback, not game state). Drag ghost stays as is. `DrawCue` calls `RevealNext(id, DeckPoint)`; when none is pending (the hand rebuild has not run yet because of `_handDirty`), the layer keeps the cue in a small queue of up to 16 and retries next frame.

Hand `HidePending` is set by the same `setHidePending` call as the board (Play.cs passes both, one line change in the lambda).

- [ ] **Step 1: Implement HandView changes.**
- [ ] **Step 2: Implement the DrawCue handler and switch `PlayCue` to use `LastPlayedRect`.**
- [ ] **Step 3: Autotest run** (shots to `t7`). Existing `max hand layout` print must stay under 8 ms. Add `Shot("anim-draw.png")` the frame after the first `DrawCue`; read it: a card mid-slide from the bottom left, neighbours spreading.
- [ ] **Step 4: Run the normal autotest too:** `... --path game -- --autotest --shots=$env:TEMP/sb-shots/t7a`. Expected: its double-click and drag lines report the hand shrinking and board growing as before.
- [ ] **Step 5: Commit** `git commit -m "Slide drawn cards in and fan the hand with tweens"`

---

### Task 8: Skip collapse, bounds and the full verification pass

**Files:**
- Modify: `game/Screens/Play.cs` (cascade autotest only), `game/Playback/Playback.cs` (only if the checks below fail)

**Interfaces:**
- Consumes: everything above; `AnimationLayer.PooledInUse`, `StackView.Pending`, `BoardView.PendingReveal`, `HandView` pending count (expose `int PendingCount` on both views if Task 6/7 did not).

Checks added to `RunCascadeAutotest`, each printed as `[anim] <name>: True|False`:
- `skip collapse visible`: after the existing Skip press, `Shot("anim-skip-collapse.png")` 15 frames later; `StackView.Visible + Pending > 0` at that frame (collapse is running), and 1.2 s later `PooledInUse == 0` and both views' pending counts are 0.
- `reset on new run`: right after `Start(deck)` during a cascade, `PooledInUse == 0`.
- `node bound`: record `GetTree().GetNodeCount()` before the first attempt; track the max while busy; pass when max is at most baseline plus 24 + 24 + 16 + 16 + 64.
- `frame budget`: existing `max frame while busy` stays under 50 ms outside GC pauses; print the 99th percentile busy frame too and require it under 17.5 ms at Fast.

- [ ] **Step 1: Add the checks.**
- [ ] **Step 2: Run** `& "<godot console>" --path game -- --autotest-cascade --shots=$env:TEMP/sb-shots/t8`
Expected: every `[anim]` line True, `skip finished playback: True`, `infinite reached: True`.
- [ ] **Step 3: Read every `anim-*.png` from `t4` to `t8`** and confirm no frame shows a card at full opacity in a spot it was not in on the previous shot without a motion trail or glow (the "nothing pops" rule). Note any tuning in the commit body.
- [ ] **Step 4: Core suite** `dotnet test tests/StonerBone.Core.Tests -c Release`. Expected: all pass.
- [ ] **Step 5: Commit** `git commit -m "Check skip collapse, pool reset and node bounds in the cascade autotest"`

---

### Task 9: Re-export, sign and reinstall locally

**Files:** none committed. Work in `C:/Users/vexam/AppData/Local/Temp/claude/s/047007930040/scratchpad/release/`.

Follow `.github/workflows/release.yml` step for step, locally:

- [ ] **Step 1: Tests and build.** `dotnet test tests/StonerBone.Core.Tests -c Release --filter "Category!=Perf"` then `dotnet build game/StonerBone.Game.csproj -c ExportRelease`. Expected: pass, 0 errors.
- [ ] **Step 2: Stamp a local version** into a scratch copy of `installer/installer.toml` (copy it into the scratch folder and fix its relative `icon` path). Version: the next patch after `git describe --tags --abbrev=0`, written the way the workflow's "Stamp version from tag" step writes it; stamp `export_presets.cfg` the same way in a scratch copy and pass that copy's values, or restore the tracked file with `git checkout -- game/export_presets.cfg` right after export. Do not edit the tracked `installer.toml` or `export_presets.cfg`.
- [ ] **Step 3: Export.** Set `UseSharedCompilation=false`, `MSBUILDDISABLENODEREUSE=1`, `DOTNET_CLI_USE_MSBUILD_SERVER=0`, then with the console exe: `--headless --path game --import`, then `--headless --path game --export-release "Windows Desktop" <scratch>/stage/StonerBone.exe`. Expected: exit 0, exe contains `StonerBone.Game.dll` and `StonerBone.Core.dll` (same ASCII scan as the workflow).
- [ ] **Step 4: Sign the payload.** Read `C:\Users\vexam\projects\azure signing creds.txt` first. This repo has no `signing\metadata.json`; write one in the scratch folder with Endpoint `https://eus.codesigning.azure.net`, CodeSigningAccountName `specterpoint`, CertificateProfileName `specterpoint`, and the `ExcludeCredentials` list from the creds file. Run signtool with `/fd SHA256 /tr http://timestamp.acs.microsoft.com /td SHA256 /dlib <LOCALAPPDATA>\Microsoft\MicrosoftArtifactSigningClientTools\Azure.CodeSigning.Dlib.dll /dmdf <scratch>\metadata.json` on every exe and dll under `stage`. Expected: `Get-AuthenticodeSignature` Valid. An accepted request that then fails is Azure's side: stop and report.
- [ ] **Step 5: Forge.** `gh release download v0.4.1 --repo Locke-Werks/Forge --pattern '*.exe' --dir <scratch>/tools`; `lwforge build --config <scratch>/installer.toml --payload <scratch>/stage --stub <scratch>/tools/lwstub.exe --out <scratch>/dist/StonerBone-Setup-<v>.exe`; sign the installer the same way; `lwforge inspect` it. Expected: exit 0, signature Valid.
- [ ] **Step 6: Install and launch.** Stop any running `StonerBone`, run the installer silently per Forge docs (`C:\Users\vexam\projects\Forge\docs\config-schema.md` and `using-forge-in-ci.md` for the flag), confirm `%LOCALAPPDATA%\Programs\StonerBone\StonerBone.exe` has the new file version, launch it through `explorer.exe` so it runs unelevated, and confirm the process and window are up.
- [ ] **Step 7: Report** installer path, version, signature status, install path and launch result. Nothing to commit.

---

## Open Questions

1. Spec anti-goal says playing a card while a stack drains "queues normally, as today". Today `Play.TryPlay` ignores input while `_busy`; nothing queues. This plan keeps today's behaviour. If queueing is wanted, it is a separate task in `Play.cs`.
2. Core has no event for a card leaving the board. This plan derives leaves from `BoardView.Refresh` diffs, which only fire when a whole card id disappears (tiles are grouped per id). Leaves of one copy among several show as a badge change, not a shrink.
3. Skip: the autotest requires Skip to end playback inside the press. This plan keeps that and makes the 1 s collapse cosmetic, after done. If the user wants input held during the collapse, the autotest assertion changes.
