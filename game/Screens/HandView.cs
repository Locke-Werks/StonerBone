using System;
using System.Collections.Generic;
using Godot;
using StonerBone.Core.Cards;
using StonerBone.Core.Sim;
using StonerBone.Game.Animation;
using StonerBone.Game.Art;

namespace StonerBone.Game.Screens;

/// <summary>
/// The hand along the bottom. Cards overlap as the hand grows so any count fits; the hovered
/// card lifts to full size so its text is readable. Double-click plays; dragging past the top
/// of the hand area onto the board plays. Cards slide to their slots instead of snapping, drawn
/// cards can wait hidden until a draw cue flies them in, and removed cards fade out.
/// </summary>
public partial class HandView : Control
{
    public const float CardScale = 0.62f;
    public static readonly Vector2 SmallSize = CardView.CardSize * CardScale;

    /// <summary>Seconds at 1x for a card to slide to a new slot, and for a fade in or out.</summary>
    public const float SlideTime = 0.18f;
    public const float FadeTime = 0.14f;

    /// <summary>Raised with the hand index on a double-click or a drop on the board.</summary>
    public event Action<int>? PlayRequested;

    /// <summary>Raised with the refusal reason when a dimmed card is hovered, and "" when the hover leaves.</summary>
    public event Action<string>? HoverReason;

    private readonly List<HandCard> _cards = new();
    private readonly List<HandCard> _pending = new();
    private readonly List<HandCard> _moving = new();
    private readonly Dictionary<CardDef, Queue<HandCard>> _spare = new();
    private PackedScene _cardScene = null!;
    private CardView? _ghost;
    private int _dragIndex = -1;
    private int _hovered = -1;
    private bool _hideNext;

    // The card a play came from, so its flight starts where the card was.
    private HandCard? _played;
    private string _playedId = "";
    private HandCard? _removed;
    private Rect2 _removedRect;

    public IReadOnlyList<HandCard> Cards => _cards;

    /// <summary>Playback speed scale (1 at 1x, about 0.25 at Fast); each motion keeps the scale it started with.</summary>
    public float TimeScale { get; set; } = 1f;

    /// <summary>
    /// Set by playback around its refresh. The hand is rebuilt a frame later, so a true value arms
    /// the next rebuild: its new cards start transparent and wait in draw order for RevealNext.
    /// False never disarms; RevealAll does.
    /// </summary>
    public bool HidePending
    {
        get => _hideNext;
        set { if (value) _hideNext = true; }
    }

    /// <summary>True while a draw cue could still find a card: one is waiting, or the next rebuild will add some.</summary>
    public bool AwaitingReveal => _hideNext || _pending.Count > 0;

    /// <summary>Cards still fully transparent and waiting for a reveal, for the autotest.</summary>
    public int HiddenCards => _pending.Count;

    /// <summary>Cards waiting for a reveal, the name the cascade autotest checks.</summary>
    public int PendingCount => _pending.Count;

    /// <summary>Progress (0 to 1) of the first drawn card still flying in, or -1; for the autotest.</summary>
    public float DrawFlightProgress
    {
        get
        {
            foreach (var c in _moving)
                if (IsInstanceValid(c) && c.Flying) return c.FlightProgress;
            return -1;
        }
    }

    /// <summary>Visual rect of the card last sent through PlayRequested, captured before it leaves the hand.</summary>
    public Rect2 LastPlayedRect { get; private set; }

    public override void _Ready()
    {
        _cardScene = GD.Load<PackedScene>("res://Art/CardView.tscn");
        MouseFilter = MouseFilterEnum.Ignore;
        Resized += Layout;
    }

