using System;
using System.Collections.Generic;
using Godot;
using StonerBone.Core;
using StonerBone.Core.Cards;
using StonerBone.Core.Playback;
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
    public const int CardPoolSize = 24;

    private Hud _hud = null!;
    private BoardView _board = null!;
    private HandView _hand = null!;
    private Func<string, CardDef?> _defOf = _ => null;
    private CardCopyPool _cards = null!;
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
    public StackView Stack => _stack;
    public EffectPool Effects => _fx;
    public StatFx Stats => _statFx;

    /// <summary>Resolve cues received, and how many of them carried damage; the autotest keys shots off these.</summary>
    public long ResolvesSeen { get; private set; }
    public long DamageResolvesSeen { get; private set; }

    /// <summary>Pooled nodes currently out, for the autotest.</summary>
    public int PooledInUse => (_cards?.InUse ?? 0) + (_fx?.InUse ?? 0);

    public PlaybackSpeed Speed
    {
        get => _speed;
        set => _speed = value;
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

    public override void _Process(double delta) => _statFx?.Update(delta);
    private void OnDraw(DrawCue c) { }
    private void OnPlay(PlayCue c) { }
    private void OnToken(TokenCue c) { }
    private void OnLeave(LeaveCue c) { }
    private void OnStat(StatCue c) { }
    private void OnEnd(EndCue c)
    {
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
        _cards?.GiveAll();
        _fx?.GiveAll();
    }

    public override void _ExitTree() => Reset();
}
