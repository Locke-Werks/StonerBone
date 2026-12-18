using System;
using System.Collections.Generic;
using Godot;
using StonerBone.Core;
using StonerBone.Core.Cards;
using StonerBone.Core.Playback;
using StonerBone.Game.Art;
using StonerBone.Game.Playback;
using StonerBone.Game.Screens;

namespace StonerBone.Game.Animation;

/// <summary>
/// Overlay above the play screen that turns playback cues into motion on pooled card copies and
/// effect sprites. It owns every tween it starts, so Reset can stop them all and hand every pooled
/// node back, whatever state a cascade was cut off in.
/// </summary>
public partial class AnimationLayer : CanvasLayer, ICueSink
{
    /// <summary>Copies for the stack: a full fan, the cards still leaving it, and the pile face.</summary>
    public const int CardPoolSize = 24;
    /// <summary>Copies for play and token flights, apart from the stack's so neither can starve the other.</summary>
    public const int FlightPoolSize = 12;

    private Hud _hud = null!;
    private BoardView _board = null!;
    private HandView _hand = null!;
    private Func<string, CardDef?> _defOf = _ => null;
    private CardCopyPool _cards = null!;
    private CardCopyPool _flightCards = null!;
    private EffectPool _fx = null!;
    private readonly List<Tween> _tweens = new();
    private int _pruneAt = 32;
    private PlaybackSpeed _speed = PlaybackSpeed.Normal;
    private StackView _stack = null!;
    private long _triggers;
    private StatFx _statFx = null!;

    public AnimationLayer()
    {
        Layer = 5;
    }

    public CardCopyPool Cards => _cards;
    public CardCopyPool FlightCards => _flightCards;
    public StackView Stack => _stack;
    public EffectPool Effects => _fx;
    public StatFx Stats => _statFx;

    /// <summary>Resolve cues received, and how many of them carried damage; the autotest keys shots off these.</summary>
    public long ResolvesSeen { get; private set; }
    public long DamageResolvesSeen { get; private set; }
    public long PlaysSeen { get; private set; }

    /// <summary>Pooled nodes currently out, for the autotest.</summary>
    public int PooledInUse => (_cards?.InUse ?? 0) + (_flightCards?.InUse ?? 0) + (_fx?.InUse ?? 0);

    /// <summary>Card copies refused because a pool was empty, stack and flight pools together.</summary>
    public long CardMisses => (_cards?.Misses ?? 0) + (_flightCards?.Misses ?? 0);

    /// <summary>Flights refused because every flight slot was busy, counted like a pool miss.</summary>
    public long FlightMisses { get; private set; }

    private CardView? TakeFlightCopy(CardDef def)
    {
        if (_flightCount < _flights.Length) return _flightCards.Take(def);
        FlightMisses++;
        return null;
    }

    public PlaybackSpeed Speed
    {
        get => _speed;
        set
        {
            _speed = value;
            if (_board != null && IsInstanceValid(_board)) _board.TimeScale = (float)AnimTiming.Scale(value);
            if (_hand != null && IsInstanceValid(_hand)) _hand.TimeScale = (float)AnimTiming.Scale(value);
        }
    }

    /// <summary>Builds the pools. The layer must already be in the tree.</summary>
    public void Attach(Hud hud, BoardView board, HandView hand, Func<string, CardDef?> defOf)
    {
        _hud = hud;
        _board = board;
        _hand = hand;
        _defOf = defOf;
        var scene = GD.Load<PackedScene>("res://Art/CardView.tscn");
        _cards = new CardCopyPool(this, scene, CardPoolSize);
        _flightCards = new CardCopyPool(this, scene, FlightPoolSize);
        _fx = new EffectPool(this);
        _stack = new StackView(this);
        AddChild(_stack);
        _statFx = new StatFx(this);
    }

    // ------------------------------------------------------------------ geometry