    public void SetHand(IReadOnlyList<CardDef> hand, Func<int, PlayCheck> check, int charge)
    {
        CancelDrag();
        var hide = _hideNext;
        _hideNext = false;
        // Reuse cards whose def is still in hand: a 50+ card hand rebuilt from scratch every play
        // stalled the frame each cascade starts on. The card a play was taken from is never reused.
        foreach (var q in _spare.Values) q.Clear();
        // A card TakePlayed already hid is the one the flight replaced: it goes without a fade.
        var leaving = _played != null && IsInstanceValid(_played) && _played.Alpha <= 0.01f ? _played : null;
        _played = null;
        _removed = null;
        foreach (var c in _cards)
        {
            if (c == leaving) continue;
            if (!_spare.TryGetValue(c.Def, out var q)) _spare[c.Def] = q = new Queue<HandCard>();
            q.Enqueue(c);
        }
        _cards.Clear();
        _hovered = -1;
        for (var i = 0; i < hand.Count; i++)
        {
            HandCard card;
            if (_spare.TryGetValue(hand[i], out var q) && q.Count > 0)
            {
                card = q.Dequeue();
                card.Index = i;
                card.ResetInput();
                card.SetLifted(false);
                // A concealed card the rebuild kept was not the one played: bring it back.
                if (!card.Waiting && card.Alpha < 0.99f && !card.Fading)
                {
                    card.MouseFilter = MouseFilterEnum.Stop;
                    card.StartFade(1, FadeTime * TimeScale);
                    Track(card);
                }
                MoveChild(card, -1); // tree order decides which overlapped card gets the mouse
            }
            else
            {
                card = new HandCard(this, i, _cardScene, hand[i]) { Fresh = true };
                AddChild(card);
                if (hide)
                {
                    card.SetHidden(true);
                    _pending.Add(card);
                }
            }
            var result = check(i);
            card.SetPlayable(result == PlayCheck.Ok, Reason(result, hand[i], charge));
            _cards.Add(card);
        }
        if (leaving != null && IsInstanceValid(leaving)) Drop(leaving, false);
        foreach (var q in _spare.Values)
            while (q.Count > 0)
            {
                var c = q.Dequeue();
                if (c.Alpha > 0.01f) { _removed = c; _removedRect = c.VisualRect; }
                Drop(c, true);
            }
        // A refused play removes nothing, so its captured rect must not leak into a later play.
        if (leaving == null && _removed == null) _playedId = "";
        // Faces are built from _Process under their own budget, measured apart from the rebuild.
        Layout();
    }

