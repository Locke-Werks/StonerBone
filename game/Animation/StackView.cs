using System;
using System.Collections.Generic;
using Godot;
using StonerBone.Core.Cards;
using StonerBone.Game.Art;

namespace StonerBone.Game.Animation;

/// <summary>
/// The trigger stack on the right edge. Up to MaxVisible pooled card copies fan out from the right,
/// each newer one offset down-left and drawn in front. Older triggers fold into a pile behind the
/// fan, drawn as plain back plates plus a count. Every node here is built once in the constructor or
/// borrowed from the layer's pools; nothing is created per trigger.
/// </summary>
public partial class StackView : Control
{
    public const int MaxVisible = 8;
    public const int MaxPlates = 6;

    private const float StackScale = 1.26f;
    private const float StepX = 0.1f, StepY = 0.06f;
    private const float PlateStep = 5f;
    private const int FanZ = 20, PileZ = 10, CountZ = 60;

    private readonly AnimationLayer _layer;
    private readonly List<CardView> _fan = new(MaxVisible + 1);
    private readonly Dictionary<CanvasItem, Tween> _motion = new(64);
    private readonly Panel[] _plates = new Panel[MaxPlates];
    private readonly StyleBoxFlat _plateStyle, _pileFrame;
    private readonly Panel _pileGlow;
    private readonly Label _count;

    private long _pending;
    private double _shown;
    private float _pileAlpha;
    private float _pileTarget;
    private float _pileShift;
    private double _countRate = 40;

    public StackView(AnimationLayer layer)
    {
        _layer = layer;
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsPreset(LayoutPreset.FullRect);
        ZIndex = PileZ;

        _plateStyle = new StyleBoxFlat
        {
            BgColor = new Color("1d1f29"),
            BorderColor = new Color("6f7790"),
        };
        _plateStyle.SetBorderWidthAll(3);
        _plateStyle.SetCornerRadiusAll(14);

        _pileFrame = new StyleBoxFlat
        {
            BgColor = new Color(0, 0, 0, 0),
            BorderColor = new Color(1f, 0.86f, 0.45f, 0.9f),
            ShadowColor = new Color(1f, 0.78f, 0.3f, 0.55f),
            ShadowSize = 22,
        };
        _pileFrame.SetBorderWidthAll(4);
        _pileFrame.SetCornerRadiusAll(16);

        _pileGlow = new Panel { MouseFilter = MouseFilterEnum.Ignore, Visible = false };
        _pileGlow.AddThemeStyleboxOverride("panel", _pileFrame);
        AddChild(_pileGlow);

        for (var i = MaxPlates - 1; i >= 0; i--)
        {
            var p = new Panel { MouseFilter = MouseFilterEnum.Ignore, Visible = false };
            p.AddThemeStyleboxOverride("panel", _plateStyle);
            AddChild(p);
            _plates[i] = p;
        }

        _count = new Label
        {
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            ZIndex = CountZ,
            ZAsRelative = false,
        };
        var badge = new StyleBoxFlat
        {
            BgColor = new Color(0.08f, 0.06f, 0.03f, 0.92f),
            BorderColor = new Color(1f, 0.86f, 0.45f),
            ContentMarginLeft = 14,
            ContentMarginRight = 14,
            ContentMarginTop = 2,
            ContentMarginBottom = 2,
        };
        badge.SetBorderWidthAll(3);
        badge.SetCornerRadiusAll(22);
        _count.AddThemeStyleboxOverride("normal", badge);
        _count.AddThemeFontSizeOverride("font_size", 34);
        _count.AddThemeColorOverride("font_color", new Color(1f, 0.93f, 0.7f));
        _count.AddThemeColorOverride("font_outline_color", new Color(0.1f, 0.05f, 0f));
        _count.AddThemeConstantOverride("outline_size", 10);
        AddChild(_count);
    }

    /// <summary>Cards currently fanned.</summary>
    // Shadows CanvasItem.Visible because the brief names it; the int type makes a bool use a compile error.
    public new int Visible => _fan.Count;

    /// <summary>Triggers folded into the pile, the number the pile's count is heading for.</summary>
    public long Pending => _pending;

    /// <summary>True once the cascade passed the detail limit and only the pile moves.</summary>
    public bool PileMode { get; set; }

    private double Speed => AnimTiming.Scale(_layer.Speed);

    // ------------------------------------------------------------------ geometry