    /// <summary>
    /// Where a card's flight starts: its board tile centre, pulled inside the board so a tile scrolled
    /// out of view still launches from the board. A card not on the board (a Spark) uses the board centre.
    /// </summary>
    public Vector2 SourcePoint(string cardId)
    {
        var board = _board.GetGlobalRect();
        var tile = cardId.Length > 0 ? _board.TileFor(cardId) : null;
        var g = tile != null ? tile.GetGlobalRect().GetCenter() : board.GetCenter();
        return new Vector2(
            Mathf.Clamp(g.X, board.Position.X + 60, board.End.X - 60),
            Mathf.Clamp(g.Y, board.Position.Y + 60, board.End.Y - 40));
    }

    /// <summary>Centre of the Life or Damage counter; both flags give the point between them.</summary>
    public Vector2 StatPoint(StepTarget t)
    {
        var life = _hud.LifeLabel.GetGlobalRect().GetCenter();
        var damage = _hud.DamageLabel.GetGlobalRect().GetCenter();
        if (t == StepTarget.Life) return life;
        if (t == StepTarget.Damage) return damage;
        return (life + damage) / 2;
    }

    /// <summary>Bottom-left corner of the hand strip, where drawn cards come from.</summary>
    public Vector2 DeckPoint
    {
        get
        {
            var r = _hand.GetGlobalRect();
            return new Vector2(r.Position.X, r.End.Y);
        }
    }

    /// <summary>Right 22% of the viewport between the HUD's bottom edge and the hand's top edge.</summary>
    public Rect2 StackRect
    {
        get
        {
            var view = GetViewport().GetVisibleRect();
            var top = _hud.GetGlobalRect().End.Y;
            var bottom = _hand.GetGlobalRect().Position.Y;
            var w = view.Size.X * 0.22f;
            return new Rect2(view.End.X - w, top, w, Mathf.Max(0, bottom - top));
        }
    }

    // ------------------------------------------------------------------ tween ownership

    /// <summary>Creates a tween the layer will kill on Reset. Finished ones are dropped as new ones start.</summary>
    public Tween NewTween()
    {
        // Prune only when the list doubles past the last pruned size, so the scan is amortised over
        // many creations instead of running on every one once 32 tweens are alive.
        if (_tweens.Count >= _pruneAt)
        {
            _tweens.RemoveAll(t => !t.IsValid() || !t.IsRunning());
            _pruneAt = Math.Max(32, _tweens.Count * 2);
        }
        var tw = CreateTween();
        _tweens.Add(tw);
        return tw;
    }

    // ------------------------------------------------------------------ cues

    public void Cue(Cue cue)
    {
        switch (cue)
        {
            case BeginCue c: OnBegin(c); break;
            case TriggerCue c: OnTrigger(c); break;
            case ResolveCue c: OnResolve(c); break;
            case DrawCue c: OnDraw(c); break;
            case PlayCue c: OnPlay(c); break;
            case TokenCue c: OnToken(c); break;
            case LeaveCue c: OnLeave(c); break;
            case StatCue c: OnStat(c); break;
            case EndCue c: OnEnd(c); break;
        }
    }

    // Handlers are filled in by the tasks that give each cue its motion. A cue past the per-frame
    // cap can be dropped, so none of them may assume its partner (Resolve without Trigger) arrived.
    private void OnBegin(BeginCue c)
    {
        _triggers = 0;
        _stack.PileMode = false;
    }

    private void OnTrigger(TriggerCue c)
    {
        _triggers += c.Count;
        if (!_stack.PileMode && _triggers > CascadePlayback.DetailLimit)
        {
            _stack.PileMode = true;
            _stack.FoldAll();
        }
        // A card id with no definition, and every trigger in pile mode, lands as pile thickness only.
        // Folded triggers (several in one cue) send one copy and add the rest to the pile.
        _stack.Push(_defOf(c.CardId), SourcePoint(c.CardId));
        if (c.Count > 1) _stack.SetOverflow(_stack.Pending + c.Count - 1);
    }

