using System;
using System.Collections.Generic;
using Godot;
using StonerBone.Core.Cards;
using StonerBone.Core.Sim;
using StonerBone.Game.Art;

namespace StonerBone.Game.Screens;

/// <summary>
/// The hand along the bottom. Cards overlap as the hand grows so any count fits; the hovered
/// card lifts to full size so its text is readable. Double-click plays; dragging past the top
/// of the hand area onto the board plays.
/// </summary>
public partial class HandView : Control
{
    public const float CardScale = 0.62f;
    public static readonly Vector2 SmallSize = CardView.CardSize * CardScale;

    /// <summary>Raised with the hand index on a double-click or a drop on the board.</summary>
    public event Action<int>? PlayRequested;

    /// <summary>Raised with the refusal reason when a dimmed card is hovered, and "" when the hover leaves.</summary>
    public event Action<string>? HoverReason;

    private readonly List<HandCard> _cards = new();
    private PackedScene _cardScene = null!;
    private CardView? _ghost;
    private int _dragIndex = -1;
    private int _hovered = -1;

    public IReadOnlyList<HandCard> Cards => _cards;

    public override void _Ready()
    {
        _cardScene = GD.Load<PackedScene>("res://Art/CardView.tscn");
        MouseFilter = MouseFilterEnum.Ignore;
        Resized += Layout;
    }

    public void SetHand(IReadOnlyList<CardDef> hand, Func<int, PlayCheck> check, int charge)
    {
        CancelDrag();
        // Reuse cards whose def is still in hand: a 50+ card hand rebuilt from scratch every play
        // stalled the frame each cascade starts on.
        var spare = new Dictionary<CardDef, Queue<HandCard>>();
        foreach (var c in _cards)
        {
            if (!spare.TryGetValue(c.Def, out var q)) spare[c.Def] = q = new Queue<HandCard>();
            q.Enqueue(c);
        }
        _cards.Clear();
        _hovered = -1;
        for (var i = 0; i < hand.Count; i++)
        {
            HandCard card;
            if (spare.TryGetValue(hand[i], out var q) && q.Count > 0)
            {
                card = q.Dequeue();
                card.Index = i;
                card.ResetInput();
                card.SetLifted(false);
                MoveChild(card, -1); // tree order decides which overlapped card gets the mouse
            }
            else
            {
                card = new HandCard(this, i, _cardScene, hand[i]);
                AddChild(card);
            }
            var result = check(i);
            card.SetPlayable(result == PlayCheck.Ok, Reason(result, hand[i], charge));
            _cards.Add(card);
        }
        foreach (var q in spare.Values)
            foreach (var c in q) c.QueueFree();
        BuildFaces();
        Layout();
    }

    private const double FaceBudgetMs = 6;

    /// <summary>
    /// Builds card faces for new hand cards, rightmost first (it is the one shown whole), within a
    /// per-frame budget. A draw engine can add dozens of cards in one play, and building every face
    /// in one frame stalled it; cards without a face yet show a plain back for a frame or two.
    /// </summary>
    private void BuildFaces()
    {
        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        for (var i = _cards.Count - 1; i >= 0; i--)
        {
            if (_cards[i].HasFace) continue;
            if (System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds > FaceBudgetMs) return;
            _cards[i].BuildFace();
        }
    }

    public override void _Process(double delta) => BuildFaces();

    public static string Reason(PlayCheck check, CardDef card, int charge) => check switch
    {
        PlayCheck.Ok => "",
        PlayCheck.NotEnoughCharge => $"Needs {card.Cost} charge, you have {charge}.",
        PlayCheck.WellAlreadyPlayed => "You already played a Well this turn.",
        PlayCheck.RunOver => "The run is over.",
        _ => check.ToString(),
    };

    private void Layout()
    {
        var n = _cards.Count;
        if (n == 0) return;
        var w = SmallSize.X;
        var avail = Size.X - 40;
        var step = n == 1 ? 0 : Math.Min(w + 14, (avail - w) / (n - 1));
        var total = w + step * (n - 1);
        var x0 = (Size.X - total) / 2;
        var y = Size.Y - SmallSize.Y - 16;
        for (var i = 0; i < n; i++)
        {
            var c = _cards[i];
            c.Position = new Vector2(x0 + step * i, y);
            c.ZIndex = i == _hovered ? 100 : i;
            c.SetLifted(i == _hovered);
        }
    }

    internal void Hover(int index, bool on)
    {
        if (index >= 0 && index < _cards.Count) HoverReason?.Invoke(on && !_cards[index].Playable ? _cards[index].Reason : "");
        if (on) _hovered = index;
        else if (_hovered == index) _hovered = -1;
        Layout();
    }

    internal void DoubleClicked(int index) => PlayRequested?.Invoke(index);

    internal void BeginDrag(int index, CardDef def)
    {
        CancelDrag();
        _dragIndex = index;
        _ghost = _cardScene.Instantiate<CardView>();
        _ghost.TopLevel = true;
        _ghost.ZIndex = 200;
        _ghost.Scale = Vector2.One * 0.7f;
        _ghost.Modulate = new Color(1, 1, 1, 0.85f);
        AddChild(_ghost);
        HandCard.IgnoreMouse(_ghost);
        _ghost.Bind(def);
        _cards[index].Modulate = new Color(1, 1, 1, 0.3f);
        Hover(index, false);
    }