    /// <summary>Takes a card out of the hand: faded out in place, or freed at once when already invisible.</summary>
    private void Drop(HandCard c, bool fade)
    {
        _pending.Remove(c);
        c.MouseFilter = MouseFilterEnum.Ignore;
        if (!fade || c.Alpha <= 0.01f)
        {
            _moving.Remove(c);
            c.QueueFree();
            return;
        }
        c.StartFade(0, FadeTime * TimeScale);
        c.Fading = true;
        Track(c);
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

    /// <summary>Longest BuildFaces call so far, in ms; the autotest logs it apart from the hand rebuild.</summary>
    public double MaxFacesMs { get; set; }

    public override void _Process(double delta)
    {
        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        BuildFaces();
        MaxFacesMs = Math.Max(MaxFacesMs, System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
        if (_moving.Count > 0) UpdateMotion((float)delta);
        StonerBone.Game.Playback.FrameProbe.Hand += StonerBone.Game.Playback.FrameProbe.Since(t0);
    }

    public static string Reason(PlayCheck check, CardDef card, int charge) => check switch
    {
        PlayCheck.Ok => "",
        PlayCheck.NotEnoughCharge => $"Needs {card.Cost} charge, you have {charge}.",
        PlayCheck.WellAlreadyPlayed => "You already played a Well this turn.",
        PlayCheck.RunOver => "The run is over.",
        _ => check.ToString(),
    };

    /// <summary>
    /// Works out every slot and retargets only the cards whose slot changed. A card already moving
    /// keeps its one motion record; nothing here allocates.
    /// </summary>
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
        var slide = SlideTime * TimeScale;
        for (var i = 0; i < n; i++)
        {
            var c = _cards[i];
            var slot = new Vector2(x0 + step * i, y);
            if (c.Fresh)
            {
                // First placement: no slide in from the corner. A card not waiting for a draw cue fades in.
                c.Fresh = false;
                c.Slot = slot;
                c.Position = slot;
                if (!c.Waiting) { c.SetAlpha(0); c.StartFade(1, FadeTime * TimeScale); Track(c); }
            }
            else if (c.Slot != slot)
            {
                c.Slot = slot;
                if (c.Waiting) c.Position = slot;
                else if (!c.Flying) { c.StartSlide(slide); Track(c); }
                // A flying card bends its curve toward the new slot on its own.
            }
            if (!c.Flying) c.ZIndex = i == _hovered ? 100 : i;
            c.SetLifted(i == _hovered);
        }
    }

    private void Track(HandCard c)
    {
        if (c.Tracked) return;
        c.Tracked = true;
        _moving.Add(c);
    }

    private void UpdateMotion(float dt)
    {
        for (var i = 0; i < _moving.Count; i++)
        {
            var c = _moving[i];
            if (!IsInstanceValid(c) || !c.Step(dt))
            {
                if (IsInstanceValid(c))
                {
                    c.Tracked = false;
                    if (c.Fading) c.QueueFree();
                    else c.ZIndex = c.Index == _hovered ? 100 : c.Index;
                }
                _moving[i] = _moving[^1];
                _moving.RemoveAt(_moving.Count - 1);
                i--;
            }
        }
    }

    /// <summary>
    /// Flies the next card waiting for a reveal, in draw order, from a global point to its slot along a
    /// curve. A draw cue names the card that caused the draw, not the card drawn, so it takes no id.
    /// False when none is waiting.
    /// </summary>
    public bool RevealNext(Vector2 from)
    {
        if (_pending.Count == 0) return false;
        var c = _pending[0];
        _pending.RemoveAt(0);
        if (!IsInstanceValid(c)) return true;
        // The budgeted builder may not have reached this card yet; one face now beats a frame of back.
        if (!c.HasFace) c.BuildFace();
        c.SetHidden(false);
        c.StartFlight(from - GlobalPosition - SmallSize / 2, (float)AnimTiming.Flight * TimeScale);
        c.ZIndex = 90;
        Track(c);
        return true;
    }

    /// <summary>Fades in every card still waiting and disarms the next rebuild. Playback end and reset call this.</summary>
    public void RevealAll()
    {
        _hideNext = false;
        _playedId = "";
        if (_pending.Count == 0) return;
        foreach (var c in _pending)
        {
            if (!IsInstanceValid(c)) continue;
            c.SetHidden(false);
            c.Position = c.Slot;
            c.StartFade(1, FadeTime * TimeScale);
            Track(c);
        }
        _pending.Clear();
    }

    /// <summary>Ends every motion where it was headed: cards at their slots and visible, fading cards gone.</summary>
    public void ResetMotion()
    {
        RevealAll();
        foreach (var c in _moving)
        {
            if (!IsInstanceValid(c)) continue;
            c.Tracked = false;
            if (c.Fading) { c.QueueFree(); continue; }
            c.Finish();
            c.ZIndex = c.Index == _hovered ? 100 : c.Index;
        }
        _moving.Clear();
        // A card TakePlayed concealed may be reused by the next rebuild: it must come back whole.
        if (_played != null && IsInstanceValid(_played) && !_played.Waiting) _played.SetHidden(false);
        _played = null;
        _playedId = "";
    }

    /// <summary>
    /// Where a played card's flight should start, hiding the hand card it replaces so the two never
    /// show together. Uses the card sent through PlayRequested, else a visible card with this def
    /// (Auto plays without a click), else the last card the rebuild faded out.
    /// </summary>
    public bool TakePlayed(string cardId, out Rect2 rect)
    {
        var removed = _removed != null && IsInstanceValid(_removed) && _removed.Def.Id == cardId ? _removed : null;
        if (_playedId == cardId)
        {
            _playedId = "";
            rect = LastPlayedRect;
            if (_played != null && IsInstanceValid(_played) && _played.Def.Id == cardId) Conceal(_played);
            if (removed != null) { Conceal(removed); _removed = null; }
            return true;
        }
        if (removed != null)
        {
            rect = _removedRect;
            Conceal(removed);
            _removed = null;
            return true;
        }
        // Only while the rebuild is still pending does the old hand hold the card about to leave.
        // After it, a card of this def still in hand is staying (the play came from an effect), and
        // concealing it would leave it invisible until some later rebuild.
        for (var i = _hideNext ? _cards.Count - 1 : -1; i >= 0; i--)
        {
            var c = _cards[i];
            if (c.Def.Id != cardId || c.Waiting || c.Alpha < 0.99f || c == _played) continue;
            rect = c.VisualRect;
            _played = c;
            Conceal(c);
            return true;
        }
        rect = default;
        return false;
    }

    /// <summary>Makes a card invisible at once: the flight copy is drawn over exactly where it was.</summary>
    private static void Conceal(HandCard c)
    {
        c.Finish();
        c.SetAlpha(0);
        c.MouseFilter = MouseFilterEnum.Ignore;
    }

    internal void Hover(int index, bool on)
    {
        if (index >= 0 && index < _cards.Count) HoverReason?.Invoke(on && !_cards[index].Playable ? _cards[index].Reason : "");
        var old = _hovered;
        if (on) _hovered = index;
        else if (_hovered == index) _hovered = -1;
        if (old == _hovered) return;
        // Only the two cards whose lift changed are touched, not the whole hand.
        Restack(old);
        Restack(_hovered);
    }

    private void Restack(int i)
    {
        if (i < 0 || i >= _cards.Count) return;
        var c = _cards[i];
        if (!c.Flying) c.ZIndex = i == _hovered ? 100 : i;
        c.SetLifted(i == _hovered);
    }

    private void NotePlayed(int index, Rect2? rect = null)
    {
        if (index < 0 || index >= _cards.Count) return;
        _played = _cards[index];
        _playedId = _played.Def.Id;
        LastPlayedRect = rect ?? _played.VisualRect;
    }

    internal void DoubleClicked(int index)
    {
        NotePlayed(index);
        PlayRequested?.Invoke(index);
    }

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
        _cards[index].SetDimmed(true);
        Hover(index, false);
    }