    private void OnResolve(ResolveCue c)
    {
        var bits = (int)c.Target;
        Vector2 to;
        Color beam;
        if ((bits & (int)StepTarget.Damage) != 0) { to = StatPoint(StepTarget.Damage); beam = new Color(1f, 0.45f, 0.3f); }
        else if ((bits & (int)StepTarget.Life) != 0) { to = StatPoint(StepTarget.Life); beam = new Color(0.45f, 1f, 0.55f); }
        else { to = SourcePoint(c.CardId); beam = new Color(1f, 0.85f, 0.5f); }
        _stack.ResolveTop(to, beam);
        ResolvesSeen++;
        if (c.Damage > Num.Zero) DamageResolvesSeen++;

        // The reaction lands with the beam, so it waits one resolve flight.
        var delay = AnimTiming.Resolve * AnimTiming.Scale(_speed);
        if (c.Damage > Num.Zero)
            _statFx.Damage(_hud.DamageLabel, StatPoint(StepTarget.Damage), Log10(c.Damage), delay);
        if (c.Life > Num.Zero)
            _statFx.Heal(_hud.LifeLabel, StatPoint(StepTarget.Life), delay);
        else if (c.Life < Num.Zero)
            _statFx.Damage(_hud.LifeLabel, StatPoint(StepTarget.Life), Log10(Num.Zero - c.Life), delay);
    }

    private static double Log10(Num n) => n.Value.Sign > 0 ? System.Numerics.BigInteger.Log10(n.Value) : 0;

    public override void _Process(double delta)
    {
        var t0 = FrameProbe.Now();
        _statFx?.Update(delta);
        if (_flightCount > 0) UpdateFlights((float)delta);
        if (_glowCount > 0) UpdateGlows((float)delta);
        if (_drawCount > 0) RetryDraws();
        FrameProbe.Layer += FrameProbe.Since(t0);
    }

    // ------------------------------------------------------------------ draws

    // Draw cues that arrived before the hand rebuilt (it waits a frame), retried each frame. The hand
    // reveals in draw order whatever the cue says, so a count is all that is kept.
    private const int DrawQueueSize = 16;
    private int _drawCount;

    /// <summary>Hand cards a draw cue has flown in; the autotest keys a shot off it.</summary>
    public long DrawsRevealed { get; private set; }

    /// <summary>A drawn card arcs from the deck corner into its slot while its neighbours spread.</summary>
    private void OnDraw(DrawCue c)
    {
        if (_drawCount == 0 && _hand.RevealNext(DeckPoint)) { DrawsRevealed++; return; }
        if (!_hand.AwaitingReveal) return;
        // Full: dropped, and EndCue fades the card in.
        if (_drawCount == DrawQueueSize) return;
        _drawCount++;
    }

    private void RetryDraws()
    {
        while (_drawCount > 0)
        {
            if (!_hand.RevealNext(DeckPoint))
            {
                // Nothing will ever come for these: the rebuild ran and added no card.
                if (!_hand.AwaitingReveal) ClearDraws();
                return;
            }
            DrawsRevealed++;
            _drawCount--;
        }
    }

    private void ClearDraws()
    {
        _drawCount = 0;
    }

    // ------------------------------------------------------------------ play flights

    private struct Flight
    {
        public CardView View;
        public string CardId;
        public Vector2 From;
        public float StartScale, PeakScale;
        public float T, Dur, Hold;
        public bool Landed;
    }

    private readonly Flight[] _flights = new Flight[FlightPoolSize];
    private int _flightCount;
    public int FlightsInAir => _flightCount;

    /// <summary>Card id of the first landed flight, for the autotest log.</summary>
    public string LandingCard
    {
        get
        {
            for (var i = 0; i < _flightCount; i++)
                if (_flights[i].Landed) return _flights[i].CardId;
            return "";
        }
    }

    /// <summary>Crossfade progress (0 to 1) of the first landed flight, or -1; for the autotest.</summary>
    public float LandingProgress
    {
        get
        {
            for (var i = 0; i < _flightCount; i++)
                if (_flights[i].Landed) return _flights[i].T / Math.Max(0.001f, _flights[i].Hold);
            return -1;
        }
    }