    /// <summary>Card scale on the stack: 3x a board tile, shrunk until a full fan plus the pile fits.</summary>
    private float CardScale
    {
        get
        {
            var r = _layer.StackRect;
            var size = CardView.CardSize;
            var w = size.X * (1 + StepX * (MaxVisible - 1)) + PlateStep * MaxPlates + 24;
            var h = size.Y * (1 + StepY * (MaxVisible - 1)) + PlateStep * MaxPlates + 24;
            var fit = Mathf.Min(r.Size.X / w, r.Size.Y / h);
            return Mathf.Max(0.2f, Mathf.Min(StackScale, fit));
        }
    }

    private Vector2 CardPx => CardView.CardSize * CardScale;

    /// <summary>Centre of slot i. Slot 0 is the oldest, at the top right; each later slot steps down-left.</summary>
    private Vector2 SlotCenter(int i)
    {
        var r = _layer.StackRect;
        var c = CardPx;
        var first = new Vector2(r.End.X - 12 - PlateStep * MaxPlates - c.X / 2, r.Position.Y + 12 + PlateStep * MaxPlates + c.Y / 2);
        return first + new Vector2(-c.X * StepX, c.Y * StepY) * i;
    }

    /// <summary>The pile sits just behind slot 0.</summary>
    private Vector2 PileCenter => SlotCenter(0);

    private static Vector2 TopLeftFor(Vector2 center) => center - CardView.CardSize / 2;

    // ------------------------------------------------------------------ push and resolve

    /// <summary>One trigger: flare at the source, streak and a card copy arcing onto the fan.</summary>
    public void Push(CardDef? def, Vector2 from)
    {
        Flare(from, new Color(1f, 0.82f, 0.4f), 1.0f);
        if (PileMode || def == null)
        {
            Beam(from, PileCenter, new Color(1f, 0.82f, 0.4f), AnimTiming.Flight * Speed);
            SetOverflow(_pending + 1);
            return;
        }

        if (_fan.Count >= MaxVisible) MergeOldest();
        var v = _layer.Cards.Take(def);
        if (v == null)
        {
            // Every copy is in the air: the trigger still counts, it just lands as pile thickness.
            Beam(from, PileCenter, new Color(1f, 0.82f, 0.4f), AnimTiming.Flight * Speed);
            SetOverflow(_pending + 1);
            return;
        }

        var slot = _fan.Count;
        _fan.Add(v);
        v.ZIndex = FanZ + slot;
        v.ZAsRelative = false;
        var startScale = 0.42f;
        v.Scale = Vector2.One * startScale;
        v.Position = TopLeftFor(from);
        v.Modulate = new Color(1.6f, 1.5f, 1.2f, 0.0f);

        var to = SlotCenter(slot);
        var ctrl = (from + to) / 2 + new Vector2(0, -Mathf.Max(120f, from.DistanceTo(to) * 0.35f));
        var flight = AnimTiming.Flight * Speed;
        var land = AnimTiming.Land * Speed;
        var scale = CardScale;

        // The streak runs on its own tween so a card whose flight is cut short by a settle still
        // hands its streak back.
        Trail(from, ctrl, to, new Color(1f, 0.82f, 0.4f, 0.85f), flight, false);

        var tw = Track(v);
        tw.SetParallel();
        tw.TweenMethod(Callable.From<float>(t => v.Position = TopLeftFor(Bezier(from, ctrl, to, t))), 0f, 1f, flight)
            .SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
        tw.TweenProperty(v, "scale", Vector2.One * scale, flight).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        tw.TweenProperty(v, "modulate:a", 1f, flight * 0.4f);
        tw.Chain().TweenCallback(Callable.From(() => LandGlow(to, scale)));
        tw.TweenProperty(v, "modulate", Colors.White, land);
    }

