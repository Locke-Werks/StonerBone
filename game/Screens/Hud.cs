using System;
using Godot;
using StonerBone.Core;
using StonerBone.Core.Sim;
using StonerBone.Game.Playback;

namespace StonerBone.Game.Screens;

/// <summary>Top bar: turn, charge, life, damage, chain, speed buttons, Auto toggle, End Turn, Menu.</summary>
public partial class Hud : PanelContainer
{
    public event Action? EndTurnPressed;
    public event Action<bool>? AutoToggled;
    public event Action<PlaybackSpeed>? SpeedChosen;
    public event Action? MenuPressed;

    private Label _turn = null!, _charge = null!, _life = null!, _damage = null!, _chain = null!;
    private Button _auto = null!, _endTurn = null!, _menu = null!;
    private readonly Button[] _speeds = new Button[3];

    public Button EndTurnButton => _endTurn;
    public Button AutoButton => _auto;
    public Button MenuButton => _menu;

    public override void _Ready()
    {
        var style = new StyleBoxFlat { BgColor = new Color("1a1c26") };
        style.SetContentMarginAll(12);
        style.BorderColor = new Color("3a3f52");
        style.BorderWidthBottom = 3;
        AddThemeStyleboxOverride("panel", style);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 18);
        AddChild(row);

        _turn = Stat(row, new Color("f4f5fa"));
        _charge = Stat(row, new Color("7fd8ff"));
        _life = Stat(row, new Color("8ef0a0"));
        _damage = Stat(row, new Color("ff8f7a"));
        _chain = Stat(row, new Color("f5d76e"));

        row.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });

        var group = new ButtonGroup();
        string[] names = { "1x", "Fast", "Skip" };
        for (var i = 0; i < 3; i++)
        {
            var speed = (PlaybackSpeed)i;
            var b = BigButton(names[i], 100);
            b.ToggleMode = true;
            b.ButtonGroup = group;
            b.ButtonPressed = i == 0;
            b.Pressed += () => SpeedChosen?.Invoke(speed);
            row.AddChild(b);
            _speeds[i] = b;
        }

        _auto = BigButton("Auto", 120);
        _auto.ToggleMode = true;
        _auto.Toggled += on => AutoToggled?.Invoke(on);
        row.AddChild(_auto);

        _endTurn = BigButton("End Turn", 200);
        _endTurn.AddThemeColorOverride("font_color", new Color("0b0c10"));
        var endStyle = new StyleBoxFlat { BgColor = new Color("f5d76e") };
        endStyle.SetCornerRadiusAll(10);
        _endTurn.AddThemeStyleboxOverride("normal", endStyle);
        var endHover = (StyleBoxFlat)endStyle.Duplicate();
        endHover.BgColor = new Color("ffe89a");
        _endTurn.AddThemeStyleboxOverride("hover", endHover);
        _endTurn.AddThemeStyleboxOverride("pressed", endHover);
        _endTurn.Pressed += () => EndTurnPressed?.Invoke();
        row.AddChild(_endTurn);

        _menu = BigButton("Menu", 120);
        _menu.Pressed += () => MenuPressed?.Invoke();
        row.AddChild(_menu);
    }

    /// <summary>Sets the Auto toggle without raising AutoToggled.</summary>
    public void SetAuto(bool on) => _auto.SetPressedNoSignal(on);

    public void Refresh(RunState s, int chain)
    {
        _turn.Text = $"Turn {Math.Max(s.Turn, 1)}/{RunState.TotalTurns}";
        _charge.Text = $"Charge {s.Charge:N0} (+{s.MaxCharge:N0}/turn)";
        _life.Text = "Life " + Stat(s.Life, s.LifeInfiniteTurn);
        _damage.Text = "Damage " + Stat(s.Damage, s.DamageInfiniteTurn);
        _chain.Text = $"Chain {chain:N0}";

        // Two Infinite stats make the row long; step the font down rather than push the buttons off screen.
        var chars = _turn.Text.Length + _charge.Text.Length + _life.Text.Length + _damage.Text.Length + _chain.Text.Length;
        var size = chars <= 60 ? 34 : chars <= 72 ? 28 : 24;
        foreach (var l in new[] { _turn, _charge, _life, _damage, _chain }) l.AddThemeFontSizeOverride("font_size", size);
    }

    public Label LifeLabel => _life;
    public Label DamageLabel => _damage;
    public Label ChainLabel => _chain;

    /// <summary>Counter text during playback. Refresh at the end puts the final values back.</summary>
    public void SetLive(string life, string damage, long chain)
    {
        _life.Text = "Life " + life;
        _damage.Text = "Damage " + damage;
        _chain.Text = $"Chain {chain:N0}";
    }

    /// <summary>Selects a speed button without raising SpeedChosen.</summary>
    public void SetSpeed(PlaybackSpeed speed) => _speeds[(int)speed].SetPressedNoSignal(true);

    public Button SpeedButton(PlaybackSpeed speed) => _speeds[(int)speed];

    public static string Stat(Num value, int? infiniteTurn) =>
        infiniteTurn is int t ? $"\u221e on turn {t}" : CascadePlayback.Display(value);

    private static Label Stat(HBoxContainer row, Color color)
    {
        var l = new Label { VerticalAlignment = VerticalAlignment.Center };
        l.AddThemeFontSizeOverride("font_size", 34);
        l.AddThemeColorOverride("font_color", color);
        row.AddChild(l);
        return l;
    }

    public static Button BigButton(string text, int width)
    {
        var b = new Button { Text = text, CustomMinimumSize = new Vector2(width, 76), FocusMode = FocusModeEnum.None };
        b.AddThemeFontSizeOverride("font_size", 30);
        return b;
    }
}