    internal void DragTo(Vector2 globalPos)
    {
        if (_ghost != null) _ghost.GlobalPosition = globalPos - CardView.CardSize * 0.35f;
    }

    internal void EndDrag(Vector2 globalPos)
    {
        var index = _dragIndex;
        var ghostRect = _ghost?.GetGlobalRect();
        CancelDrag();
        // The board is everything above the hand strip.
        if (index >= 0 && globalPos.Y < GlobalPosition.Y + Size.Y - SmallSize.Y - 40)
        {
            // The flight starts from the dropped ghost, which is where the eye is.
            NotePlayed(index, ghostRect);
            PlayRequested?.Invoke(index);
        }
        else if (index >= 0 && index < _cards.Count)
            _cards[index].SetDimmed(false);
    }

    private void CancelDrag()
    {
        _ghost?.QueueFree();
        _ghost = null;
        _dragIndex = -1;
    }
}

/// <summary>One card in the hand: a scaled CardView plus mouse handling and its own motion state.</summary>
public partial class HandCard : Control
{
    private const float DragThreshold = 12f;

    private readonly HandView _owner;
    private readonly PackedScene _scene;
    private CardView _view = null!;
    private Panel? _back;
    private bool _lifted;
    private readonly CardDef _def;
    private bool _pressing, _dragging, _playable = true, _dimmed;
    private Vector2 _pressPos;

    // One motion record per card, advanced by HandView each frame: a slide, a curved flight, a fade.
    private Vector2 _from, _ctrl;
    private float _moveT = -1, _moveDur;
    private bool _curved;
    private float _alpha = 1, _fadeFrom, _fadeTo, _fadeT = -1, _fadeDur;

    public int Index { get; set; }
    public CardDef Def => _def;
    public bool Playable => _playable;
    public string Reason { get; private set; } = "";
    public bool HasFace => _back == null;

    /// <summary>Where Layout wants the card, in hand coordinates.</summary>
    public Vector2 Slot { get; set; }

    /// <summary>Not placed yet: the first Layout puts it straight on its slot.</summary>
    public bool Fresh { get; set; }

    /// <summary>In HandView's motion list.</summary>
    public bool Tracked { get; set; }

    /// <summary>Removed from the hand and fading out; freed when the fade ends.</summary>
    public bool Fading { get; set; }

    /// <summary>Transparent while waiting for a draw cue.</summary>
    public bool Waiting { get; private set; }

    public bool Flying => _curved && _moveT >= 0;
    public float FlightProgress => Flying ? _moveT : -1;
    public float Alpha => _alpha;

    /// <summary>Global rect of what is drawn: the lifted face when hovered, else the card.</summary>
    public Rect2 VisualRect => _back == null && _view != null ? _view.GetGlobalRect() : GetGlobalRect();

