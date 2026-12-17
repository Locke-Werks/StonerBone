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
        foreach (var c in _flow.GetChildren()) c.QueueFree();
        _empty.Visible = s.Board.Count == 0;

        var groups = s.Board
            .GroupBy(p => p.Def.Id)
            .Select(g => (Def: g.First().Def, Count: g.Count(), Bonus: g.Aggregate(Num.Zero, (a, p) => a + p.Bonus)))
            .OrderBy(g => g.Def.Type).ThenBy(g => g.Def.Name)
            .ToList();
        _summary.Text = s.Board.Count == 0 ? "Board" : $"Board: {s.Board.Count:N0} permanents, {groups.Count} kinds";

        foreach (var g in groups) _flow.AddChild(MakeTile(g.Def, g.Count, g.Bonus));
    }

    private Control MakeTile(StonerBone.Core.Cards.CardDef def, int count, Num bonus)
    {
        var tile = new Control { CustomMinimumSize = TileSize, ClipContents = true, TooltipText = $"{def.Name}\n{def.RulesText}" };
        var view = _cardScene.Instantiate<CardView>();
        view.Scale = Vector2.One * TileScale;
        tile.AddChild(view);
        HandCard.IgnoreMouse(view);
        view.Bind(def);

        if (count > 1 || bonus != Num.Zero)
        {
            var text = count > 1 ? $"x{count}" : "";
            if (bonus != Num.Zero) text += (text.Length > 0 ? " " : "") + "+" + bonus.ToDisplay();
            var badge = new Label
            {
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
        return tile;
    }
}