    /// <summary>The newest card resolves: it flashes, a beam goes to the target, it fades and the fan settles.</summary>
    public void ResolveTop(Vector2 to, Color beam)
    {
        var dur = AnimTiming.Resolve * Speed;
        if (PileMode || _fan.Count == 0)
        {
            // A resolve with nothing stacked (its trigger cue was dropped) still shows its hit.
            if (_pending <= 0) { Burst(to, beam); return; }
            Flare(PileCenter, beam, 1.4f);
            Beam(PileCenter, to, beam, dur);
            SetOverflow(_pending - 1);
            return;
        }

        var v = _fan[^1];
        _fan.RemoveAt(_fan.Count - 1);
        var from = v.Position + CardView.CardSize / 2;
        Beam(from, to, beam, dur);
        var tw = Track(v);
        tw.TweenProperty(v, "modulate", new Color(2.2f, 2.0f, 1.6f, 1f), dur * 0.3f);
        tw.TweenProperty(v, "modulate", new Color(1.4f, 1.3f, 1.1f, 0f), dur * 0.7f);
        tw.TweenCallback(Callable.From(() => Release(v)));
        Settle(AnimTiming.Drain * Speed);
    }

    /// <summary>Sets the pile's count; the label spins toward it and the plates follow.</summary>
    public void SetOverflow(long count)
    {
        _pending = Math.Max(0, count);
        _countRate = Math.Max(30, Math.Abs(_pending - _shown) * 6);
        _pileTarget = _pending > 0 || PileMode ? 1f : 0f;
        SetProcess(true);
    }

