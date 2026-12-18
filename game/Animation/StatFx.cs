using Godot;

namespace StonerBone.Game.Animation;

/// <summary>
/// Reactions where a resolve lands: damage shakes its target and throws red sparks, life gain
/// pulses the label green under a glow. Everything runs from one fixed slot array driven by
/// Update, so a cue allocates nothing and no tween can outlive a Reset. Shake is applied as a
/// delta on top of whatever position the control has, because a container re-sorts a label
/// every time its text rolls.
/// </summary>
public sealed class StatFx
{
    private const int Slots = 24;
    private const int FxZ = 120;
    private static readonly Color SparkRed = new(1f, 0.22f, 0.16f);
    private static readonly Color GlowRed = new(1f, 0.25f, 0.18f);
    private static readonly Color GlowGreen = new(0.3f, 1f, 0.45f);
    private static readonly Color PulseGreen = new(0.55f, 1.7f, 0.7f, 1f);

    private struct Slot
    {
        public bool Active;
        public bool Heal;
        public Control? Ctl;
        public double Delay, Age, Dur;
        public float Amp;
        public Vector2 At;
        public Vector2 Offset;
        public Vector2 Written;
        public bool Wrote;
        public SparkBurst? Sparks;
        public Glow? Glow;
        public float GlowSize;
    }

    private readonly AnimationLayer _layer;
    private readonly Slot[] _slots = new Slot[Slots];
    private int _live;

    public StatFx(AnimationLayer layer) => _layer = layer;

    public int Active => _live;

    /// <summary>Shake the control and burst red sparks at the point. log10 is the size of the hit.</summary>
    public void Damage(Control target, Vector2 at, double log10, double delay = 0)
    {
        var s = Find(target, false);
        if (s < 0) return;
        ref var sl = ref _slots[s];
        var amp = (float)System.Math.Min(10.0, 3.0 + 1.2 * log10);
        if (!sl.Active) Begin(ref sl, target, false, at, delay);
        else { sl.Age = 0; sl.Delay = delay; sl.At = at; }
        sl.Amp = System.Math.Max(sl.Amp, amp);
        sl.Dur = Dur(0.4);
        if (sl.Sparks == null)
        {
            var sp = _layer.Effects.TakeSparks();
            if (sp != null)
            {
                sp.Tint = SparkRed;
                sp.Radius = 90f;
                sp.ZIndex = FxZ;
                sp.ZAsRelative = false;
                sp.Visible = false;
                sl.Sparks = sp;
            }
        }
        if (sl.Glow == null) sl.Glow = TakeGlow(ref sl, GlowRed);
    }

    /// <summary>Pulse the control green and flare a green glow behind it.</summary>
    public void Heal(Control target, Vector2 at, double delay = 0)
    {
        var s = Find(target, true);
        if (s < 0) return;
        ref var sl = ref _slots[s];
        if (!sl.Active) Begin(ref sl, target, true, at, delay);
        else { sl.Age = 0; sl.Delay = delay; sl.At = at; }
        sl.Dur = Dur(0.45);
        if (sl.Glow == null) sl.Glow = TakeGlow(ref sl, GlowGreen);
    }

    private double Dur(double seconds) => System.Math.Max(0.14, seconds * AnimTiming.Scale(_layer.Speed));

    private int Find(Control target, bool heal)
    {
        var free = -1;
        for (var i = 0; i < Slots; i++)
        {
            ref var sl = ref _slots[i];
            if (sl.Active) { if (sl.Ctl == target && sl.Heal == heal) return i; }
            else if (free < 0) free = i;
        }
        return free;
    }

    private void Begin(ref Slot sl, Control target, bool heal, Vector2 at, double delay)
    {
        sl.Active = true;
        sl.Heal = heal;
        sl.Ctl = target;
        sl.Delay = delay;
        sl.Age = 0;
        sl.Amp = 0;
        sl.At = at;
        sl.Offset = Vector2.Zero;
        sl.Wrote = false;
        sl.Sparks = null;
        sl.Glow = null;
        _live++;
    }

