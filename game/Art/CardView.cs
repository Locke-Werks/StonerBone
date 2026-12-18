using Godot;
using StonerBone.Core.Cards;

namespace StonerBone.Game.Art;

/// <summary>A card face: name, cost, procedural art, type line, rules text. 320x448 base size.</summary>
public partial class CardView : Control
{
    public static readonly Vector2 CardSize = new(320, 448);

    private static Shader? _shader;

    private Label _name = null!, _cost = null!, _type = null!, _rules = null!;
    private ColorRect _art = null!;
    private StyleBoxFlat _frame = null!;
    private CardDef? _pending;

    public CardView()
    {
        CustomMinimumSize = CardSize;
        Size = CardSize;
    }

    public override void _Ready()
    {
        var panel = new Panel { MouseFilter = MouseFilterEnum.Ignore };
        panel.SetAnchorsPreset(LayoutPreset.FullRect);
        _frame = new StyleBoxFlat
        {
            BgColor = new Color("14151c"),
            BorderColor = new Color("8a91a3"),
        };
        _frame.SetBorderWidthAll(4);
        _frame.SetCornerRadiusAll(14);
        panel.AddThemeStyleboxOverride("panel", _frame);
        AddChild(panel);

        // Title bar
        _name = MakeLabel(24, true);
        _name.Position = new Vector2(14, 10);
        _name.Size = new Vector2(240, 36);
        _name.ClipText = true;
        AddChild(_name);

        _cost = MakeLabel(28, true);
        _cost.Position = new Vector2(262, 8);
        _cost.Size = new Vector2(48, 40);
        _cost.HorizontalAlignment = HorizontalAlignment.Center;
        AddChild(_cost);

        // Art window
        _art = new ColorRect { Position = new Vector2(14, 54), Size = new Vector2(292, 200), Color = Colors.Black };
        _shader ??= GD.Load<Shader>("res://Art/card_art.gdshader");
        _art.Material = new ShaderMaterial { Shader = _shader };
        AddChild(_art);

        // Type line
        _type = MakeLabel(20, true);
        _type.Position = new Vector2(14, 260);
        _type.Size = new Vector2(292, 28);
        AddChild(_type);

        // Rules text
        _rules = MakeLabel(22, false);
        _rules.Position = new Vector2(14, 292);
        _rules.Size = new Vector2(292, 144);
        _rules.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _rules.VerticalAlignment = VerticalAlignment.Top;
        _rules.ClipText = true;
        AddChild(_rules);

        if (_pending != null) Bind(_pending);
    }

    private static Label MakeLabel(int size, bool bold)
    {
        var l = new Label { MouseFilter = MouseFilterEnum.Ignore };
        l.AddThemeFontSizeOverride("font_size", size);
        l.AddThemeColorOverride("font_color", bold ? new Color("f4f5fa") : new Color("d8dbe6"));
        l.AddThemeColorOverride("font_outline_color", new Color("000000"));
        l.AddThemeConstantOverride("outline_size", bold ? 4 : 2);
        return l;
    }

    public void Bind(CardDef def)
    {
        _pending = def;
        if (_name == null) return; // applied in _Ready

        var p = CardArt.For(def);
        CardArt.Apply((ShaderMaterial)_art.Material, p);
        _frame.BorderColor = p.B;

        _name.Text = def.Name;
        _cost.Text = def.Type == CardType.Well ? "+" + def.WellCharge : def.Cost.ToString();
        _cost.AddThemeColorOverride(FontColor, def.Type == CardType.Well ? p.C : CostWhite);
        _type.Text = def.Limited ? $"{def.Type} - Limited" : def.Type.ToString();
        _type.AddThemeColorOverride(FontColor, p.C);
        _rules.Text = def.RulesText;
        _rules.AddThemeFontSizeOverride(FontSize, RulesSize(def.RulesText.Length));
    }

    // Cached so a rebind does not convert a string to a new StringName per override.
    private static readonly StringName FontColor = "font_color", FontSize = "font_size";
    private static readonly Color CostWhite = new("f4f5fa");

    /// <summary>
    /// Largest rules font (22 down to 14) whose estimated wrapped lines fit the 292x144 body, so long
    /// text shrinks instead of running past the frame. An estimate by length: no text shaping per bind.
    /// </summary>
    private static int RulesSize(int chars)
    {
        for (var s = 22; s > 14; s--)
        {
            var perLine = 292f / (s * 0.52f);
            var lines = 144f / (s * 1.4f);
            if (chars * 1.12f / perLine <= Mathf.Floor(lines)) return s;
        }
        return 14;
    }
}