    /// <summary>Drains everything off to the right, staggered across the given total time.</summary>
    public void Drain(double seconds)
    {
        var n = _fan.Count;
        var per = n > 0 ? seconds / n : seconds;
        // Stagger plus slide must fit inside the requested total.
        var slide = Math.Max(0.05, seconds - (n - 1) * per * 0.5);
        for (var i = n - 1; i >= 0; i--)
        {
            var v = _fan[i];
            var delay = (n - 1 - i) * per * 0.5;
            var tw = Track(v);
            tw.SetParallel();
            tw.TweenProperty(v, "position:x", SlotCenter(i).X - CardView.CardSize.X / 2 + CardPx.X * 1.4f, slide).SetDelay(delay)
                .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.In);
            tw.TweenProperty(v, "modulate", new Color(1, 1, 1, 0), slide).SetDelay(delay);
            tw.Chain().TweenCallback(Callable.From(() => Release(v)));
        }
        _fan.Clear();
        PileMode = false;
        _countRate = Math.Max(30, _shown / Math.Max(0.05, seconds));
        _pending = 0;
        _pileTarget = 0f;
        SetProcess(true);
    }

    /// <summary>
    /// The Skip collapse, about one second: every card and the pile slide into one stack at the pile,
    /// then the lot slides off to the right while the count spins to zero.
    /// </summary>
    public void Collapse(long total)
    {
        const double gather = 0.4, leave = 0.55;
        // Skip pressed before anything reached the stack: the whole cascade shows as one pile that
        // fades in and drains. The count is text, so it may start at its full value.
        if (_fan.Count == 0 && _pending == 0 && total > 0) _shown = total;
        var c = PileCenter;
        var off = new Vector2(CardPx.X * 1.5f, 0);
        for (var i = 0; i < _fan.Count; i++)
        {
            var v = _fan[i];
            var tw = Track(v);
            tw.SetParallel();
            tw.TweenProperty(v, "position", TopLeftFor(c + new Vector2(-i * 2f, i * 2f)), gather).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            tw.TweenProperty(v, "scale", Vector2.One * CardScale, gather);
            tw.TweenProperty(v, "modulate", Colors.White, gather);
            tw.Chain().TweenProperty(v, "position", TopLeftFor(c + off), leave).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.In);
            tw.TweenProperty(v, "modulate:a", 0f, leave);
            tw.Chain().TweenCallback(Callable.From(() => Release(v)));
        }
        _fan.Clear();
        PileMode = false;
        _countRate = Math.Max(30, Math.Max(_shown, _pending) / (gather + leave));
        _pending = 0;
        // The pile holds its place through the gather, then fades as the cards leave.
        _pileTarget = 1f;
        var pt = _layer.NewTween();
        pt.TweenInterval(gather);
        pt.TweenCallback(Callable.From(() => { _pileTarget = 0f; }));
        pt.Parallel().TweenMethod(Callable.From<float>(x => { _pileShift = x; ApplyPile(); }), 0f, off.X, leave)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.In);
        pt.TweenCallback(Callable.From(() => { _pileShift = 0f; }));
        SetProcess(true);
    }

    /// <summary>Forgets every card and hides the pile at once. The layer returns the copies itself.</summary>
    public void Clear()
    {
        foreach (var t in _motion.Values)
            if (t.IsValid()) t.Kill();
        _motion.Clear();
        _fan.Clear();
        _pending = 0;
        _shown = 0;
        _pileAlpha = 0;
        _pileTarget = 0;
        _pileShift = 0;
        PileMode = false;
        ApplyPile();
        SetProcess(false);
    }

    /// <summary>Folds every fanned card into the pile, for the switch to pile mode.</summary>
    public void FoldAll()
    {
        while (_fan.Count > 0) MergeOldest();
    }

    // ------------------------------------------------------------------ internals

    private void MergeOldest()
    {
        var v = _fan[0];
        _fan.RemoveAt(0);
        var tw = Track(v);
        var dur = AnimTiming.Drain * Speed;
        tw.SetParallel();
        tw.TweenProperty(v, "position", TopLeftFor(PileCenter), dur);
        tw.TweenProperty(v, "modulate:a", 0f, dur);
        tw.Chain().TweenCallback(Callable.From(() => Release(v)));
        SetOverflow(_pending + 1);
        Settle(dur);
    }

    /// <summary>Slides every fanned card to its slot and restacks the z order.</summary>
    private void Settle(double dur)
    {
        var scale = CardScale;
        for (var i = 0; i < _fan.Count; i++)
        {
            var v = _fan[i];
            v.ZIndex = FanZ + i;
            var tw = Track(v);
            tw.SetParallel();
            tw.TweenProperty(v, "position", TopLeftFor(SlotCenter(i)), dur).SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            tw.TweenProperty(v, "scale", Vector2.One * scale, dur);
            tw.TweenProperty(v, "modulate", Colors.White, dur);
        }
    }

    /// <summary>Starts a tween that owns this node's motion, killing whatever moved it before.</summary>
    private Tween Track(CanvasItem n)
    {
        if (_motion.TryGetValue(n, out var old) && old.IsValid()) old.Kill();
        var tw = _layer.NewTween();
        _motion[n] = tw;
        return tw;
    }

    private void Release(CardView v)
    {
        _motion.Remove(v);
        _layer.Cards.Give(v);
    }

    private void LandGlow(Vector2 at, float scale)
    {
        var g = _layer.Effects.TakeGlow();
        if (g == null) return;
        var size = CardView.CardSize * scale * 1.35f;
        g.Size = size;
        g.PivotOffset = size / 2;
        g.Position = at - size / 2;
        g.ZIndex = FanZ - 1;
        g.ZAsRelative = false;
        g.Modulate = new Color(1f, 0.85f, 0.4f, 0.9f);
        var tw = _layer.NewTween();
        tw.TweenProperty(g, "modulate:a", 0f, AnimTiming.Land * Speed * 2.5);
        tw.TweenCallback(Callable.From(() => _layer.Effects.Give(g)));
    }

    private void Flare(Vector2 at, Color tint, float size)
    {
        var g = _layer.Effects.TakeGlow();
        if (g == null) return;
        var s = new Vector2(150, 150) * size;
        g.Size = s;
        g.PivotOffset = s / 2;
        g.Position = at - s / 2;
        g.ZIndex = FanZ + MaxVisible + 3;
        g.ZAsRelative = false;
        g.Modulate = new Color(tint, 0.95f);
        g.Scale = Vector2.One * 0.5f;
        var d = AnimTiming.Land * Speed * 2;
        var tw = _layer.NewTween();
        tw.SetParallel();
        tw.TweenProperty(g, "scale", Vector2.One * 1.3f, d);
        tw.TweenProperty(g, "modulate:a", 0f, d);
        tw.Chain().TweenCallback(Callable.From(() => _layer.Effects.Give(g)));
    }

    private void Beam(Vector2 from, Vector2 to, Color tint, double dur)
    {
        var ctrl = (from + to) / 2 + new Vector2(0, -Mathf.Max(60f, from.DistanceTo(to) * 0.2f));
        Trail(from, ctrl, to, new Color(tint, 0.9f), dur, true);
    }

    /// <summary>A streak whose head runs along the arc with its tail a little behind.</summary>
    private void Trail(Vector2 from, Vector2 ctrl, Vector2 to, Color tint, double dur, bool burst)
    {
        var l = _layer.Effects.TakeStreak();
        if (l == null) { if (burst) Burst(to, tint); return; }
        l.ZIndex = FanZ + MaxVisible + 2;
        l.ZAsRelative = false;
        l.DefaultColor = tint;
        l.SetPointPosition(0, from);
        l.SetPointPosition(1, from);
        var tw = _layer.NewTween();
        tw.TweenMethod(Callable.From<float>(t =>
        {
            l.SetPointPosition(0, Bezier(from, ctrl, to, Mathf.Max(0f, t - 0.35f)));
            l.SetPointPosition(1, Bezier(from, ctrl, to, t));
        }), 0f, 1f, dur).SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.In);
        tw.TweenCallback(Callable.From(() =>
        {
            _layer.Effects.Give(l);
            if (burst) Burst(to, tint);
        }));
    }

    private void Burst(Vector2 at, Color tint)
    {
        var s = _layer.Effects.TakeSparks();
        if (s == null) return;
        s.Position = at;
        s.Tint = tint;
        s.ZIndex = FanZ + MaxVisible + 3;
        s.ZAsRelative = false;
        var tw = _layer.NewTween();
        tw.TweenProperty(s, "Progress", 0.999f, AnimTiming.Resolve * Speed);
        tw.TweenCallback(Callable.From(() => _layer.Effects.Give(s)));
    }

    private static Vector2 Bezier(Vector2 a, Vector2 c, Vector2 b, float t)
    {
        var u = 1 - t;
        return u * u * a + 2 * u * t * c + t * t * b;
    }

    public override void _Ready() => SetProcess(false);

    public override void _Process(double delta)
    {
        var target = (double)_pending;
        if (_shown < target) _shown = Math.Min(target, _shown + _countRate * delta);
        else if (_shown > target) _shown = Math.Max(target, _shown - _countRate * delta);
        var step = (float)delta * 5f;
        _pileAlpha = _pileAlpha < _pileTarget ? Mathf.Min(_pileTarget, _pileAlpha + step) : Mathf.Max(_pileTarget, _pileAlpha - step);
        ApplyPile();
        if (_shown == target && _pileAlpha == _pileTarget) SetProcess(false);
    }

    private long _lastText = -1;
    private Vector2 _badge;

    private void ApplyPile()
    {
        var shown = (long)Math.Round(_shown);
        var plates = shown <= 0 ? 0 : Math.Min(MaxPlates, 1 + (int)Math.Log2(shown));
        if (_pileAlpha > 0 && plates == 0) plates = 1;
        var c = CardPx;
        var center = PileCenter + new Vector2(_pileShift, 0);
        for (var i = 0; i < MaxPlates; i++)
        {
            var p = _plates[i];
            p.Visible = i < plates && _pileAlpha > 0;
            if (!p.Visible) continue;
            p.Size = c;
            p.Position = center - c / 2 + new Vector2(PlateStep * (i + 1), -PlateStep * (i + 1));
            p.Modulate = new Color(1, 1, 1, _pileAlpha);
        }
        _pileGlow.Visible = _pileAlpha > 0 && (PileMode || shown > 0);
        if (_pileGlow.Visible)
        {
            _pileGlow.Size = c;
            _pileGlow.Position = center - c / 2;
            _pileGlow.Modulate = new Color(1, 1, 1, _pileAlpha);
        }
        _count.Visible = _pileAlpha > 0 && shown > 0;
        if (_count.Visible)
        {
            var r = _layer.StackRect;
            if (shown != _lastText)
            {
                // Size only when the text changes; the count spins every frame but its digits do not.
                _count.Text = shown.ToString("N0");
                _lastText = shown;
                var font = 34;
                _count.AddThemeFontSizeOverride("font_size", font);
                _count.ResetSize();
                _badge = _count.GetCombinedMinimumSize();
                while (_badge.X > r.Size.X - 8 && font > 14)
                {
                    font -= 4;
                    _count.AddThemeFontSizeOverride("font_size", font);
                    _count.ResetSize();
                    _badge = _count.GetCombinedMinimumSize();
                }
                _count.Size = _badge;
            }
            // Hangs off the pile's top right corner, clamped inside StackRect so long counts stay whole.
            var x = center.X + c.X / 2 + PlateStep * plates - _badge.X * 0.75f;
            var y = center.Y - c.Y / 2 - PlateStep * plates - _badge.Y * 0.35f;
            x = Mathf.Clamp(x, r.Position.X + 4, r.End.X - 4 - _badge.X);
            y = Mathf.Max(y, r.Position.Y);
            _count.Position = new Vector2(x, y);
            _count.Modulate = new Color(1, 1, 1, _pileAlpha);
        }
    }
}