    private Glow? TakeGlow(ref Slot sl, Color tint)
    {
        var g = _layer.Effects.TakeGlow();
        if (g == null) return null;
        sl.GlowSize = 190f;
        g.Size = new Vector2(sl.GlowSize, sl.GlowSize);
        g.PivotOffset = g.Size / 2;
        g.SelfModulate = tint;
        g.Modulate = new Color(1, 1, 1, 0);
        g.ZIndex = FxZ - 1;
        g.ZAsRelative = false;
        g.Visible = false;
        return g;
    }

    public void Update(double delta)
    {
        if (_live == 0) return;
        for (var i = 0; i < Slots; i++)
        {
            if (!_slots[i].Active) continue;
            ref var sl = ref _slots[i];
            if (sl.Ctl == null || !GodotObject.IsInstanceValid(sl.Ctl)) { End(ref sl, false); continue; }
            // Per-slot step: a slot whose delay runs out this frame only ages by the remainder,
            // which must not shorten the step of the slots after it.
            var step = delta;
            if (sl.Delay > 0)
            {
                sl.Delay -= delta;
                if (sl.Delay > 0) continue;
                step = -sl.Delay;
                sl.Delay = 0;
            }
            sl.Age += step;
            var t = (float)(sl.Age / sl.Dur);
            if (t >= 1f) { End(ref sl, true); continue; }

            if (sl.Heal)
            {
                var k = (1f - t) * (1f - t);
                sl.Ctl.Modulate = Colors.White.Lerp(PulseGreen, k);
            }
            else
            {
                var amp = sl.Amp * (1f - t) * (1f - t);
                var a = GD.Randf() * Mathf.Tau;
                Shift(ref sl, new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * amp);
            }

            if (sl.Sparks != null)
            {
                sl.Sparks.Position = sl.At;
                sl.Sparks.Visible = true;
                sl.Sparks.Progress = Mathf.Min(0.999f, Mathf.Max(0.001f, t));
            }
            if (sl.Glow != null)
            {
                var size = sl.GlowSize * (0.6f + 0.8f * t);
                sl.Glow.Visible = true;
                sl.Glow.Scale = Vector2.One * (size / sl.GlowSize);
                sl.Glow.Position = sl.At - sl.Glow.Size / 2;
                // Ramps in over the first tenth of the pulse so the glow fades up instead of popping.
                var fadeIn = Mathf.Min(1f, t / 0.1f);
                sl.Glow.Modulate = new Color(1, 1, 1, 0.9f * fadeIn * (1f - t));
            }
        }
    }

    /// <summary>Moves the control to its own position plus the new offset, tolerating a container resort.</summary>
    private static void Shift(ref Slot sl, Vector2 offset)
    {
        var ctl = sl.Ctl!;
        var basePos = sl.Wrote && ctl.Position.IsEqualApprox(sl.Written) ? sl.Written - sl.Offset : ctl.Position;
        sl.Offset = offset;
        sl.Written = basePos + offset;
        sl.Wrote = true;
        ctl.Position = sl.Written;
    }

    private void End(ref Slot sl, bool valid)
    {
        if (valid && sl.Ctl != null)
        {
            if (sl.Wrote && sl.Ctl.Position.IsEqualApprox(sl.Written)) sl.Ctl.Position = sl.Written - sl.Offset;
            if (sl.Heal) sl.Ctl.Modulate = Colors.White;
        }
        if (sl.Sparks != null) _layer.Effects.Give(sl.Sparks);
        if (sl.Glow != null) _layer.Effects.Give(sl.Glow);
        sl = default;
        _live--;
    }

    /// <summary>Puts every control back exactly as it was and returns every effect node.</summary>
    public void Clear()
    {
        for (var i = 0; i < Slots; i++)
        {
            if (!_slots[i].Active) continue;
            var ok = _slots[i].Ctl != null && GodotObject.IsInstanceValid(_slots[i].Ctl);
            End(ref _slots[i], ok);
        }
    }
}
