using System.Collections.Generic;
using Godot;
using StonerBone.Core.Cards;
using StonerBone.Game.Art;
using StonerBone.Game.Screens;

namespace StonerBone.Game.Animation;

/// <summary>
/// A fixed set of CardView copies for flights. Every node is built in the constructor and parked
/// hidden; Take only rebinds and shows one, so a long cascade never allocates nodes.
/// </summary>
public sealed class CardCopyPool
{
    private readonly CardView[] _all;
    private readonly CardDef?[] _bound;
    private readonly Dictionary<CardView, int> _index;
    private readonly bool[] _out;

    public CardCopyPool(Node parent, PackedScene scene, int size)
    {
        _all = new CardView[size];
        _bound = new CardDef?[size];
        _out = new bool[size];
        _index = new Dictionary<CardView, int>(size);
        for (var i = 0; i < size; i++)
        {
            var v = scene.Instantiate<CardView>();
            v.Visible = false;
            v.PivotOffset = CardView.CardSize / 2;
            parent.AddChild(v);
            HandCard.IgnoreMouse(v);
            _all[i] = v;
            _index[v] = i;
        }
    }

    public int Size => _all.Length;
    public int InUse { get; private set; }

    /// <summary>Takes refused because every copy was out; for the autotest's pool check.</summary>
    public long Misses { get; private set; }

    /// <summary>A visible, reset copy bound to this card, or null when all are in flight.</summary>
    public CardView? Take(CardDef def)
    {
        // A free copy already showing this card skips the rebind (labels, theme and shader params).
        var i = -1;
        for (var k = 0; k < _all.Length; k++)
        {
            if (_out[k]) continue;
            if (ReferenceEquals(_bound[k], def)) { i = k; break; }
            if (i < 0) i = k;
        }
        if (i < 0) { Misses++; return null; }
        _out[i] = true;
        InUse++;
        var v = _all[i];
        if (!ReferenceEquals(_bound[i], def))
        {
            v.Bind(def);
            _bound[i] = def;
        }
        Park(v);
        v.Visible = true;
        return v;
    }

    /// <summary>Returns a copy. Giving one back twice, or a node from elsewhere, does nothing.</summary>
    public void Give(CardView v)
    {
        if (!_index.TryGetValue(v, out var i) || !_out[i]) return;
        _out[i] = false;
        InUse--;
        Park(v);
        v.Visible = false;
    }

    /// <summary>Returns every copy still out.</summary>
    public void GiveAll()
    {
        for (var i = 0; i < _all.Length; i++)
            if (_out[i]) Give(_all[i]);
    }

    private static void Park(CardView v)
    {
        v.Position = Vector2.Zero;
        v.Scale = Vector2.One;
        v.Rotation = 0;
        v.Modulate = Colors.White;
        v.SelfModulate = Colors.White;
        v.ZIndex = 0;
    }
}