    public HandCard(HandView owner, int index, PackedScene scene, CardDef def)
    {
        _owner = owner;
        _scene = scene;
        Index = index;
        _def = def;
        Size = HandView.SmallSize;
        CustomMinimumSize = HandView.SmallSize;
        PivotOffset = HandView.SmallSize / 2;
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
        _dimmed = false;
        RestoreLook();
    }

    public void SetDimmed(bool dimmed)
    {
        _dimmed = dimmed;
        RestoreLook();
    }

    public void RestoreLook()
    {
        var c = _playable ? Colors.White : new Color(0.42f, 0.42f, 0.46f, 1f);
        c.A = _alpha * (_dimmed ? 0.3f : 1f);
        Modulate = c;
    }

    public void SetAlpha(float a)
    {
        _alpha = a;
        RestoreLook();
    }

    public void SetHidden(bool hidden)
    {
        Waiting = hidden;
        _fadeT = -1;
        SetAlpha(hidden ? 0 : 1);
        MouseFilter = hidden ? MouseFilterEnum.Ignore : MouseFilterEnum.Stop;
    }

    public void StartFade(float to, float dur)
    {
        _fadeFrom = _alpha;
        _fadeTo = to;
        _fadeDur = dur;
        _fadeT = 0;
    }

    /// <summary>Straight slide from where the card is now to its slot, easing out.</summary>
    public void StartSlide(float dur)
    {
        _from = Position;
        _curved = false;
        _moveDur = dur;
        _moveT = 0;
    }

    /// <summary>Arcs from a point to the slot, fading in over the first part so it never pops.</summary>
    public void StartFlight(Vector2 from, float dur)
    {
        _from = from;
        Position = from;
        _ctrl = Curves.ArcControl(from, Slot, 0.3f, 90f);
        _curved = true;
        _moveDur = dur;
        _moveT = 0;
        SetAlpha(0);
        MouseFilter = MouseFilterEnum.Ignore; // no hover on a card still in the air
    }

    /// <summary>Advances the motion one frame; false once nothing is left to do.</summary>
    public bool Step(float dt)
    {
        var busy = false;
        if (_moveT >= 0)
        {
            _moveT = _moveDur <= 0 ? 1 : Math.Min(1, _moveT + dt / _moveDur);
            if (_curved)
            {
                var e = Curves.SineInOut(_moveT);
                // The end follows the slot, which keeps moving while the hand spreads.
                Position = Curves.Bezier(_from, _ctrl, Slot, e);
                Rotation = Mathf.Sin(_moveT * Mathf.Pi) * -0.12f;
                var a = Math.Min(1f, _moveT / 0.2f);
                if (_fadeT < 0 && a != _alpha) SetAlpha(a);
            }
            else
            {
                var k = 1 - (1 - _moveT) * (1 - _moveT) * (1 - _moveT);
                Position = _from.Lerp(Slot, k);
            }
            if (_moveT < 1) busy = true;
            else EndMove();
        }
        if (_fadeT >= 0)
        {
            _fadeT = _fadeDur <= 0 ? 1 : Math.Min(1, _fadeT + dt / _fadeDur);
            SetAlpha(Mathf.Lerp(_fadeFrom, _fadeTo, _fadeT));
            if (_fadeT < 1) busy = true;
            else _fadeT = -1;
        }
        return busy;
    }

    private void EndMove()
    {
        _moveT = -1;
        if (!_curved) return;
        _curved = false;
        Rotation = 0;
        if (!Fading && !Waiting && _alpha > 0) MouseFilter = MouseFilterEnum.Stop;
        if (_fadeT < 0 && !Fading) SetAlpha(1);
    }

    /// <summary>Jumps to the end of every motion.</summary>
    public void Finish()
    {
        if (_moveT >= 0) { Position = Slot; EndMove(); }
        if (_fadeT >= 0) { _fadeT = -1; SetAlpha(_fadeTo); }
    }

    /// <summary>The hovered card grows to full size, rising so its bottom stays on the hand line.</summary>
    public void SetLifted(bool lifted)
    {
        if (_dragging) return;
        if (lifted == _lifted && !lifted) return;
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
