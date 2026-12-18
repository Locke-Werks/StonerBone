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
            _tiles.Remove(id);
            _pending.Remove(id);
            if (!IsInstanceValid(tile)) continue;
            BeginLeave(tile);
            TileLeft?.Invoke(id);
        }
        Control? prev = null;
        for (var i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            if (!_tiles.TryGetValue(g.Def.Id, out var tile))
            {
                tile = MakeTile(g.Def);
                _tiles[g.Def.Id] = tile;
                _flow.AddChild(tile);
                BeginEnter(tile, g.Def.Id);
            }
            // Leaving tiles keep their slot while they shrink, so live tiles are placed after the
            // previous live tile, past any leaving ones, instead of at a fixed index.
            var pos = prev == null ? 0 : prev.GetIndex() + 1;
            while (pos < _flow.GetChildCount() && _flow.GetChild(pos) is Control c && _leaving.Contains(c)) pos++;
            if (tile.GetIndex() != pos) _flow.MoveChild(tile, Math.Min(pos, _flow.GetChildCount() - 1));
            prev = tile;
            SetBadge(tile, g.Count, g.Bonus);
        }
    }

    private readonly Dictionary<string, Control> _tiles = new();

    // ------------------------------------------------------------------ motion

    public const float TileScaleValue = TileScale;
    public static Vector2 TileExtent => TileSize;

    /// <summary>Seconds a tile takes to open or close its slot in the flow.</summary>
    public const float SlotTime = 0.25f;
    public const float FadeTime = 0.14f;

    /// <summary>Playback speed scale (1 at 1x, about 0.25 at Fast). Each motion keeps the scale it started with.</summary>
    public float TimeScale { get; set; } = 1f;

    /// <summary>How long a reveal fade takes at the current speed; the layer matches its copy's fade-out to it.</summary>
    public float FadeDuration => FadeTime * TimeScale;

    /// <summary>Raised per card id whose tile leaves the board during Refresh.</summary>
    public event Action<string>? TileLeft;

    /// <summary>Set by playback around its Refresh: new tiles then wait hidden for a Reveal.</summary>
    public bool HidePending { get; set; }

    private readonly HashSet<string> _pending = new();
    public IReadOnlyCollection<string> PendingReveal => _pending;

    private readonly HashSet<Control> _leaving = new();
    private readonly Dictionary<Control, TileFx> _fx = new();
    private readonly List<Control> _done = new();

    /// <summary>Per-tile motion state, advanced in _Process. Times run from 0 up to their duration.</summary>
    private sealed class TileFx
    {
        public CardView View = null!;
        // Progress 0 to 1, or -1 when idle, each with the duration it was started with.
        public float Slot = -1, Fade = -1, Grow = -1;
        public float SlotDur, FadeDur, GrowDur, LeaveAlpha = 1;
        public bool Leave, Hidden;
        public Vector2 Pivot;
    }

    /// <summary>Tiles waiting for a reveal: count of those still fully transparent, for the autotest.</summary>
    public int HiddenTiles
    {
        get
        {
            var n = 0;
            foreach (var t in _tiles.Values)
                if (IsInstanceValid(t) && t.Modulate.A < 0.01f) n++;
            return n;
        }
    }

    /// <summary>True when the tile is on the board, revealed and not animating.</summary>
    public bool IsSettled(string cardId) =>
        !_pending.Contains(cardId) && _tiles.TryGetValue(cardId, out var t) && !_fx.ContainsKey(t);

    private TileFx FxFor(Control tile)
    {
        if (!_fx.TryGetValue(tile, out var fx))
        {
            fx = new TileFx { View = tile.GetChild<CardView>(0) };
            _fx[tile] = fx;
        }
        SetProcess(true);
        return fx;
    }

    private void BeginEnter(Control tile, string id)
    {
        var fx = FxFor(tile);
        fx.Slot = 0;
        fx.SlotDur = SlotTime * TimeScale;
        tile.CustomMinimumSize = new Vector2(0, TileSize.Y);
        tile.Modulate = new Color(1, 1, 1, 0);
        if (HidePending)
        {
            fx.Hidden = true;
            _pending.Add(id);
        }
        else StartFade(fx);
    }

    private void BeginLeave(Control tile)
    {
        var fx = FxFor(tile);
        fx.Leave = true;
        fx.Hidden = false;
        fx.Fade = fx.Grow = -1;
        // Starting from where an unfinished entry left it: width is 1 - Ease(p) = w, so p = 1 - cbrt(w).
        // The alpha it had is kept too, so a tile caught mid fade-in fades down from there.
        var w = Mathf.Clamp(tile.CustomMinimumSize.X / TileSize.X, 0, 1);
        fx.Slot = 1 - Mathf.Pow(w, 1f / 3f);
        fx.SlotDur = SlotTime * TimeScale;
        fx.LeaveAlpha = tile.Modulate.A;
        fx.Pivot = TileSize / 2;
        _leaving.Add(tile);
        tile.TooltipText = "";
    }

    /// <summary>
    /// Shows a tile waiting for its reveal. With grow it scales up from a fifth of its size about
    /// the given global point (clamped into the tile), otherwise it fades in.
    /// </summary>
    public void Reveal(string cardId, bool grow, Vector2? pivotGlobal = null)
    {
        if (!_pending.Remove(cardId) || !_tiles.TryGetValue(cardId, out var tile) || !IsInstanceValid(tile)) return;
        var fx = FxFor(tile);
        fx.Hidden = false;
        StartFade(fx);
        if (!grow) return;
        fx.Grow = 0;
        fx.GrowDur = SlotTime * TimeScale;
        var local = pivotGlobal.HasValue ? pivotGlobal.Value - tile.GetGlobalRect().Position : TileSize / 2;
        local = new Vector2(Mathf.Clamp(local.X, 0, TileSize.X), Mathf.Clamp(local.Y, 0, TileSize.Y));
        fx.Pivot = local;
        SetViewScale(fx, 0.2f);
    }

    /// <summary>Fades in every tile still waiting. Playback end and reset both call this.</summary>
    public void RevealAll()
    {
        HidePending = false;
        if (_pending.Count == 0) return;
        foreach (var id in _pending)
        {
            if (!_tiles.TryGetValue(id, out var tile) || !IsInstanceValid(tile)) continue;
            var fx = FxFor(tile);
            fx.Hidden = false;
            if (fx.Fade < 0) StartFade(fx);
        }
        _pending.Clear();
    }

    public override void _Process(double delta)
    {
        if (_fx.Count == 0) { SetProcess(false); return; }
        var dt = (float)delta;
        foreach (var (tile, fx) in _fx)
        {
            if (!IsInstanceValid(tile)) { _done.Add(tile); continue; }
            var busy = fx.Hidden;
            if (fx.Slot >= 0)
            {
                fx.Slot = Step(fx.Slot, dt, fx.SlotDur);
                var k = Ease(fx.Slot);
                var w = fx.Leave ? 1 - k : k;
                tile.CustomMinimumSize = new Vector2(TileSize.X * w, TileSize.Y);
                if (fx.Leave)
                {
                    tile.Modulate = new Color(1, 1, 1, fx.LeaveAlpha * (1 - k));
                    SetViewScale(fx, 1 - 0.5f * k);
                }
                if (fx.Slot < 1) busy = true;
                else fx.Slot = -1;
            }
            if (fx.Fade >= 0)
            {
                fx.Fade = Step(fx.Fade, dt, fx.FadeDur);
                tile.Modulate = new Color(1, 1, 1, fx.Fade);
                if (fx.Fade < 1) busy = true;
                else fx.Fade = -1;
            }
            if (fx.Grow >= 0)
            {
                fx.Grow = Step(fx.Grow, dt, fx.GrowDur);
                var k = Ease(fx.Grow);
                SetViewScale(fx, 0.2f + 0.8f * k);
                if (fx.Grow < 1) busy = true;
                else fx.Grow = -1;
            }
            if (!busy) _done.Add(tile);
        }
        foreach (var tile in _done)
        {
            _fx.Remove(tile);
            if (_leaving.Remove(tile) && IsInstanceValid(tile)) tile.QueueFree();
        }
        _done.Clear();
    }

    /// <summary>Scales the tile's card by f of its resting size, keeping the pivot point fixed.</summary>
    private static void SetViewScale(TileFx fx, float f)
    {
        fx.View.Scale = Vector2.One * TileScale * f;
        fx.View.Position = fx.Pivot * (1 - f);
    }

    private void StartFade(TileFx fx)
    {
        fx.Fade = 0;
        fx.FadeDur = FadeDuration;
    }

    private static float Step(float p, float dt, float dur) => dur <= 0 ? 1 : Math.Min(1, p + dt / dur);

    private static float Ease(float t) => 1 - (1 - t) * (1 - t) * (1 - t);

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
