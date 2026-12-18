using System;
using System.Collections.Generic;
using Godot;

namespace StonerBone.Game.Animation;

/// <summary>A soft additive blob. Size it with Size and place it with Position.</summary>
public partial class Glow : TextureRect
{
}

/// <summary>Ten short line segments flying outward. One tween on Progress (0 to 1) animates it.</summary>
public partial class SparkBurst : Node2D
{
    private const int Rays = 10;
    private float _progress;

    public float Radius { get; set; } = 70f;
    public Color Tint { get; set; } = new Color(1f, 0.85f, 0.5f);

    public float Progress
    {
        get => _progress;
        set { _progress = value; QueueRedraw(); }
    }

    public override void _Draw()
    {
        if (_progress <= 0f || _progress >= 1f) return;
        var fade = 1f - _progress;
        var c = new Color(Tint, fade);
        for (var i = 0; i < Rays; i++)
        {
            var a = i * Mathf.Tau / Rays + 0.3f;
            var dir = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
            var r0 = Radius * _progress;
            var r1 = r0 + Radius * 0.28f * fade;
            DrawLine(dir * r0, dir * r1, c, 4f);
        }
    }
}

/// <summary>
/// Fixed sets of glows, streaks and spark bursts. Everything is built up front; Take never calls
/// new on a Node.
/// </summary>
public sealed class EffectPool
{
    public const int GlowCount = 24, StreakCount = 16, SparkCount = 16;

    private readonly Slots<Glow> _glows;
    private readonly Slots<Line2D> _streaks;
    private readonly Slots<SparkBurst> _sparks;

    public EffectPool(Node parent)
    {
        var tex = MakeGlowTexture();
        var add = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add };
        _glows = new Slots<Glow>(parent, GlowCount, () => new Glow
        {
            Texture = tex,
            Material = add,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            Size = new Vector2(128, 128),
            PivotOffset = new Vector2(64, 64),
        }, ResetGlow);
        _streaks = new Slots<Line2D>(parent, StreakCount, () =>
        {
            var l = new Line2D { Width = 10f, Material = add, Antialiased = true };
            l.AddPoint(Vector2.Zero);
            l.AddPoint(Vector2.Zero);
            return l;
        }, ResetStreak);
        _sparks = new Slots<SparkBurst>(parent, SparkCount, () => new SparkBurst(), s =>
        {
            s.Progress = 0f;
            s.Radius = 70f;
            s.Tint = new Color(1f, 0.85f, 0.5f);
            ResetCommon(s);
        });
    }

    public int InUse => _glows.InUse + _streaks.InUse + _sparks.InUse;
    public int GlowsInUse => _glows.InUse;
    public int StreaksInUse => _streaks.InUse;
    public int SparksInUse => _sparks.InUse;

    public Glow? TakeGlow() => _glows.Take();
    public Line2D? TakeStreak() => _streaks.Take();
    public SparkBurst? TakeSparks() => _sparks.Take();
    public void Give(Glow g) => _glows.Give(g);
    public void Give(Line2D l) => _streaks.Give(l);
    public void Give(SparkBurst s) => _sparks.Give(s);

    public void GiveAll()
    {
        _glows.GiveAll();
        _streaks.GiveAll();
        _sparks.GiveAll();
    }

    private static void ResetCommon(Node2D n)
    {
        n.Visible = false;
        n.Modulate = Colors.White;
        n.Scale = Vector2.One;
        n.Rotation = 0;
        n.Position = Vector2.Zero;
        n.ZIndex = 0;
    }

    private static void ResetGlow(Glow g)
    {
        g.Visible = false;
        g.Modulate = Colors.White;
        g.Scale = Vector2.One;
        g.Rotation = 0;
        g.Position = Vector2.Zero;
        g.ZIndex = 0;
        g.Size = new Vector2(128, 128);
        g.PivotOffset = new Vector2(64, 64);
        g.SelfModulate = Colors.White;
    }

    private static void ResetStreak(Line2D l)
    {
        ResetCommon(l);
        l.SetPointPosition(0, Vector2.Zero);
        l.SetPointPosition(1, Vector2.Zero);
        l.DefaultColor = Colors.White;
        l.Width = 10f;
    }

    private static Texture2D MakeGlowTexture()
    {
        var grad = new Gradient();
        grad.SetColor(0, new Color(1, 1, 1, 1));
        grad.SetColor(1, new Color(1, 1, 1, 0));
        return new GradientTexture2D
        {
            Gradient = grad,
            Fill = GradientTexture2D.FillEnum.Radial,
            FillFrom = new Vector2(0.5f, 0.5f),
            FillTo = new Vector2(1f, 0.5f),
            Width = 128,
            Height = 128,
        };
    }

    /// <summary>A fixed array of nodes with a free list. Double gives are ignored.</summary>
    private sealed class Slots<T> where T : CanvasItem
    {
        private readonly T[] _all;
        private readonly bool[] _out;
        private readonly Stack<int> _free;
        private readonly Dictionary<T, int> _index;
        private readonly Action<T> _reset;

        public Slots(Node parent, int size, Func<T> make, Action<T> reset)
        {
            _all = new T[size];
            _out = new bool[size];
            _free = new Stack<int>(size);
            _index = new Dictionary<T, int>(size);
            _reset = reset;
            for (var i = size - 1; i >= 0; i--)
            {
                var n = make();
                n.Visible = false;
                parent.AddChild(n);
                _all[i] = n;
                _index[n] = i;
                _free.Push(i);
            }
        }

        public int InUse { get; private set; }

        public T? Take()
        {
            if (_free.Count == 0) return null;
            var i = _free.Pop();
            _out[i] = true;
            InUse++;
            var n = _all[i];
            _reset(n);
            n.Visible = true;
            return n;
        }

        public void Give(T n)
        {
            if (!_index.TryGetValue(n, out var i) || !_out[i]) return;
            _out[i] = false;
            InUse--;
            _reset(n);
            _free.Push(i);
        }

        public void GiveAll()
        {
            for (var i = 0; i < _all.Length; i++)
                if (_out[i]) Give(_all[i]);
        }
    }
}
