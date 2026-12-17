using Godot;
using System.Linq;
using StonerBone.Core.Cards;

namespace StonerBone.Game.Art;

/// <summary>
/// Debug scene: lays out every pool card in a wrapping grid. Pass `-- --shot=PATH` after the
/// scene to save the viewport to PNG after a few frames and quit.
/// </summary>
public partial class ArtGallery : Control
{
    private string? _shotPath;
    private int _frames;

    public override void _Ready()
    {
        var bg = new ColorRect { Color = new Color("0b0c10") };
        bg.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(bg);

        var scroll = new ScrollContainer();
        scroll.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(scroll);

        var flow = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        flow.AddThemeConstantOverride("h_separation", 16);
        flow.AddThemeConstantOverride("v_separation", 16);
        scroll.AddChild(flow);

        var scene = GD.Load<PackedScene>("res://Art/CardView.tscn");
        var pool = CardPool.LoadEmbedded();
        foreach (var def in pool.ById.Values.OrderBy(d => d.Type).ThenBy(d => d.Id))
        {
            var v = scene.Instantiate<CardView>();
            flow.AddChild(v);
            v.Bind(def);
        }

        foreach (var a in OS.GetCmdlineUserArgs())
            if (a.StartsWith("--shot=")) _shotPath = a.Substring(7);
    }

    public override void _Process(double delta)
    {
        if (_shotPath == null) return;
        if (++_frames < 30) return;
        var img = GetViewport().GetTexture().GetImage();
        img.SavePng(_shotPath);
        GetTree().Quit();
    }
}
