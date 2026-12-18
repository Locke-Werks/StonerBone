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
    private Control _statsBox = null!;
    private HBoxContainer _stats = null!;
    private static readonly int[] FontSteps = { 34, 30, 26, 22, 18 };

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

        // The stats live in a clipping box that takes whatever width the buttons leave. Its own
        // minimum width is zero, so long stat text can never push the buttons (Menu last) off screen.
        _statsBox = new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipContents = true, CustomMinimumSize = new Vector2(0, 76) };
        _statsBox.Resized += ApplyFontStep;
        row.AddChild(_statsBox);
        _stats = new HBoxContainer();
        _stats.AddThemeConstantOverride("separation", 18);
        _stats.SetAnchorsPreset(LayoutPreset.LeftWide);
        _stats.AnchorBottom = 1;
        _statsBox.AddChild(_stats);

        _turn = Stat(_stats, new Color("f4f5fa"));
        _charge = Stat(_stats, new Color("7fd8ff"));
        _life = Stat(_stats, new Color("8ef0a0"));
        _damage = Stat(_stats, new Color("ff8f7a"));
        _chain = Stat(_stats, new Color("f5d76e"));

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
        _charge.Text = $"Charge {((StonerBone.Core.Num)s.Charge).ToDisplay()} (+{((StonerBone.Core.Num)s.MaxCharge).ToDisplay()}/turn)";
        _life.Text = "Life " + Stat(s.Life, s.LifeInfiniteTurn);
        _damage.Text = "Damage " + Stat(s.Damage, s.DamageInfiniteTurn);
        _chain.Text = $"Chain {((StonerBone.Core.Num)chain).ToDisplay()}";
        _liveChain = -1; // the labels no longer show what SetLive last wrote
        ApplyFontStep();
    }

    /// <summary>
    /// Picks the largest font step at which all stats fit the width left of the buttons, measured
    /// with the real font. Anything still too long at the smallest step is clipped by the box.
    /// </summary>
    private void ApplyFontStep()
    {
        if (_statsBox == null || _turn == null) return;
        // Runs every frame while the counters spin, so the label array, theme names and last size
        // are kept rather than rebuilt per call.
        _labels ??= new[] { _turn, _charge, _life, _damage, _chain };
        var labels = _labels;
        var avail = _statsBox.Size.X;
        var font = _turn.GetThemeFont(FontName);
        var size = FontSteps[^1];
        foreach (var step in FontSteps)
        {
            float w = 18 * (labels.Length - 1);
            foreach (var l in labels) w += font.GetStringSize(l.Text, HorizontalAlignment.Left, -1, step).X;
            if (avail <= 0 || w <= avail) { size = step; break; }
        }
        if (size == _fontSize) return;
        _fontSize = size;
        foreach (var l in labels) l.AddThemeFontSizeOverride(FontSizeName, size);
    }

    private static readonly StringName FontName = "font", FontSizeName = "font_size";
    private Label[]? _labels;
    private int _fontSize = -1;
    private string _liveLife = "", _liveDamage = "";
    private long _liveChain = -1;

    public Label LifeLabel => _life;
    public Label DamageLabel => _damage;
    public Label ChainLabel => _chain;

    /// <summary>Counter text during playback. Refresh at the end puts the final values back.</summary>
    public void SetLive(string life, string damage, long chain)
    {
        // Called every frame of a cascade; most frames change nothing, and the measure behind
        // ApplyFontStep is only needed when some text did.
        if (chain == _liveChain && life == _liveLife && damage == _liveDamage) return;
        _liveLife = life;
        _liveDamage = damage;
        _liveChain = chain;
        _life.Text = "Life " + life;
        _damage.Text = "Damage " + damage;
        _chain.Text = $"Chain {((StonerBone.Core.Num)chain).ToDisplay()}";
        ApplyFontStep();
    }

    /// <summary>Selects a speed button without raising SpeedChosen.</summary>
    public void SetSpeed(PlaybackSpeed speed) => _speeds[(int)speed].SetPressedNoSignal(true);

    public Button SpeedButton(PlaybackSpeed speed) => _speeds[(int)speed];

    public static string Stat(Num value, int? infiniteTurn) =>
        infiniteTurn is int t ? $"\u221e on turn {t}" : CascadePlayback.Display(value);

    private static Label Stat(Container row, Color color)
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