    internal void DragTo(Vector2 globalPos)
    {
        if (_ghost != null) _ghost.GlobalPosition = globalPos - CardView.CardSize * 0.35f;
    }

    internal void EndDrag(Vector2 globalPos)
    {
        var index = _dragIndex;
        CancelDrag();
        // The board is everything above the hand strip.
        if (index >= 0 && globalPos.Y < GlobalPosition.Y + Size.Y - SmallSize.Y - 40)
            PlayRequested?.Invoke(index);
        else if (index >= 0 && index < _cards.Count)
            _cards[index].RestoreLook();
    }

    private void CancelDrag()
    {
        _ghost?.QueueFree();
        _ghost = null;
        _dragIndex = -1;
    }
}

/// <summary>One card in the hand: a scaled CardView plus mouse handling.</summary>
public partial class HandCard : Control
{
    private const float DragThreshold = 12f;

    private readonly HandView _owner;
    private readonly PackedScene _scene;
    private CardView _view = null!;
    private Panel? _back;
    private bool _lifted;
    private readonly CardDef _def;
    private bool _pressing, _dragging, _playable = true;
    private Vector2 _pressPos;

    public int Index { get; set; }
    public CardDef Def => _def;
    public bool Playable => _playable;
    public string Reason { get; private set; } = "";
    public bool HasFace => _back == null;

    public HandCard(HandView owner, int index, PackedScene scene, CardDef def)
    {
        _owner = owner;
        _scene = scene;
        Index = index;
        _def = def;
        Size = HandView.SmallSize;
        CustomMinimumSize = HandView.SmallSize;
        MouseFilter = MouseFilterEnum.Stop;
        // A plain back until HandView builds the face within its frame budget.
        _back = new Panel { MouseFilter = MouseFilterEnum.Ignore, Size = HandView.SmallSize };
        var style = new StyleBoxFlat { BgColor = new Color("14151c"), BorderColor = new Color("8a91a3") };
        style.SetBorderWidthAll(3);
        style.SetCornerRadiusAll(10);
        _back.AddThemeStyleboxOverride("panel", style);
        AddChild(_back);
        MouseEntered += () => _owner.Hover(Index, true);
        MouseExited += () => { if (!_dragging) _owner.Hover(Index, false); };
    }

    public static void IgnoreMouse(Control c)
    {
        c.MouseFilter = MouseFilterEnum.Ignore;
        foreach (var child in c.GetChildren())
            if (child is Control cc) IgnoreMouse(cc);
    }

    public void ResetInput() => _pressing = _dragging = false;

    public void BuildFace()
    {
        if (_back == null) return;
        _back.QueueFree();
        _back = null;
        _view = _scene.Instantiate<CardView>();
        AddChild(_view);
        IgnoreMouse(_view);
        _view.Bind(_def);
        ApplyLift();
    }

    public void SetPlayable(bool playable, string reason)
    {
        _playable = playable;
        Reason = reason;
        RestoreLook();
    }

    public void RestoreLook() =>
        Modulate = _playable ? Colors.White : new Color(0.42f, 0.42f, 0.46f, 1f);

    /// <summary>The hovered card grows to full size, rising so its bottom stays on the hand line.</summary>
    public void SetLifted(bool lifted)
    {
        if (_dragging) return;
        _lifted = lifted;
        if (lifted && _back != null) BuildFace(); // hovering shows the face at once
        else ApplyLift();
    }

    private void ApplyLift()
    {
        if (_back != null) return;
        var lifted = _lifted;
        var scale = lifted ? 1f : HandView.CardScale;
        _view.Scale = Vector2.One * scale;
        var size = CardView.CardSize * scale;
        var pos = lifted ? new Vector2((HandView.SmallSize.X - size.X) / 2, HandView.SmallSize.Y - size.Y) : Vector2.Zero;
        if (lifted)
        {
            // Keep the enlarged card inside the viewport: the end cards of a wide hand would otherwise clip.
            const float margin = 8f;
            var view = GetViewportRect().Size;
            var left = GlobalPosition.X + pos.X;
            if (left < margin) pos.X += margin - left;
            else if (left + size.X > view.X - margin) pos.X -= left + size.X - (view.X - margin);
        }
        _view.Position = pos;
        // Long rules text runs past the card frame; trim it at rest, show it all when lifted.
        ClipContents = !lifted;
    }

    public override void _GuiInput(InputEvent e)
    {
        if (e is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
        {
            if (mb.Pressed && mb.DoubleClick)
            {
                _pressing = false;
                _owner.DoubleClicked(Index);
                AcceptEvent();
            }
            else if (mb.Pressed)
            {
                _pressing = true;
                _pressPos = mb.GlobalPosition;
                AcceptEvent();
            }
            else
            {
                if (_dragging)
                {
                    _dragging = false;
                    _owner.EndDrag(mb.GlobalPosition);
                }
                _pressing = false;
                AcceptEvent();
            }
        }
        else if (e is InputEventMouseMotion mm && _pressing)
        {
            if (!_dragging && mm.GlobalPosition.DistanceTo(_pressPos) > DragThreshold)
            {
                _dragging = true;
                _owner.BeginDrag(Index, _def);
            }
            if (_dragging) _owner.DragTo(mm.GlobalPosition);
            AcceptEvent();
        }
    }
}
