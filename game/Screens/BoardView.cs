using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using StonerBone.Core;
using StonerBone.Core.Sim;
using StonerBone.Game.Art;

namespace StonerBone.Game.Screens;

/// <summary>
/// The permanents in play, grouped by card with a count badge, in a scrolling grid. Grouping
/// keeps a 100+ permanent board to one tile per distinct card.
/// </summary>
public partial class BoardView : PanelContainer
{
    private const float TileScale = 0.42f;
    private static readonly Vector2 TileSize = CardView.CardSize * TileScale;

    private HFlowContainer _flow = null!;
    private Label _empty = null!, _summary = null!;
    private PackedScene _cardScene = null!;

    public override void _Ready()
    {
        _cardScene = GD.Load<PackedScene>("res://Art/CardView.tscn");
        var style = new StyleBoxFlat { BgColor = new Color("10121a"), BorderColor = new Color("2c3142") };
        style.SetBorderWidthAll(2);
        style.SetCornerRadiusAll(16);
        style.SetContentMarginAll(14);
        AddThemeStyleboxOverride("panel", style);

        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 8);
        AddChild(col);

        _summary = new Label();
        _summary.AddThemeFontSizeOverride("font_size", 26);
        _summary.AddThemeColorOverride("font_color", new Color("a9afc2"));
        col.AddChild(_summary);

        var scroll = new ScrollContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        col.AddChild(scroll);

        _flow = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _flow.AddThemeConstantOverride("h_separation", 12);
        _flow.AddThemeConstantOverride("v_separation", 12);
        scroll.AddChild(_flow);

        _empty = new Label
        {
            Text = "Drag a card up here, or double-click it, to play it.",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _empty.AddThemeFontSizeOverride("font_size", 34);
        _empty.AddThemeColorOverride("font_color", new Color("5d6478"));
        _empty.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(_empty);
    }

    public void Refresh(RunState s)
    {
        _empty.Visible = s.Board.Count == 0;

        var groups = s.Board
            .GroupBy(p => p.Def.Id)
            .Select(g => (Def: g.First().Def, Count: g.Count(), Bonus: g.Aggregate(Num.Zero, (a, p) => a + p.Bonus)))
            .OrderBy(g => g.Def.Type).ThenBy(g => g.Def.Name)
            .ToList();
        _summary.Text = s.Board.Count == 0 ? "Board" : $"Board: {s.Board.Count:N0} permanents, {groups.Count} kinds";

        // Tiles are kept per card id and only their badge redone: building a CardView per tile on
        // every play was a visible stall at the start of each cascade.
        var keep = new HashSet<string>(groups.Select(g => g.Def.Id));
        foreach (var (id, tile) in _tiles.ToList())
        {
            if (keep.Contains(id) && IsInstanceValid(tile)) continue;
            if (IsInstanceValid(tile)) tile.QueueFree();
            _tiles.Remove(id);
        }
        for (var i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            if (!_tiles.TryGetValue(g.Def.Id, out var tile))
            {
                tile = MakeTile(g.Def);
                _tiles[g.Def.Id] = tile;
                _flow.AddChild(tile);
            }
            _flow.MoveChild(tile, i);
            SetBadge(tile, g.Count, g.Bonus);
        }
    }

    private readonly Dictionary<string, Control> _tiles = new();

    /// <summary>The tile showing this card id, or null when it is not on the board (a Spark, say).</summary>
    public Control? TileFor(string cardId) =>
        _tiles.TryGetValue(cardId, out var t) && IsInstanceValid(t) ? t : null;

    private Control MakeTile(StonerBone.Core.Cards.CardDef def)
    {
        var tile = new Control { CustomMinimumSize = TileSize, ClipContents = true, TooltipText = $"{def.Name}\n{def.RulesText}" };
        var view = _cardScene.Instantiate<CardView>();
        view.Scale = Vector2.One * TileScale;
        tile.AddChild(view);
        HandCard.IgnoreMouse(view);
        view.Bind(def);
        return tile;
    }

    private static void SetBadge(Control tile, int count, Num bonus)
    {
        var old = tile.GetNodeOrNull<Label>("Badge");
        var text = count > 1 ? $"x{count}" : "";
        if (bonus != Num.Zero) text += (text.Length > 0 ? " " : "") + "+" + StonerBone.Game.Playback.CascadePlayback.Display(bonus);
        if (old != null)
        {
            if (old.Text == text) return;
            tile.RemoveChild(old);
            old.QueueFree();
        }
        if (text.Length > 0)
        {
            var badge = new Label
            {
                Name = "Badge",
                Text = text,
                HorizontalAlignment = HorizontalAlignment.Center,
                MouseFilter = MouseFilterEnum.Ignore,
            };
            // Shrink to fit rather than clip: a swell bonus can be a long Num string.
            badge.AddThemeFontSizeOverride("font_size", Math.Clamp((int)((TileSize.X - 16) / (text.Length * 0.56f)), 12, 30));
            badge.AddThemeColorOverride("font_color", new Color("0b0c10"));
            var bg = new StyleBoxFlat { BgColor = new Color("f5d76e") };
            bg.SetCornerRadiusAll(10);
            bg.SetContentMarginAll(4);
            badge.AddThemeStyleboxOverride("normal", bg);
            badge.Position = new Vector2(6, TileSize.Y * 0.32f);
            badge.Size = new Vector2(TileSize.X - 12, 42);
            tile.AddChild(badge);
        }
    }
}