    /// <summary>Progress (0 to 1) of the oldest play flight still in the air, or -1; for the autotest.</summary>
    public float FlightProgress => _flightCount > 0 && !_flights[0].Landed ? _flights[0].T / Math.Max(0.001f, _flights[0].Dur) : -1;
    private const float FlightStartScale = HandView.CardScale;

    /// <summary>
    /// A played card lifts out of the hand, swells a little, arcs over the board and settles onto
    /// its tile, which fades in under the copy as the copy fades out.
    /// </summary>
    private void OnPlay(PlayCue c)
    {
        PlaysSeen++;
        var def = _defOf(c.CardId);
        var v = def != null ? TakeFlightCopy(def) : null;
        if (v == null) { _board.Reveal(c.CardId, false); return; }
        // From the hand card itself, which the hand hides as the copy takes its place.
        var from = DeckPoint + new Vector2(HandView.SmallSize.X / 2, -HandView.SmallSize.Y / 2);
        var scale = FlightStartScale;
        if (_hand.TakePlayed(c.CardId, out var r))
        {
            from = r.GetCenter();
            scale = r.Size.X / CardView.CardSize.X;
        }
        Launch(v, c.CardId, from, scale, Math.Max(scale, FlightStartScale) * 1.1f, 1.6f);
    }

    private void Launch(CardView v, string cardId, Vector2 from, float startScale, float peakScale, float durMul)
    {
        v.ZIndex = 50;
        v.ZAsRelative = false;
        v.Position = from - CardView.CardSize / 2;
        v.Scale = Vector2.One * startScale;
        _flights[_flightCount++] = new Flight
        {
            View = v,
            CardId = cardId,
            From = from,
            StartScale = startScale,
            PeakScale = peakScale,
            Dur = (float)(AnimTiming.Flight * durMul * AnimTiming.Scale(_speed)),
            Hold = 2 * _board.FadeDuration,
        };
    }

    /// <summary>
    /// Where a card lands on its pile now: the next copy's slot in flight, the top copy once landed.
    /// Tracked every frame since neighbours slide.
    /// </summary>
    private Vector2 TileCenter(string cardId, bool landed) => _board.LandPoint(cardId, landed) ?? SourcePoint(cardId);

    private void UpdateFlights(float dt)
    {
        for (var i = 0; i < _flightCount; i++)
        {
            ref var f = ref _flights[i];
            f.T += dt;
            var to = TileCenter(f.CardId, f.Landed);
            if (!f.Landed)
            {
                var k = Math.Min(1f, f.T / Math.Max(0.001f, f.Dur));
                var e = Curves.SineInOut(k);
                // Lift and swell over the first third, then shrink onto the tile.
                var scale = k < 0.33f
                    ? Mathf.Lerp(f.StartScale, f.PeakScale, k / 0.33f)
                    : Mathf.Lerp(f.PeakScale, BoardView.TileScaleValue, (k - 0.33f) / 0.67f);
                // The control point follows the tile, which can still be sliding while the card flies.
                var at = Curves.Bezier(f.From, Curves.ArcControl(f.From, to), to, e);
                f.View.Scale = Vector2.One * scale;
                f.View.Position = at - CardView.CardSize / 2;
                f.View.Rotation = Mathf.Sin(k * Mathf.Pi) * -0.08f;
                if (k >= 1f)
                {
                    f.Landed = true;
                    f.T = 0;
                    f.View.Rotation = 0;
                    _board.Reveal(f.CardId, false);
                    LandGlow(to);
                }
                continue;
            }
            f.View.Position = to - CardView.CardSize / 2;
            // The copy stays opaque while the tile fades in under it over the board's own fade time,
            // then fades over the now opaque tile, so the card never dips at any speed.
            var h = Math.Min(1f, f.T / Math.Max(0.001f, f.Hold));
            f.View.Modulate = new Color(1, 1, 1, h < 0.5f ? 1 : 2 - 2 * h);
            if (h < 1f) continue;
            _flightCards.Give(f.View);
            _flights[i] = _flights[--_flightCount];
            _flights[_flightCount] = default;
            i--;
        }
    }

