using StonerBone.Core.Cards;

namespace StonerBone.Core.Sim;

public enum PlayCheck { Ok, NotEnoughCharge, WellAlreadyPlayed, RunOver }

public sealed class Run
{
    private readonly Rng _rng;
    private int _nextUid = 1;

    public RunState State { get; } = new();
    public bool IsOver { get; private set; }
    public ulong Seed => _rng.Seed;

    private Run(ulong seed) => _rng = new Rng(seed);

    public static Run Start(IReadOnlyList<CardDef> deck, ulong seed)
    {
        var run = new Run(seed);
        run.State.Library.AddRange(deck);
        run._rng.Shuffle(run.State.Library);
        for (var i = 0; i < RunState.StartingHand; i++) run.Draw();
        run.BeginTurn(1);
        return run;
    }

    public PlayCheck CanPlay(int handIndex)
    {
        if ((uint)handIndex >= (uint)State.Hand.Count)
            throw new ArgumentOutOfRangeException(nameof(handIndex));
        if (IsOver) return PlayCheck.RunOver;
        var card = State.Hand[handIndex];
        if (card.Type == CardType.Well && State.WellPlayedThisTurn) return PlayCheck.WellAlreadyPlayed;
        if (card.Cost > State.Charge) return PlayCheck.NotEnoughCharge;
        return PlayCheck.Ok;
    }

    public IReadOnlyList<SimEvent> Play(int handIndex)
    {
        var check = CanPlay(handIndex);
        if (check != PlayCheck.Ok)
            throw new InvalidOperationException($"Cannot play card at {handIndex}: {check}.");

        var card = State.Hand[handIndex];
        State.Hand.RemoveAt(handIndex);
        State.Charge -= card.Cost;

        if (card.Type == CardType.Well)
        {
            State.WellPlayedThisTurn = true;
            // A Well played mid-turn adds its charge at once as well as to the refill total.
            State.MaxCharge += card.WellCharge;
            State.Charge += card.WellCharge;
        }
        if (card.Type != CardType.Spark)
            State.Board.Add(new Permanent { Uid = _nextUid++, Def = card });

        return ResolvePlay(card);
    }

    public IReadOnlyList<SimEvent> EndTurn()
    {
        if (IsOver) throw new InvalidOperationException("The run is over.");
        // Turn end triggers belong to Task 4's resolver.
        var events = ResolveTurnEdge(EventKind.TurnEnd);
        if (State.Turn >= RunState.TotalTurns)
        {
            IsOver = true;
            return events;
        }
        BeginTurn(State.Turn + 1);
        return events;
    }

    private void BeginTurn(int turn)
    {
        State.Turn = turn;
        State.Charge = State.MaxCharge;
        State.WellPlayedThisTurn = false;
        if (turn > 1) Draw();
    }

    private void Draw()
    {
        if (State.Library.Count == 0) return;
        State.Hand.Add(State.Library[^1]);
        State.Library.RemoveAt(State.Library.Count - 1);
    }

    // ---- Task 4 seam -------------------------------------------------------------------
    // Everything below is a stub replaced by Task 4's Resolver: it applies only the direct
    // on-play effects the Task 3 tests need and emits no events. No triggers, no cap.

    private IReadOnlyList<SimEvent> ResolvePlay(CardDef card)
    {
        foreach (var fx in card.OnPlay)
        {
            switch (fx.Kind)
            {
                case EffectKind.Draw:
                    for (var i = 0; i < (int)fx.Amount.Value; i++) Draw();
                    break;
                case EffectKind.GainLife:
                    State.Life += fx.Amount;
                    break;
                case EffectKind.PayLife:
                    // Life never drops below 1.
                    var after = State.Life - fx.Amount;
                    State.Life = after < 1 ? (Num)1 : after;
                    break;
                case EffectKind.ProduceCharge:
                    State.Charge += (int)fx.Amount.Value;
                    break;
            }
        }
        return Array.Empty<SimEvent>();
    }

    private IReadOnlyList<SimEvent> ResolveTurnEdge(EventKind kind) => Array.Empty<SimEvent>();
}
