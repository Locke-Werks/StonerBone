using Godot;
using StonerBone.Game.Art;

namespace StonerBone.Game.Screens;

/// <summary>
/// One board group: up to <see cref="Max"/> real card copies, each stepped down-right of the one
/// under it, with a thickened edge and a count once the group is larger than that. Copies are made
/// the first time the count needs them and only shown or hidden after that.
/// </summary>
public sealed class BoardPile
{
    public const int Max = 6;
    /// <summary>Offset of each copy from the one under it, in tile pixels, on both axes.</summary>
    public const float StepPx = 7f;
    public const float EdgePx = 3f;

    public readonly Control Tile;
    public readonly CardView[] Copies = new CardView[Max];
    /// <summary>Current alpha of each copy: 1 resting, rising while it enters, falling while it lifts off.</summary>
    public readonly float[] Alpha = new float[Max];
    public int Made;
    public PileEdge? Edge;
    public Label? Count, Bonus;
    public string BonusText = "";

    /// <summary>Permanents in the group, and how many of them still wait for a reveal.</summary>
    public int Total, Pending;
    public int Shown => Total - Pending;
    public int Visible => System.Math.Min(Shown, Max);

    // Motion. Progress values run 0 to 1, or -1 when idle.
    public bool Active, Hidden, Leave;
    public float Slot = -1, SlotDur, Fade = -1, FadeDur, LeaveAlpha = 1, W = 1;
    public float Ext, ExtFrom, ExtTo, ExtT = -1, ExtDur;
    public float EnterDur, LeaveDur, EdgeA;
    /// <summary>Per-copy grow progress (-1 idle) and the copy-local point each grows about.</summary>
    public readonly float[] GrowT = { -1, -1, -1, -1, -1, -1 };
    public readonly Vector2[] GrowPivot = new Vector2[Max];
    public float GrowDur;
    /// <summary>Centre the whole tile shrinks about when it leaves.</summary>
    public Vector2 Pivot;
    public int ShownCount = -1;

    public readonly StonerBone.Core.Cards.CardDef Def;

    public BoardPile(Control tile, StonerBone.Core.Cards.CardDef def)
    {
        Tile = tile;
        Def = def;
    }

    public static Vector2 CopyOffset(int i) => new(StepPx * i, StepPx * i);

    /// <summary>Extra size the pile needs past one card: the copy steps plus the overflow edge.</summary>
    public float TargetExt => StepPx * (System.Math.Max(1, Visible) - 1) + EdgePx * EdgeLayers(Shown);

    public static int EdgeLayers(int shown) => shown <= Max ? 0 : shown <= 12 ? 1 : shown <= 24 ? 2 : 3;

    private static readonly string[] Numbers = new string[1024];

    /// <summary>Count text, cached for the counts a pile normally reaches so a reveal does not allocate.</summary>
    public static string NumberText(int n)
    {
        if ((uint)n >= Numbers.Length) return ((StonerBone.Core.Num)n).ToDisplay();
        return Numbers[n] ??= ((StonerBone.Core.Num)n).ToDisplay();
    }
}

/// <summary>The thickened edge under a large pile: a few card outlines stepped past the top copy.</summary>
public partial class PileEdge : Control
{
    private static readonly Color Fill = new("161922");
    private static readonly Color Line = new("5d6478");
    public int Layers;
    public Vector2 Top;
    public Vector2 CardSize;

    public PileEdge() => MouseFilter = MouseFilterEnum.Ignore;

    public override void _Draw()
    {
        for (var j = Layers; j >= 1; j--)
        {
            var r = new Rect2(Top + new Vector2(BoardPile.EdgePx * j, BoardPile.EdgePx * j), CardSize);
            DrawRect(r, Fill);
            DrawRect(r, Line, false, 1.5f);
        }
    }
}