    private void LandGlow(Vector2 at, float alpha = 0.85f)
    {
        var g = _fx.TakeGlow();
        if (g == null) return;
        var size = BoardView.TileExtent * 1.6f;
        g.Size = size;
        g.PivotOffset = size / 2;
        g.Position = at - size / 2;
        g.ZIndex = 49;
        g.ZAsRelative = false;
        g.Modulate = new Color(1f, 0.85f, 0.45f, alpha);
        if (_glowCount == _glows.Length) { _fx.Give(g); return; }
        _glows[_glowCount++] = new FadingGlow { Glow = g, Alpha = alpha, Dur = (float)(AnimTiming.Land * AnimTiming.Scale(_speed) * 3) };
    }

    // Landing glows fade per frame from a fixed array: no tween or closure per landing.
    private struct FadingGlow
    {
        public Glow Glow;
        public float T, Dur, Alpha;
    }

    private readonly FadingGlow[] _glows = new FadingGlow[EffectPool.GlowCount];
    private int _glowCount;

    private void UpdateGlows(float dt)
    {
        for (var i = 0; i < _glowCount; i++)
        {
            ref var g = ref _glows[i];
            g.T += dt;
            var k = Math.Min(1f, g.T / Math.Max(0.001f, g.Dur));
            g.Glow.Modulate = new Color(1f, 0.85f, 0.45f, g.Alpha * (1 - k));
            if (k < 1f) continue;
            _fx.Give(g.Glow);
            _glows[i] = _glows[--_glowCount];
            _glows[_glowCount] = default;
            i--;
        }
    }

    /// <summary>A token grows out of the card that made it, with a glow where it came from.</summary>
    private void OnToken(TokenCue c)
    {
        var src = SourcePoint(c.SourceCardId);
        LandGlow(src, 0.7f);
        // A copy arcs out of the source, growing from a fifth of tile size; without one the tile
        // grows in place about the source side.
        var def = _defOf(c.CardId);
        var v = def != null ? TakeFlightCopy(def) : null;
        if (v == null) { _board.Reveal(c.CardId, true, src); return; }
        var small = BoardView.TileScaleValue * 0.2f;
        Launch(v, c.CardId, src, small, BoardView.TileScaleValue * 1.15f, 1.2f);
    }

    /// <summary>Lands or drops every flight in progress, revealing its tile.</summary>
    private void EndFlights()
    {
        for (var i = 0; i < _flightCount; i++)
        {
            ref var f = ref _flights[i];
            if (IsInstanceValid(f.View)) _flightCards.Give(f.View);
            if (_board != null && IsInstanceValid(_board)) _board.Reveal(f.CardId, false);
            f = default;
        }
        _flightCount = 0;
    }
    private void OnLeave(LeaveCue c) { }
    private void OnStat(StatCue c) { }
    private void OnEnd(EndCue c)
    {
        // Cues past the per-frame cap can be dropped, so anything still hidden fades in now.
        _board.RevealAll();
        ClearDraws();
        _hand.RevealAll();
        if (c.Skipped) { _stack.Collapse(c.TotalTriggers); return; }
        var n = Math.Max(1, _stack.Visible);
        _stack.Drain(Math.Min(0.6, AnimTiming.Drain * AnimTiming.Scale(_speed) * n));
    }

    /// <summary>Stops every tween and returns every pooled node, leaving both pools at zero in use.</summary>
    public void Reset()
    {
        foreach (var t in _tweens)
            if (t.IsValid()) t.Kill();
        _tweens.Clear();
        _pruneAt = 32;
        _stack?.Clear();
        _statFx?.Clear();
        EndFlights();
        Array.Clear(_glows);
        _glowCount = 0;
        if (_board != null && IsInstanceValid(_board)) _board.SettleAll();
        ClearDraws();
        if (_hand != null && IsInstanceValid(_hand)) _hand.ResetMotion();
        _cards?.GiveAll();
        _flightCards?.GiveAll();
        _fx?.GiveAll();
    }

    public override void _ExitTree() => Reset();
}
