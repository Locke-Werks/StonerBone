using System;
using System.Collections.Generic;
using Godot;
using StonerBone.Core.Cards;

namespace StonerBone.Game.Art;

/// <summary>
/// Derives procedural art parameters from a card. Everything is a pure function of
/// (Id, type, effects), so the same card always renders the same way.
/// </summary>
public static class CardArt
{
    public readonly record struct Params(
        int Kind, float Seed, int Folds, float Speed, float Density,
        Color A, Color B, Color C);

    public static uint Fnv1a(string s)
    {
        uint h = 2166136261;
        foreach (var b in System.Text.Encoding.UTF8.GetBytes(s))
        {
            h ^= b;
            h *= 16777619;
        }
        return h;
    }

    // Dominant-effect palettes: (dark background, bright mid, accent glow).
    public static (Color a, Color b, Color c) Palette(EffectKind? dominant) => dominant switch
    {
        EffectKind.GainLife or EffectKind.GrowSelf =>
            (new Color("06201f"), new Color("2fd6a8"), new Color("aaffe6")),
        EffectKind.DealDamage or EffectKind.PayLife =>
            (new Color("2a0a06"), new Color("ff5a24"), new Color("ffc080")),
        EffectKind.Draw or EffectKind.Dig =>
            (new Color("0c0a2e"), new Color("7a6bff"), new Color("b8c8ff")),
        EffectKind.ProduceCharge =>
            (new Color("2a1c04"), new Color("ffc324"), new Color("fff0a8")),
        EffectKind.CopyTrigger or EffectKind.DoubleNext or EffectKind.CreateToken =>
            (new Color("2a0628"), new Color("e03cd2"), new Color("ffb0f4")),
        _ => (new Color("181a20"), new Color("8a91a3"), new Color("e0e4f0")),
    };

    public static EffectKind? DominantEffect(CardDef def)
    {
        var counts = new Dictionary<EffectKind, int>();
        var order = new List<EffectKind>();
        void Add(EffectDef e)
        {
            if (!counts.TryAdd(e.Kind, 1)) counts[e.Kind]++;
            else order.Add(e.Kind);
        }
        foreach (var e in def.OnPlay) Add(e);
        foreach (var t in def.Triggers)
            foreach (var e in t.Effects) Add(e);

        if (def.Type == CardType.Well && counts.Count == 0) return EffectKind.ProduceCharge;
        EffectKind? best = null;
        var bestN = 0;
        foreach (var k in order)
            if (counts[k] > bestN) { best = k; bestN = counts[k]; }
        return best;
    }

    public static Params For(CardDef def)
    {
        var h = Fnv1a(def.Id);
        var (a, b, c) = Palette(DominantEffect(def));

        // Small hue shift per id so same-palette cards still differ.
        float shift = ((h >> 8) & 0xFF) / 255f * 0.10f - 0.05f;
        a = Shift(a, shift);
        b = Shift(b, shift);
        c = Shift(c, shift);

        var kind = def.Type switch { CardType.Well => 0, CardType.Engine => 1, _ => 2 };
        var triggers = Math.Max(def.Triggers.Count, 1);
        var folds = kind == 1 ? 3 + triggers * 2 : 2 + (int)(h % 5);
        var seed = (h & 0xFFFF) / 65535f;
        var density = 5f + ((h >> 16) & 0xFF) / 255f * 7f;
        var speed = kind == 0 ? 0.5f : 1.0f;
        return new Params(kind, seed, folds, speed, density, a, b, c);
    }

    private static Color Shift(Color c, float dh)
    {
        var hue = c.H + dh;
        hue -= Mathf.Floor(hue);
        return Color.FromHsv(hue, c.S, c.V);
    }

    // A string argument converts to a new StringName on every call; pooled copies rebind often.
    private static readonly StringName KindP = "kind", SeedP = "seed", FoldsP = "folds", SpeedP = "speed",
        DensityP = "density", ColorAP = "color_a", ColorBP = "color_b", ColorCP = "color_c";

    public static void Apply(ShaderMaterial m, Params p)
    {
        m.SetShaderParameter(KindP, p.Kind);
        m.SetShaderParameter(SeedP, p.Seed);
        m.SetShaderParameter(FoldsP, p.Folds);
        m.SetShaderParameter(SpeedP, p.Speed);
        m.SetShaderParameter(DensityP, p.Density);
        m.SetShaderParameter(ColorAP, p.A);
        m.SetShaderParameter(ColorBP, p.B);
        m.SetShaderParameter(ColorCP, p.C);
    }
}
