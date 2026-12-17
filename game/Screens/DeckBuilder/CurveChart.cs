using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using StonerBone.Core.Cards;

namespace StonerBone.Game.Screens.DeckBuilding;

/// <summary>Bar chart of the deck's charge curve: one bar per cost 0..7+, plus a Wells bar.</summary>
public partial class CurveChart : Control
{
    public const int MaxBucket = 7;

    private readonly int[] _buckets = new int[MaxBucket + 1];
    private int _wells;

    public CurveChart()
    {
        CustomMinimumSize = new Vector2(0, 210);
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public void SetDeck(IEnumerable<(CardDef Def, int Count)> cards)
    {
        Array.Clear(_buckets);
        _wells = 0;
        foreach (var (def, count) in cards)
        {
            if (def.Type == CardType.Well) _wells += count;
            else _buckets[Math.Min(def.Cost, MaxBucket)] += count;
        }
        QueueRedraw();
    }

    public override void _Draw()
    {
        var font = GetThemeDefaultFont();
        const int fs = 22;
        var labelH = 30f;
        var topH = 28f;
        var cols = MaxBucket + 2; // costs + Wells
        var gap = 10f;
        var colW = (Size.X - gap * (cols - 1)) / cols;
        var barMax = Size.Y - labelH - topH;
        var peak = Math.Max(1, Math.Max(_wells, _buckets.Max()));

        for (var i = 0; i < cols; i++)
        {
            var isWell = i == cols - 1;
            var n = isWell ? _wells : _buckets[i];
            var x = i * (colW + gap);
            var h = barMax * n / peak;
            var color = isWell ? new Color("5fb3d9") : new Color("d9a65f");
            DrawRect(new Rect2(x, topH + barMax - barMax, colW, barMax), new Color(1, 1, 1, 0.04f));
            if (n > 0) DrawRect(new Rect2(x, topH + barMax - h, colW, h), color);

            var label = isWell ? "W" : i == MaxBucket ? $"{MaxBucket}+" : i.ToString();
            DrawString(font, new Vector2(x, Size.Y - 6), label, HorizontalAlignment.Center, colW, fs, new Color("d8dbe6"));
            if (n > 0)
                DrawString(font, new Vector2(x, topH + barMax - h - 6), n.ToString(), HorizontalAlignment.Center, colW, fs, new Color("f4f5fa"));
        }
    }
}
