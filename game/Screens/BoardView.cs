using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using StonerBone.Core;
using StonerBone.Core.Sim;
using StonerBone.Game.Art;

namespace StonerBone.Game.Screens;

/// <summary>
/// The permanents in play, grouped by card into piles of stepped copies, in a scrolling grid.
/// Grouping keeps a 100+ permanent board to one tile per distinct card, and a pile shows at most
/// <see cref="BoardPile.Max"/> copies with an edge and a count for the rest.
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
        _summary.Text = s.Board.Count == 0 ? "Board" : $"Board: {((StonerBone.Core.Num)s.Board.Count).ToDisplay()} permanents, {((StonerBone.Core.Num)groups.Count).ToDisplay()} kinds";

        // Piles are kept per card id and only their counts redone: building a CardView per tile on
        // every play was a visible stall at the start of each cascade.
        var keep = new HashSet<string>(groups.Select(g => g.Def.Id));
        foreach (var (id, pile) in _tiles.ToList())
        {
            if (keep.Contains(id) && IsInstanceValid(pile.Tile)) continue;
            _tiles.Remove(id);
            _pending.Remove(id);
            if (!IsInstanceValid(pile.Tile)) continue;
            BeginLeave(pile);
            TileLeft?.Invoke(id);
        }
        Control? prev = null;
        for (var i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            if (!_tiles.TryGetValue(g.Def.Id, out var pile))
            {
                pile = MakePile(g.Def);
                _tiles[g.Def.Id] = pile;
                _flow.AddChild(pile.Tile);
                BeginEnter(pile, g.Def, g.Count);
            }
            else SetCount(pile, g.Def, g.Count);
            // Leaving tiles keep their slot while they shrink, so live tiles are placed after the
            // previous live tile, past any leaving ones, instead of at a fixed index.
            var tile = pile.Tile;
            var pos = prev == null ? 0 : prev.GetIndex() + 1;
            while (pos < _flow.GetChildCount() && _flow.GetChild(pos) is Control c && _leaving.Contains(c)) pos++;
            if (tile.GetIndex() != pos) _flow.MoveChild(tile, Math.Min(pos, _flow.GetChildCount() - 1));
            prev = tile;
            SetBonus(pile, g.Bonus);
        }
    }

    private readonly Dictionary<string, BoardPile> _tiles = new();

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

    /// <summary>Set by playback around its Refresh: new tiles and new copies then wait hidden for a Reveal.</summary>
    public bool HidePending { get; set; }

    private readonly HashSet<string> _pending = new();
    public IReadOnlyCollection<string> PendingReveal => _pending;

    /// <summary>Card ids with copies still waiting for a reveal.</summary>
    public int PendingCount => _pending.Count;

    private readonly HashSet<Control> _leaving = new();
    private readonly List<BoardPile> _active = new();
    private readonly List<BoardPile> _toMake = new();

    /// <summary>Tiles waiting for a reveal: count of those still fully transparent, for the autotest.</summary>
    public int HiddenTiles
    {
        get
        {
            var n = 0;
            foreach (var p in _tiles.Values)
                if (IsInstanceValid(p.Tile) && p.Tile.Modulate.A < 0.01f) n++;
            return n;
        }
    }

    /// <summary>Largest settled copy count on the board and whether any pile shows more than its copies; for the autotest.</summary>
    public int MaxSettledPile
    {
        get
        {
            var n = 0;
            foreach (var p in _tiles.Values)
                if (!p.Active && p.Pending == 0) n = Math.Max(n, p.Total);
            return n;
        }
    }

    /// <summary>Card nodes held by every pile; bounded by <see cref="BoardPile.Max"/> per group.</summary>
    public int CopyNodes
    {
        get
        {
            var n = 0;
            foreach (var p in _tiles.Values) n += p.Made;
            return n;
        }
    }

    /// <summary>True when the tile is on the board, revealed and not animating.</summary>
    public bool IsSettled(string cardId) =>
        !_pending.Contains(cardId) && _tiles.TryGetValue(cardId, out var p) && !p.Active;

    private void Activate(BoardPile p)
    {
        if (!p.Active)
        {
            p.Active = true;
            _active.Add(p);
        }
        SetProcess(true);
    }

    private void BeginEnter(BoardPile p, StonerBone.Core.Cards.CardDef def, int count)
    {
        Activate(p);
        p.Slot = 0;
        p.SlotDur = SlotTime * TimeScale;
        p.W = 0;
        p.Tile.Modulate = new Color(1, 1, 1, 0);
        p.Total = count;
        if (HidePending)
        {
            p.Hidden = true;
            p.Pending = count;
            _pending.Add(def.Id);
        }
        else StartFade(p);
        // A pile entering whole shows its copies at once: the tile fade carries them in.
        SyncCopies(p, false);
        p.Ext = p.ExtTo = p.TargetExt;
        ApplySize(p);
    }

    private void SetCount(BoardPile p, StonerBone.Core.Cards.CardDef def, int count)
    {
        if (count == p.Total) return;
        if (count > p.Total)
        {
            if (HidePending)
            {
                p.Pending += count - p.Total;
                _pending.Add(def.Id);
            }
        }
        else
        {
            var drop = Math.Min(p.Pending, p.Total - count);
            p.Pending -= drop;
            if (p.Pending == 0) _pending.Remove(def.Id);
        }
        p.Total = count;
        SyncCopies(p, true);
    }

    /// <summary>
    /// Shows the copies the shown count calls for and lets the rest lift off. Entering copies fade
    /// in when animate is set; leaving ones always animate out in _Process.
    /// </summary>
    private void SyncCopies(BoardPile p, bool animate)
    {
        // Copies on show now are made at once. The rest of what the count can reach are made one per
        // frame in _Process, hidden, so neither the cascade's first frame nor a reveal builds them all.
        while (p.Made < p.Visible) MakeCopy(p);
        if (p.Made < Math.Min(p.Total, BoardPile.Max) && !_toMake.Contains(p))
        {
            _toMake.Add(p);
            SetProcess(true);
        }
        p.EnterDur = FadeDuration;
        var vis = p.Visible;
        for (var i = 0; i < vis; i++)
        {
            var c = p.Copies[i];
            if (!c.Visible || p.Alpha[i] < 1)
            {
                if (!c.Visible)
                {
                    c.Visible = true;
                    p.Alpha[i] = animate && !p.Hidden ? 0 : 1;
                }
                if (p.Alpha[i] < 1) Activate(p);
                SetCopy(p, i, p.Alpha[i], 1);
            }
        }
        for (var i = vis; i < p.Made; i++)
            if (p.Copies[i].Visible)
            {
                p.LeaveDur = SlotTime * TimeScale;
                if (p.Hidden) { p.Copies[i].Visible = false; p.Alpha[i] = 0; }
                else Activate(p);
            }
        var ext = p.TargetExt;
        if (Math.Abs(ext - p.ExtTo) > 0.01f)
        {
            p.ExtFrom = p.Ext;
            p.ExtTo = ext;
            p.ExtT = 0;
            p.ExtDur = SlotTime * TimeScale;
            Activate(p);
        }
        UpdateCount(p);
    }

    private void BeginLeave(BoardPile p)
    {
        Activate(p);
        p.Leave = true;
        p.Hidden = false;
        p.Fade = -1;
        System.Array.Fill(p.GrowT, -1f);
        // Starting from where an unfinished entry left it: width is 1 - Ease(p) = w, so p = 1 - cbrt(w).
        // The alpha it had is kept too, so a tile caught mid fade-in fades down from there.
        p.Slot = 1 - Mathf.Pow(Mathf.Clamp(p.W, 0, 1), 1f / 3f);
        p.SlotDur = SlotTime * TimeScale;
        p.LeaveAlpha = p.Tile.Modulate.A;
        p.Pivot = (TileSize + new Vector2(p.Ext, p.Ext)) / 2;
        _leaving.Add(p.Tile);
        p.Tile.TooltipText = "";
    }

    /// <summary>
    /// Shows the next copy waiting for its reveal, on top of the pile. With grow it scales up from a
    /// fifth of its size about the given global point (clamped into the copy), otherwise it fades in.
    /// </summary>
    public void Reveal(string cardId, bool grow, Vector2? pivotGlobal = null)
    {
        if (!_tiles.TryGetValue(cardId, out var p) || p.Pending == 0 || !IsInstanceValid(p.Tile)) return;
        p.Pending--;
        if (p.Pending == 0) _pending.Remove(cardId);
        var wasHidden = p.Hidden;
        if (wasHidden)
        {
            p.Hidden = false;
            StartFade(p);
        }
        SyncCopies(p, !wasHidden);
        if (!grow || p.Shown > BoardPile.Max) return;
        var i = p.Visible - 1;
        if (i < 0) return;
        Activate(p);
        // Each copy keeps its own grow, so a second token on the same pile never strands the first.
        p.GrowT[i] = 0;
        p.GrowDur = SlotTime * TimeScale;
        var origin = p.Tile.GetGlobalRect().Position + BoardPile.CopyOffset(i);
        var local = pivotGlobal.HasValue ? pivotGlobal.Value - origin : TileSize / 2;
        p.GrowPivot[i] = new Vector2(Mathf.Clamp(local.X, 0, TileSize.X), Mathf.Clamp(local.Y, 0, TileSize.Y));
        SetCopy(p, i, p.Alpha[i], 0.2f, p.GrowPivot[i]);
    }

    /// <summary>
    /// Copies resting at full alpha with no grow running are put back to scale 1 at their step, so
    /// nothing interrupted is left part way. Moving copies finish on their own.
    /// </summary>
    private void Normalize()
    {
        foreach (var p in _tiles.Values)
        {
            if (p.Leave || !IsInstanceValid(p.Tile)) continue;
            for (var i = 0; i < p.Visible && i < p.Made; i++)
                if (p.GrowT[i] < 0 && p.Alpha[i] >= 1 && p.Copies[i].Scale.X != TileScale) SetCopy(p, i, 1, 1);
        }
    }

    /// <summary>Ends every pile motion at once: copies at scale 1 and alpha 1, edges settled. For a reset.</summary>
    public void SettleAll()
    {
        RevealAll();
        foreach (var p in _tiles.Values)
        {
            if (p.Leave || !IsInstanceValid(p.Tile)) continue;
            var vis = p.Visible;
            for (var i = 0; i < p.Made; i++)
            {
                p.GrowT[i] = -1;
                p.Alpha[i] = i < vis ? 1 : 0;
                p.Copies[i].Visible = i < vis;
                SetCopy(p, i, p.Alpha[i], 1);
            }
            p.Fade = -1;
            p.Slot = -1;
            p.W = 1;
            p.Tile.Modulate = Colors.White;
            p.ExtT = -1;
            p.Ext = p.ExtTo;
            p.EdgeA = BoardPile.EdgeLayers(p.Shown) > 0 ? 1 : 0;
            if (p.Edge != null) { p.Edge.Visible = p.EdgeA > 0; p.Edge.Modulate = Colors.White; }
            if (p.Count != null) p.Count.Visible = p.EdgeA > 0;
            if (p.Count != null) p.Count.Modulate = Colors.White;
            ApplySize(p);
        }
    }

    /// <summary>Pile copies not at rest (scale or alpha off 1, or hidden while shown); for the autotest.</summary>
    public int UnsettledCopies
    {
        get
        {
            var n = 0;
            foreach (var p in _tiles.Values)
            {
                if (p.Leave || !IsInstanceValid(p.Tile)) continue;
                for (var i = 0; i < p.Visible && i < p.Made; i++)
                {
                    var c = p.Copies[i];
                    if (!c.Visible || Math.Abs(c.Scale.X - TileScale) > 0.001f || c.Modulate.A < 0.999f) n++;
                }
            }
            return n;
        }
    }

    /// <summary>Fades in every tile and copy still waiting. Playback end and reset both call this.</summary>
    public void RevealAll()
    {
        HidePending = false;
        Normalize();
        if (_pending.Count == 0) return;
        foreach (var id in _pending)
        {
            if (!_tiles.TryGetValue(id, out var p) || !IsInstanceValid(p.Tile)) continue;
            var wasHidden = p.Hidden;
            p.Pending = 0;
            if (wasHidden)
            {
                p.Hidden = false;
                if (p.Fade < 0) StartFade(p);
            }
            SyncCopies(p, !wasHidden);
        }
        _pending.Clear();
    }

    /// <summary>
    /// Global centre a card flying to this pile should aim at: the slot of the next copy while one
    /// waits, else the top copy. Null when the card has no tile.
    /// </summary>
    public Vector2? LandPoint(string cardId, bool landed)
    {
        if (!_tiles.TryGetValue(cardId, out var p) || !IsInstanceValid(p.Tile)) return null;
        var i = !landed && p.Pending > 0 ? Math.Min(p.Shown, BoardPile.Max - 1) : Math.Max(0, p.Visible - 1);
        return p.Tile.GetGlobalRect().Position + BoardPile.CopyOffset(i) + TileSize / 2;
    }

    public override void _Process(double delta)
    {
        var t0 = StonerBone.Game.Playback.FrameProbe.Now();
        Tick(delta);
        StonerBone.Game.Playback.FrameProbe.Board += StonerBone.Game.Playback.FrameProbe.Since(t0);
    }

    private void Tick(double delta)
    {
        if (_toMake.Count > 0)
        {
            var m = _toMake[^1];
            if (IsInstanceValid(m.Tile) && !m.Leave && m.Made < Math.Min(m.Total, BoardPile.Max)) MakeCopy(m);
            else _toMake.RemoveAt(_toMake.Count - 1);
        }
        if (_active.Count == 0)
        {
            if (_toMake.Count == 0) SetProcess(false);
            return;
        }
        var dt = (float)delta;
        for (var n = 0; n < _active.Count; n++)
        {
            var p = _active[n];
            var tile = p.Tile;
            if (!IsInstanceValid(tile) || !Advance(p, dt))
            {
                p.Active = false;
                _active[n] = _active[^1];
                _active.RemoveAt(_active.Count - 1);
                n--;
                if (_leaving.Remove(tile) && IsInstanceValid(tile)) tile.QueueFree();
            }
        }
    }

    /// <summary>Moves one pile a frame on; false once nothing on it is moving.</summary>
    private bool Advance(BoardPile p, float dt)
    {
        var tile = p.Tile;
        var busy = p.Hidden;
        var size = false;
        if (p.Slot >= 0)
        {
            p.Slot = Step(p.Slot, dt, p.SlotDur);
            var k = Ease(p.Slot);
            p.W = p.Leave ? 1 - k : k;
            size = true;
            if (p.Leave)
            {
                tile.Modulate = new Color(1, 1, 1, p.LeaveAlpha * (1 - k));
                // Containers reset a child's scale, so the copies shrink about the pile centre instead.
                var f = 1 - 0.5f * k;
                for (var i = 0; i < p.Made; i++)
                {
                    var c = p.Copies[i];
                    c.Scale = Vector2.One * TileScale * f;
                    c.Position = p.Pivot + (BoardPile.CopyOffset(i) - p.Pivot) * f;
                }
            }
            if (p.Slot < 1) busy = true;
            else p.Slot = -1;
        }
        if (p.Fade >= 0)
        {
            p.Fade = Step(p.Fade, dt, p.FadeDur);
            tile.Modulate = new Color(1, 1, 1, p.Fade);
            if (p.Fade < 1) busy = true;
            else p.Fade = -1;
        }
        if (p.ExtT >= 0)
        {
            p.ExtT = Step(p.ExtT, dt, p.ExtDur);
            p.Ext = Mathf.Lerp(p.ExtFrom, p.ExtTo, Ease(p.ExtT));
            size = true;
            if (p.ExtT < 1) busy = true;
            else p.ExtT = -1;
        }
        if (!p.Leave)
        {
            var vis = p.Visible;
            for (var i = 0; i < p.Made; i++)
            {
                var c = p.Copies[i];
                if (!c.Visible) continue;
                if (i < vis)
                {
                    if (p.Alpha[i] >= 1) continue;
                    p.Alpha[i] = Step(p.Alpha[i], dt, p.EnterDur);
                    if (p.GrowT[i] < 0) SetCopy(p, i, p.Alpha[i], 1);
                    else c.Modulate = new Color(1, 1, 1, p.Alpha[i]);
                    if (p.Alpha[i] < 1) busy = true;
                }
                else
                {
                    p.Alpha[i] = Math.Max(0, p.Alpha[i] - (p.LeaveDur <= 0 ? 1 : dt / p.LeaveDur));
                    if (p.Alpha[i] <= 0)
                    {
                        c.Visible = false;
                        continue;
                    }
                    // Lifts off the top: shrinks about its own centre, drifts up and fades.
                    var a = p.Alpha[i];
                    var f = 0.6f + 0.4f * a;
                    c.Scale = Vector2.One * TileScale * f;
                    c.Position = BoardPile.CopyOffset(i) + TileSize / 2 * (1 - f) + new Vector2(0, -6 * (1 - a));
                    c.Modulate = new Color(1, 1, 1, a);
                    busy = true;
                }
            }
            if (p.Edge != null)
            {
                var want = BoardPile.EdgeLayers(p.Shown) > 0 ? 1f : 0f;
                if (p.EdgeA != want)
                {
                    var r = p.EnterDur <= 0 ? 1 : dt / p.EnterDur;
                    p.EdgeA = want > p.EdgeA ? Math.Min(want, p.EdgeA + r) : Math.Max(want, p.EdgeA - r);
                    p.Edge.Modulate = new Color(1, 1, 1, p.EdgeA);
                    p.Edge.Visible = p.EdgeA > 0;
                    if (p.Count != null)
                    {
                        p.Count.Modulate = p.Edge.Modulate;
                        p.Count.Visible = p.Edge.Visible;
                    }
                    busy = true;
                }
            }
        }
        for (var i = 0; i < p.Made; i++)
        {
            if (p.GrowT[i] < 0) continue;
            if (i >= p.Visible) { p.GrowT[i] = -1; continue; }
            p.GrowT[i] = Step(p.GrowT[i], dt, p.GrowDur);
            SetCopy(p, i, p.Alpha[i], 0.2f + 0.8f * Ease(p.GrowT[i]), p.GrowPivot[i]);
            if (p.GrowT[i] < 1) busy = true;
            else p.GrowT[i] = -1;
        }
        if (size) ApplySize(p);
        return busy;
    }

    /// <summary>Places copy i at its step with alpha a, scaled by f of its resting size about pivot (copy local).</summary>
    private static void SetCopy(BoardPile p, int i, float a, float f, Vector2? pivot = null)
    {
        var c = p.Copies[i];
        c.Scale = Vector2.One * TileScale * f;
        c.Position = BoardPile.CopyOffset(i) + (pivot ?? TileSize / 2) * (1 - f);
        c.Modulate = new Color(1, 1, 1, a);
    }

    private static void ApplySize(BoardPile p)
    {
        var full = TileSize + new Vector2(p.Ext, p.Ext);
        p.Tile.CustomMinimumSize = new Vector2(full.X * p.W, full.Y);
        if (p.Count != null && p.Count.Visible) PlaceCount(p);
    }

    private void StartFade(BoardPile p)
    {
        p.Fade = 0;
        p.FadeDur = FadeDuration;
        Activate(p);
    }

    private static float Step(float p, float dt, float dur) => dur <= 0 ? 1 : Math.Min(1, p + dt / dur);

    private static float Ease(float t) => 1 - (1 - t) * (1 - t) * (1 - t);

    /// <summary>The tile showing this card id, or null when it is not on the board (a Spark, say).</summary>
    public Control? TileFor(string cardId) =>
        _tiles.TryGetValue(cardId, out var p) && IsInstanceValid(p.Tile) ? p.Tile : null;

    private BoardPile MakePile(StonerBone.Core.Cards.CardDef def)
    {
        var tile = new Control { CustomMinimumSize = TileSize, ClipContents = true, TooltipText = $"{def.Name}\n{def.RulesText}" };
        return new BoardPile(tile, def);
    }

    private void MakeCopy(BoardPile p)
    {
        var view = _cardScene.Instantiate<CardView>();
        view.Scale = Vector2.One * TileScale;
        view.Position = BoardPile.CopyOffset(p.Made);
        view.Visible = false;
        p.Tile.AddChild(view);
        // Copies sit over the edge and under the labels, bottom of the pile first.
        p.Tile.MoveChild(view, (p.Edge != null ? 1 : 0) + p.Made);
        HandCard.IgnoreMouse(view);
        view.Bind(p.Def);
        p.Copies[p.Made] = view;
        p.Alpha[p.Made] = 0;
        p.Made++;
    }

    /// <summary>The count badge and the thickened edge, for a pile showing more than its copies.</summary>
    private static void UpdateCount(BoardPile p)
    {
        PlaceBonus(p);
        var shown = p.Shown;
        var layers = BoardPile.EdgeLayers(shown);
        if (layers > 0 && p.Edge == null)
        {
            p.Edge = new PileEdge { CardSize = TileSize, Visible = false };
            p.Tile.AddChild(p.Edge);
            p.Tile.MoveChild(p.Edge, 0);
        }
        if (p.Edge != null && layers > 0 && p.Edge.Layers != layers)
        {
            p.Edge.Layers = layers;
            p.Edge.Top = BoardPile.CopyOffset(BoardPile.Max - 1);
            p.Edge.Size = TileSize + BoardPile.CopyOffset(BoardPile.Max) + new Vector2(BoardPile.EdgePx * 4, BoardPile.EdgePx * 4);
            p.Edge.QueueRedraw();
        }
        if (shown <= BoardPile.Max)
        {
            // The badge keeps its last count and fades out with the edge in Advance.
            p.ShownCount = -1;
            return;
        }
        if (p.Count == null)
        {
            p.Count = new Label { Name = "Count", MouseFilter = MouseFilterEnum.Ignore, HorizontalAlignment = HorizontalAlignment.Center };
            p.Count.AddThemeFontSizeOverride("font_size", 22);
            p.Count.AddThemeColorOverride("font_color", new Color("0b0c10"));
            var bg = new StyleBoxFlat { BgColor = new Color("f5d76e") };
            bg.SetCornerRadiusAll(9);
            bg.SetContentMarginAll(3);
            bg.ContentMarginLeft = bg.ContentMarginRight = 7;
            p.Count.AddThemeStyleboxOverride("normal", bg);
            p.Tile.AddChild(p.Count);
        }
        p.Count.Visible = p.Edge!.Visible;
        p.Count.Modulate = p.Edge.Modulate;
        if (p.ShownCount != shown)
        {
            p.ShownCount = shown;
            p.Count.Text = BoardPile.NumberText(shown);
            p.Count.Size = Vector2.Zero;
        }
        PlaceCount(p);
    }

    /// <summary>Count badge in the pile's lower right corner, on the top copy.</summary>
    private static void PlaceCount(BoardPile p)
    {
        var top = BoardPile.CopyOffset(Math.Max(0, p.Visible - 1));
        var sz = p.Count!.GetCombinedMinimumSize();
        p.Count.Position = top + TileSize - sz - new Vector2(6, 6);
    }

    /// <summary>The bonus badge rides on the top copy rather than the bottom one.</summary>
    private static void PlaceBonus(BoardPile p)
    {
        if (p.Bonus == null) return;
        p.Bonus.Position = new Vector2(6, TileSize.Y * 0.32f) + BoardPile.CopyOffset(Math.Max(0, p.Visible - 1));
    }

    private static void SetBonus(BoardPile p, Num bonus)
    {
        var text = bonus != Num.Zero ? "+" + StonerBone.Game.Playback.CascadePlayback.Display(bonus) : "";
        if (text == p.BonusText) return;
        p.BonusText = text;
        if (text.Length == 0)
        {
            if (p.Bonus != null) p.Bonus.Visible = false;
            return;
        }
        if (p.Bonus == null)
        {
            p.Bonus = new Label { Name = "Badge", HorizontalAlignment = HorizontalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
            p.Bonus.AddThemeColorOverride("font_color", new Color("0b0c10"));
            var bg = new StyleBoxFlat { BgColor = new Color("f5d76e") };
            bg.SetCornerRadiusAll(10);
            bg.SetContentMarginAll(4);
            p.Bonus.AddThemeStyleboxOverride("normal", bg);
            p.Bonus.Size = new Vector2(TileSize.X - 12, 42);
            p.Tile.AddChild(p.Bonus);
        }
        p.Bonus.Visible = true;
        PlaceBonus(p);
        p.Bonus.Text = text;
        // Shrink to fit rather than clip: a swell bonus can be a long Num string.
        p.Bonus.AddThemeFontSizeOverride("font_size", Math.Clamp((int)((TileSize.X - 16) / (text.Length * 0.56f)), 12, 30));
    }
}
