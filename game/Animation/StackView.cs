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
    private Tween? _collapse;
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

        // Stays under the pile's face card (PileZ + 1): its shadow would tint the face if drawn over it.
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
        if (def != null) _nextFace = def;
        if (PileMode || def == null)
        {
            Beam(from, PileCenter, new Color(1f, 0.82f, 0.4f), AnimTiming.Flight * Speed, false);
            SetOverflow(_pending + 1);
            return;
        }

        if (_fan.Count >= MaxVisible) MergeOldest();
        // The last free copy is reserved for the pile face, so an exhausted pool never leaves the
        // pile showing a bare back where the firing card's art should be.
        var faceReserve = _face == null ? 1 : 0;
        var v = _layer.Cards.InUse < _layer.Cards.Size - faceReserve ? _layer.Cards.Take(def) : null;
        if (v == null)
        {
            // Every copy is in the air: the trigger still counts, it just lands as pile thickness.
            Beam(from, PileCenter, new Color(1f, 0.82f, 0.4f), AnimTiming.Flight * Speed, false);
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
        Trail(from, ctrl, to, new Color(1f, 0.82f, 0.4f, 0.85f), (float)flight, false);

        // Arcs in, swelling to stack size and fading in over the first 40%; a glow where it lands,
        // then the flash on it settles to white.
        ref var m = ref Track(v);
        m.A = new Seg
        {
            Dur = (float)flight, Pos = PosMode.Bezier, PosTo = TopLeftFor(to), Ctrl = TopLeftFor(ctrl), PosEase = EaseKind.SineInOut,
            Scale = true, ScaleTo = scale, ScaleEase = EaseKind.CubicOut,
            Mod = ModMode.Alpha, ModTo = Colors.White, ModFrac = 0.4f,
            End = EndAction.LandGlow,
        };
        m.GlowAt = to;
        m.GlowScale = scale;
        m.B = new Seg { Dur = (float)land, Mod = ModMode.Color, ModTo = Colors.White, ModFrac = 1f };
        m.HasB = true;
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
        ref var m = ref Track(v);
        m.A = new Seg { Dur = (float)(dur * 0.3), Mod = ModMode.Color, ModTo = new Color(2.2f, 2.0f, 1.6f, 1f), ModFrac = 1f };
        m.B = new Seg { Dur = (float)(dur * 0.7), Mod = ModMode.Color, ModTo = new Color(1.4f, 1.3f, 1.1f, 0f), ModFrac = 1f, End = EndAction.Release };
        m.HasB = true;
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
            ref var m = ref Track(v);
            m.A = new Seg
            {
                Delay = (float)delay, Dur = (float)slide,
                Pos = PosMode.X, PosTo = new Vector2(SlotCenter(i).X - CardView.CardSize.X / 2 + CardPx.X * 1.4f, 0), PosEase = EaseKind.CubicIn,
                Mod = ModMode.Color, ModTo = new Color(1, 1, 1, 0), ModFrac = 1f,
                End = EndAction.Release,
            };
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
            ref var m = ref Track(v);
            m.A = new Seg
            {
                Dur = (float)gather,
                Pos = PosMode.Line, PosTo = TopLeftFor(c + new Vector2(-i * 2f, i * 2f)), PosEase = EaseKind.CubicOut,
                Scale = true, ScaleTo = CardScale,
                Mod = ModMode.Color, ModTo = Colors.White, ModFrac = 1f,
            };
            m.B = new Seg
            {
                Dur = (float)leave,
                Pos = PosMode.Line, PosTo = TopLeftFor(c + off), PosEase = EaseKind.CubicIn,
                Mod = ModMode.Alpha, ModTo = new Color(1, 1, 1, 0), ModFrac = 1f,
                End = EndAction.Release,
            };
            m.HasB = true;
        }
        _fan.Clear();
        PileMode = false;
        _countRate = Math.Max(30, Math.Max(_shown, _pending) / (gather + leave));
        _pending = 0;
        // The pile holds its place through the gather, then fades as the cards leave.
        _pileTarget = 1f;
        // One tween per Skip press, so its closures are no concern; a second press restarts it.
        if (_collapse != null && _collapse.IsValid()) _collapse.Kill();
        var pt = _collapse = _layer.NewTween();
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
        if (_collapse != null && _collapse.IsValid()) _collapse.Kill();
        _collapse = null;
        Array.Clear(_moves);
        _moveCount = 0;
        Array.Clear(_landGlows);
        _landGlowCount = 0;
        _fan.Clear();
        _pending = 0;
        _shown = 0;
        _pileAlpha = 0;
        _pileTarget = 0;
        _pileShift = 0;
        PileMode = false;
        ClearEffects();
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
        var dur = AnimTiming.Drain * Speed;
        ref var m = ref Track(v);
        m.A = new Seg
        {
            Dur = (float)dur, Pos = PosMode.Line, PosTo = TopLeftFor(PileCenter),
            Mod = ModMode.Alpha, ModTo = new Color(1, 1, 1, 0), ModFrac = 1f,
            End = EndAction.Release,
        };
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
            ref var m = ref Track(v);
            m.A = new Seg
            {
                Dur = (float)dur,
                Pos = PosMode.Line, PosTo = TopLeftFor(SlotCenter(i)), PosEase = EaseKind.CubicOut,
                Scale = true, ScaleTo = scale,
                Mod = ModMode.Color, ModTo = Colors.White, ModFrac = 1f,
            };
        }
    }

    // ------------------------------------------------------------------ card motion
    //
    // Every fanned, leaving or collapsing copy moves by one record in a fixed array advanced in
    // _Process: one or two segments, each easing position, scale and modulate from wherever the
    // copy is when the segment starts. A trigger costs no tween, tweener, closure or property path.

    private enum PosMode : byte { None, Line, Bezier, X }
    private enum ModMode : byte { None, Color, Alpha }
    private enum EaseKind : byte { Linear, SineInOut, CubicOut, CubicIn }
    private enum EndAction : byte { None, LandGlow, Release }

    private struct Seg
    {
        public float Delay, Dur;
        public PosMode Pos;
        public Vector2 PosTo, Ctrl;
        public EaseKind PosEase, ScaleEase;
        public bool Scale;
        public float ScaleTo;
        public ModMode Mod;
        public Color ModTo;
        public float ModFrac;
        public EndAction End;
        // Captured from the copy when the segment starts.
        public bool Started;
        public Vector2 PosFrom;
        public float ScaleFrom;
        public Color ModFrom;
    }

    private struct Move
    {
        public CardView View;
        public Seg A, B;
        public bool HasB, OnB;
        public float T;
        public Vector2 GlowAt;
        public float GlowScale;
    }

    private readonly Move[] _moves = new Move[AnimationLayer.CardPoolSize];
    private int _moveCount;

    /// <summary>Copies with a motion running, for the autotest.</summary>
    public int Moving => _moveCount;

    /// <summary>
    /// True while anything on the stack still shows: a moving copy, the pile or its count. Collapse
    /// empties the fan and the count at once, so this is how the autotest sees it running.
    /// </summary>
    public bool Showing => _moveCount > 0 || _fan.Count > 0 || _pileAlpha > 0f || _shown > 0;

    /// <summary>The motion record that owns this copy, replacing whatever moved it before.</summary>
    private ref Move Track(CardView v)
    {
        var i = 0;
        while (i < _moveCount && _moves[i].View != v) i++;
        // Every copy comes from the stack's pool, so the array never needs more than the pool.
        if (i == _moveCount) _moveCount++;
        _moves[i] = new Move { View = v };
        SetProcess(true);
        return ref _moves[i];
    }

    private void Release(CardView v)
    {
        for (var i = 0; i < _moveCount; i++)
        {
            if (_moves[i].View != v) continue;
            _moves[i] = _moves[--_moveCount];
            _moves[_moveCount] = default;
            break;
        }
        _layer.Cards.Give(v);
    }

    private static float Eased(EaseKind e, float t) => e switch
    {
        EaseKind.SineInOut => Curves.SineInOut(t),
        EaseKind.CubicOut => 1f - (1f - t) * (1f - t) * (1f - t),
        EaseKind.CubicIn => t * t * t,
        _ => t,
    };

    private void UpdateMoves(float dt)
    {
        for (var i = 0; i < _moveCount; i++)
        {
            ref var m = ref _moves[i];
            var v = m.View;
            if (!IsInstanceValid(v))
            {
                _moves[i] = _moves[--_moveCount];
                _moves[_moveCount] = default;
                i--;
                continue;
            }
            m.T += dt;
            ref var s = ref m.OnB ? ref m.B : ref m.A;
            if (m.T < s.Delay) continue;
            if (!s.Started)
            {
                s.Started = true;
                s.PosFrom = v.Position;
                s.ScaleFrom = v.Scale.X;
                s.ModFrom = v.Modulate;
            }
            var u = s.Dur <= 0 ? 1f : Math.Min(1f, (m.T - s.Delay) / s.Dur);
            switch (s.Pos)
            {
                case PosMode.Line: v.Position = s.PosFrom.Lerp(s.PosTo, Eased(s.PosEase, u)); break;
                case PosMode.Bezier: v.Position = Curves.Bezier(s.PosFrom, s.Ctrl, s.PosTo, Eased(s.PosEase, u)); break;
                case PosMode.X: v.Position = new Vector2(Mathf.Lerp(s.PosFrom.X, s.PosTo.X, Eased(s.PosEase, u)), v.Position.Y); break;
            }
            if (s.Scale) v.Scale = Vector2.One * Mathf.Lerp(s.ScaleFrom, s.ScaleTo, Eased(s.ScaleEase, u));
            if (s.Mod != ModMode.None)
            {
                var k = s.ModFrac <= 0 ? 1f : Math.Min(1f, u / s.ModFrac);
                if (s.Mod == ModMode.Color) v.Modulate = s.ModFrom.Lerp(s.ModTo, k);
                else { var c = v.Modulate; c.A = Mathf.Lerp(s.ModFrom.A, s.ModTo.A, k); v.Modulate = c; }
            }
            if (u < 1f) continue;
            var end = s.End;
            if (end == EndAction.LandGlow) LandGlow(m.GlowAt, m.GlowScale);
            if (end == EndAction.Release) { Release(v); i--; continue; }
            if (m.HasB && !m.OnB) { m.OnB = true; m.T = 0; continue; }
            _moves[i] = _moves[--_moveCount];
            _moves[_moveCount] = default;
            i--;
        }
    }

    // Landing glows fade per frame from a fixed array, like the rest of the stack's effects.
    private struct LandGlowState
    {
        public Glow Glow;
        public float T, Dur;
    }

    private const float LandGlowAlpha = 0.9f;
    private static readonly Color LandGlowTint = new(1f, 0.85f, 0.4f, LandGlowAlpha);
    private readonly LandGlowState[] _landGlows = new LandGlowState[MaxVisible * 2];
    private int _landGlowCount;

    private void LandGlow(Vector2 at, float scale)
    {
        if (_landGlowCount == _landGlows.Length) return;
        var g = _layer.Effects.TakeGlow();
        if (g == null) return;
        var size = CardView.CardSize * scale * 1.35f;
        g.Size = size;
        g.PivotOffset = size / 2;
        g.Position = at - size / 2;
        g.ZIndex = FanZ - 1;
        g.ZAsRelative = false;
        g.Modulate = LandGlowTint;
        _landGlows[_landGlowCount++] = new LandGlowState { Glow = g, Dur = (float)(AnimTiming.Land * Speed * 2.5) };
        SetProcess(true);
    }

    private void UpdateLandGlows(float dt)
    {
        for (var i = 0; i < _landGlowCount; i++)
        {
            ref var g = ref _landGlows[i];
            g.T += dt;
            var k = Math.Min(1f, g.T / Math.Max(0.001f, g.Dur));
            var c = LandGlowTint;
            c.A = LandGlowAlpha * (1 - k);
            g.Glow.Modulate = c;
            if (k < 1f) continue;
            _layer.Effects.Give(g.Glow);
            _landGlows[i] = _landGlows[--_landGlowCount];
            _landGlows[_landGlowCount] = default;
            i--;
        }
    }

    // ------------------------------------------------------------------ per-frame effects
    //
    // Flares, trails, bursts and the pile face advance in _Process over fixed arrays, so a trigger
    // costs no tween, closure or resource: only pooled nodes move.

    private const int FlareSlots = 10;
    private const float FlareGain = 0.5f, FlareAlpha = 0.5f, FlareDecay = 2.4f, FlareBase = 150f;
    private const int TrailPoints = 16;
    private const float TrailWindow = 0.38f, TrailWidth = 16f;
    private const float FaceSwapGap = 0.12f, FaceFlip = 0.14f;
    // Floors in real seconds, so Fast still reads as a card being swapped rather than a flicker.
    private const float FaceMinHold = 0.1f, FaceMinFlip = 0.08f;

    private struct FlareSlot
    {
        public Glow? Glow;
        public Vector2 At;
        public float Size, Level;
        public Color Tint;
    }

    private struct TrailState
    {
        public Line2D Line;
        public Vector2 From, Ctrl, To;
        public Color Tint;
        public float T, Dur;
        public bool Burst, Arrived;
    }

    private struct BurstState
    {
        public SparkBurst Sparks;
        public float T, Dur;
    }

    private readonly FlareSlot[] _flares = new FlareSlot[FlareSlots];
    private readonly TrailState[] _trails = new TrailState[EffectPool.StreakCount];
    private readonly BurstState[] _bursts = new BurstState[EffectPool.SparkCount];
    private int _trailCount, _burstCount, _flareCount;
    private float _bend = 1f;

    // Shared by every streak: thin and clear at the tail, full width and opaque at the head.
    private readonly Curve _trailWidth = MakeTrailWidth();
    private readonly Gradient _trailFade = MakeTrailFade();

    private CardView? _face;
    private CardDef? _faceDef, _nextFace;
    private float _faceSince, _flip = -1f;

    /// <summary>True while a trail's head is between a third and three quarters of its path; for the autotest.</summary>
    public bool TrailMidFlight
    {
        get
        {
            for (var i = 0; i < _trailCount; i++)
            {
                var u = _trails[i].T / Math.Max(0.001f, _trails[i].Dur);
                if (u is >= 0.35f and <= 0.75f && _trails[i].Dur >= 0.2f) return true;
            }
            return false;
        }
    }

    /// <summary>True when the pile's front card shows a face at full opacity and is not mid flip; for the autotest.</summary>
    public bool FaceShowing => _face != null && _pileAlpha >= 1f && _flip < 0f;

    /// <summary>Brightest source flare level, never above 1; for the autotest.</summary>
    public float MaxFlareLevel
    {
        get
        {
            var m = 0f;
            for (var i = 0; i < FlareSlots; i++) m = Math.Max(m, _flares[i].Level);
            return m;
        }
    }

    private static Curve MakeTrailWidth()
    {
        var c = new Curve();
        c.AddPoint(new Vector2(0f, 0.08f));
        c.AddPoint(new Vector2(0.7f, 0.7f));
        c.AddPoint(new Vector2(1f, 1f));
        return c;
    }

    private static Gradient MakeTrailFade()
    {
        var g = new Gradient();
        g.SetColor(0, new Color(1, 1, 1, 0));
        g.SetColor(1, new Color(1, 1, 1, 1));
        return g;
    }

    /// <summary>
    /// A source glow. Each slot belongs to one spot on screen; firing again raises its level toward
    /// 1 instead of stacking another additive blob, and the level decays every frame.
    /// </summary>
    private void Flare(Vector2 at, Color tint, float size)
    {
        var free = -1;
        var weakest = -1;
        for (var i = 0; i < FlareSlots; i++)
        {
            ref var s = ref _flares[i];
            if (s.Glow == null) { if (free < 0) free = i; continue; }
            if (s.At.DistanceSquaredTo(at) < 900f)
            {
                s.Level += (1f - s.Level) * FlareGain;
                s.Tint = tint;
                s.Size = Math.Max(s.Size, size);
                SetProcess(true);
                return;
            }
            if (weakest < 0 || s.Level < _flares[weakest].Level) weakest = i;
        }
        var slot = free >= 0 ? free : weakest;
        if (slot < 0) return;
        ref var f = ref _flares[slot];
        if (f.Glow == null)
        {
            f.Glow = _layer.Effects.TakeGlow();
            if (f.Glow == null) return;
            f.Glow.ZIndex = FanZ + MaxVisible + 3;
            f.Glow.ZAsRelative = false;
            _flareCount++;
        }
        f.At = at;
        f.Tint = tint;
        f.Size = size;
        f.Level = FlareGain;
        ApplyFlare(ref f);
        SetProcess(true);
    }

    private static void ApplyFlare(ref FlareSlot f)
    {
        var g = f.Glow!;
        var side = FlareBase * f.Size * (0.7f + 0.4f * f.Level);
        var s = new Vector2(side, side);
        g.Size = s;
        g.PivotOffset = s / 2;
        g.Position = f.At - s / 2;
        g.Modulate = new Color(f.Tint, FlareAlpha * f.Level);
    }

    private void UpdateFlares(float dt)
    {
        var decay = dt * FlareDecay / (float)Speed;
        for (var i = 0; i < FlareSlots; i++)
        {
            ref var f = ref _flares[i];
            if (f.Glow == null) continue;
            f.Level -= decay;
            if (f.Level > 0f) { ApplyFlare(ref f); continue; }
            _layer.Effects.Give(f.Glow);
            f = default;
            _flareCount--;
        }
    }

    private void Beam(Vector2 from, Vector2 to, Color tint, double dur, bool burst = true)
    {
        // Alternate the sideways bow so a run of beams between the same two points fans out.
        var d = to - from;
        var len = d.Length();
        var side = len > 1f ? new Vector2(-d.Y, d.X) / len : Vector2.Zero;
        _bend = -_bend;
        var ctrl = (from + to) / 2 + new Vector2(0, -Mathf.Max(90f, len * 0.3f)) + side * (len * 0.12f * _bend);
        Trail(from, ctrl, to, new Color(tint, 0.9f), (float)dur, burst);
    }

    /// <summary>A tapered streak whose head runs along the arc with its tail a fixed span of the path behind.</summary>
    private void Trail(Vector2 from, Vector2 ctrl, Vector2 to, Color tint, float dur, bool burst)
    {
        var l = _trailCount < _trails.Length ? _layer.Effects.TakeStreak() : null;
        if (l == null) { if (burst) Burst(to, tint); return; }
        // Pooled streaks start with two points; the first use grows them once to the full count.
        if (l.GetPointCount() != TrailPoints)
        {
            l.ClearPoints();
            for (var i = 0; i < TrailPoints; i++) l.AddPoint(from);
        }
        l.WidthCurve = _trailWidth;
        l.Gradient = _trailFade;
        l.Width = TrailWidth;
        l.JointMode = Line2D.LineJointMode.Round;
        l.ZIndex = FanZ + MaxVisible + 2;
        l.ZAsRelative = false;
        l.Modulate = tint;
        for (var i = 0; i < TrailPoints; i++) l.SetPointPosition(i, from);
        _trails[_trailCount++] = new TrailState { Line = l, From = from, Ctrl = ctrl, To = to, Tint = tint, Dur = Math.Max(0.02f, dur), Burst = burst };
        SetProcess(true);
    }

    private void UpdateTrails(float dt)
    {
        for (var i = 0; i < _trailCount; i++)
        {
            ref var s = ref _trails[i];
            s.T += dt;
            var u = s.T / s.Dur;
            var head = Curves.SineIn(Math.Min(1f, u));
            var tail = Curves.SineIn(Mathf.Clamp(u - TrailWindow, 0f, 1f));
            var last = TrailPoints - 1;
            for (var p = 0; p <= last; p++)
                s.Line.SetPointPosition(p, Curves.Bezier(s.From, s.Ctrl, s.To, tail + (head - tail) * p / last));
            if (u >= 1f && !s.Arrived)
            {
                s.Arrived = true;
                if (s.Burst) Burst(s.To, s.Tint);
            }
            if (u < 1f + TrailWindow) continue;
            _layer.Effects.Give(s.Line);
            _trails[i] = _trails[--_trailCount];
            _trails[_trailCount] = default;
            i--;
        }
    }

    private void Burst(Vector2 at, Color tint)
    {
        if (_burstCount == _bursts.Length) return;
        var s = _layer.Effects.TakeSparks();
        if (s == null) return;
        s.Position = at;
        s.Tint = tint;
        s.ZIndex = FanZ + MaxVisible + 3;
        s.ZAsRelative = false;
        _bursts[_burstCount++] = new BurstState { Sparks = s, Dur = (float)(AnimTiming.Resolve * Speed) };
        SetProcess(true);
    }

    private void UpdateBursts(float dt)
    {
        for (var i = 0; i < _burstCount; i++)
        {
            ref var b = ref _bursts[i];
            b.T += dt;
            var k = b.T / Math.Max(0.001f, b.Dur);
            if (k < 1f) { b.Sparks.Progress = k; continue; }
            _layer.Effects.Give(b.Sparks);
            _bursts[i] = _bursts[--_burstCount];
            _bursts[_burstCount] = default;
            i--;
        }
    }

    /// <summary>
    /// The pile's front card shows the face of the card that fired last. A swap is a quick flip,
    /// no more often than every FaceSwapGap at 1x, so a fast loop reads as a card, not a strobe.
    /// </summary>
    private void UpdateFace(float dt)
    {
        _faceSince += dt;
        if (_pileAlpha <= 0f)
        {
            ReleaseFace();
            if (_pileTarget <= 0f) _nextFace = null;
            return;
        }
        var speed = (float)Speed;
        if (_face == null)
        {
            if (_nextFace == null) return;
            _face = _layer.Cards.Take(_nextFace);
            if (_face == null) return;
            _faceDef = _nextFace;
            _face.ZIndex = PileZ + 1;
            _face.ZAsRelative = false;
            // Enters at the flip's edge-on midpoint and turns to face the viewer.
            _flip = 0.5f;
            _faceSince = 0f;
        }
        else if (_flip < 0f && !ReferenceEquals(_nextFace, _faceDef) && _nextFace != null && _faceSince >= Math.Max(FaceSwapGap * speed, FaceMinHold))
        {
            _flip = 0f;
        }

        if (_flip >= 0f)
        {
            var was = _flip;
            _flip += dt / Math.Max(FaceFlip * speed, FaceMinFlip);
            if (was < 0.5f && _flip >= 0.5f && _nextFace != null && !ReferenceEquals(_nextFace, _faceDef))
            {
                // Edge-on: give the copy back and take one bound to the new card in its place.
                _layer.Cards.Give(_face);
                _face = _layer.Cards.Take(_nextFace);
                if (_face == null) { _faceDef = null; _flip = -1f; return; }
                _faceDef = _nextFace;
                _face.ZIndex = PileZ + 1;
                _face.ZAsRelative = false;
                _faceSince = 0f;
            }
            // The hold before the next swap counts from the moment this face is fully turned.
            if (_flip >= 1f) { _flip = -1f; _faceSince = 0f; }
        }

        var sx = _flip >= 0f ? Math.Abs(1f - 2f * _flip) : 1f;
        var scale = CardScale;
        _face.Scale = new Vector2(scale * Math.Max(0.02f, sx), scale);
        _face.Position = TopLeftFor(PileCenter + new Vector2(_pileShift, 0));
        _face.Modulate = new Color(1, 1, 1, _pileAlpha);
    }

    private void ReleaseFace()
    {
        if (_face != null) _layer.Cards.Give(_face);
        _face = null;
        _faceDef = null;
        _flip = -1f;
    }

    private void ClearEffects()
    {
        // The layer hands every pooled node back after Clear; this only forgets them.
        Array.Clear(_flares);
        Array.Clear(_trails);
        Array.Clear(_bursts);
        _flareCount = _trailCount = _burstCount = 0;
        _face = null;
        _faceDef = null;
        _nextFace = null;
        _flip = -1f;
    }

    public override void _Ready() => SetProcess(false);

    public override void _Process(double delta)
    {
        var t0 = StonerBone.Game.Playback.FrameProbe.Now();
        Tick(delta);
        StonerBone.Game.Playback.FrameProbe.Stack += StonerBone.Game.Playback.FrameProbe.Since(t0);
    }

    private void Tick(double delta)
    {
        var target = (double)_pending;
        if (_shown < target) _shown = Math.Min(target, _shown + _countRate * delta);
        else if (_shown > target) _shown = Math.Max(target, _shown - _countRate * delta);
        var step = (float)delta * 5f;
        _pileAlpha = _pileAlpha < _pileTarget ? Mathf.Min(_pileTarget, _pileAlpha + step) : Mathf.Max(_pileTarget, _pileAlpha - step);
        ApplyPile();
        var dt = (float)delta;
        if (_flareCount > 0) UpdateFlares(dt);
        if (_trailCount > 0) UpdateTrails(dt);
        if (_burstCount > 0) UpdateBursts(dt);
        if (_moveCount > 0) UpdateMoves(dt);
        if (_landGlowCount > 0) UpdateLandGlows(dt);
        UpdateFace(dt);
        var busy = _flareCount > 0 || _trailCount > 0 || _burstCount > 0 || _moveCount > 0 || _landGlowCount > 0
            || _face != null || (_nextFace != null && _pileAlpha > 0f);
        if (_shown == target && _pileAlpha == _pileTarget && !busy) SetProcess(false);
    }

    private long _lastText = -1;
    private Vector2 _badge;
    private int _badgeFont = 34, _badgeLen;
    private static readonly StringName FontSize = "font_size";

    private void SetBadgeFont(int size)
    {
        if (size == _badgeFont) return;
        _badgeFont = size;
        _count.AddThemeFontSizeOverride(FontSize, size);
    }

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
                var text = ((StonerBone.Core.Num)shown).ToDisplay();
                _count.Text = text;
                _lastText = shown;
                // The font only shrinks as the count grows; it starts over at full size when the
                // text gets shorter (a new cascade), so a spinning count sets no override per frame.
                if (text.Length < _badgeLen) SetBadgeFont(34);
                _badgeLen = text.Length;
                _count.ResetSize();
                _badge = _count.GetCombinedMinimumSize();
                while (_badge.X > r.Size.X - 8 && _badgeFont > 14)
                {
                    SetBadgeFont(_badgeFont - 4);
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
