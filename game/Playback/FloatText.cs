using System.Collections.Generic;
using Godot;

namespace StonerBone.Game.Playback;

/// <summary>
/// A "+N" that rises from a card and fades. Instances come from a small fixed pool, so a long
/// cascade at Fast reuses labels instead of allocating thousands of nodes.
/// </summary>
public partial class FloatText : Label
{
    public const float Life = 0.95f;
    private const float Rise = 90f;

    private const int BaseFont = 48;

    private float _age = Life, _size = 1f;
    private Vector2 _start;

    public bool Active => _age < Life;

    public FloatText()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        HorizontalAlignment = HorizontalAlignment.Center;
        AddThemeFontSizeOverride("font_size", BaseFont);
        AddThemeColorOverride("font_outline_color", new Color(0, 0, 0));
        AddThemeConstantOverride("outline_size", 8);
        Visible = false;
    }

    /// <summary>Centers the text on <paramref name="at"/> (parent-local) and starts it rising.</summary>
    public void Launch(string text, Color color, int fontSize, Vector2 at)
    {
        Text = text;
        AddThemeColorOverride(FontColor, color);
        // One font size for every float, sized by Scale: each new font size rasterizes a fresh glyph
        // set, and a size per magnitude made frames stall mid-cascade.
        _size = fontSize / (float)BaseFont;
        Size = new Vector2(420, BaseFont * 1.4f);
        PivotOffset = Size / 2;
        _start = at - Size / 2;
        Position = _start;
        _age = 0;
        Scale = Vector2.One * 1.35f * _size;
        Modulate = Colors.White;
        Visible = true;
        SetProcess(true);
    }

    private static readonly StringName FontColor = "font_color";

    // Idle labels skip _Process: a pool of 48 otherwise costs 48 script calls every frame.
    public override void _Ready() => SetProcess(Active);

    public void Stop()
    {
        _age = Life;
        Visible = false;
        SetProcess(false);
    }

    public override void _Process(double delta)
    {
        if (!Active) return;
        _age += (float)delta;
        if (_age >= Life) { Stop(); return; }
        var t = _age / Life;
        // Quick pop then a slow drift up, fading over the last half.
        Position = _start + new Vector2(0, -Rise * (1 - (1 - t) * (1 - t)));
        Scale = Vector2.One * Mathf.Lerp(1.35f, 1f, Mathf.Min(1f, t * 5f)) * _size;
        Modulate = new Color(1, 1, 1, t < 0.5f ? 1f : 1f - (t - 0.5f) * 2f);
    }
}

/// <summary>Fixed-size pool of FloatText under one parent. When all are busy the oldest is reused.</summary>
public sealed class FloatTextPool
{
    private readonly List<FloatText> _items = new();
    private int _next;

    public FloatTextPool(Node parent, int size)
    {
        for (var i = 0; i < size; i++)
        {
            var f = new FloatText();
            parent.AddChild(f);
            _items.Add(f);
        }
    }

    public void Spawn(string text, Color color, int fontSize, Vector2 at)
    {
        FloatText? pick = null;
        for (var k = 0; k < _items.Count; k++)
        {
            var f = _items[(_next + k) % _items.Count];
            if (!f.Active) { pick = f; break; }
        }
        pick ??= _items[_next % _items.Count];
        _next = (_items.IndexOf(pick) + 1) % _items.Count;
        pick.Launch(text, color, fontSize, at);
    }

    public void StopAll()
    {
        foreach (var f in _items) f.Stop();
    }
}
