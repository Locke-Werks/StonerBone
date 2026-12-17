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
        foreach (var c in _cards) c.QueueFree();
        _cards.Clear();
        _hovered = -1;
        for (var i = 0; i < hand.Count; i++)
        {
            var card = new HandCard(this, i, _cardScene, hand[i]);
            AddChild(card);
            var result = check(i);
            card.SetPlayable(result == PlayCheck.Ok, Reason(result, hand[i], charge));
            _cards.Add(card);
        }
        Layout();
    }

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
    private readonly CardView _view;
    private readonly CardDef _def;
    private bool _pressing, _dragging, _playable = true;
    private Vector2 _pressPos;

    public int Index { get; }
    public bool Playable => _playable;
    public string Reason { get; private set; } = "";

    public HandCard(HandView owner, int index, PackedScene scene, CardDef def)
    {
        _owner = owner;
        Index = index;
        _def = def;
        Size = HandView.SmallSize;
        CustomMinimumSize = HandView.SmallSize;
        MouseFilter = MouseFilterEnum.Stop;
        _view = scene.Instantiate<CardView>();
        _view.Scale = Vector2.One * HandView.CardScale;
        AddChild(_view);
        IgnoreMouse(_view);
        _view.Bind(def);
        MouseEntered += () => _owner.Hover(Index, true);
        MouseExited += () => { if (!_dragging) _owner.Hover(Index, false); };
    }

    public static void IgnoreMouse(Control c)
    {
        c.MouseFilter = MouseFilterEnum.Ignore;
        foreach (var child in c.GetChildren())
            if (child is Control cc) IgnoreMouse(cc);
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
        var scale = lifted ? 1f : HandView.CardScale;
        _view.Scale = Vector2.One * scale;
        var size = CardView.CardSize * scale;
        _view.Position = lifted ? new Vector2((HandView.SmallSize.X - size.X) / 2, HandView.SmallSize.Y - size.Y) : Vector2.Zero;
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
