using StonerBone.Core.Cards;

namespace StonerBone.Core.Sim;

public enum PlayCheck { Ok, NotEnoughCharge, WellAlreadyPlayed, RunOver }

public sealed class Run
{
    private readonly Rng _rng;

    public RunState State { get; } = new();
    public bool IsOver { get; private set; }
    public ulong Seed => _rng.Seed;

    private Run(ulong seed) => _rng = new Rng(seed);

    /// <param name="tokens">Card defs CreateToken effects may name. Deck cards are always available.</param>
    public static Run Start(IReadOnlyList<CardDef> deck, ulong seed, IEnumerable<CardDef>? tokens = null)
    {
        var run = new Run(seed);
        foreach (var c in deck.Concat(tokens ?? Enumerable.Empty<CardDef>())) run.State.TokenDefs.TryAdd(c.Id, c);
        run.State.Library.AddRange(deck);
        run._rng.Shuffle(run.State.Library);
        for (var i = 0; i < RunState.StartingHand && run.State.Library.Count > 0; i++)
        {
            run.State.Hand.Add(run.State.Library[^1]);
            run.State.Library.RemoveAt(run.State.Library.Count - 1);
        }
        run.BeginTurn(1); // the board is empty on turn 1, so its stream is always empty
        return run;
    }

    public Persist.RunResult ToResult(string deckId, bool auto)
    {
        if (!IsOver) throw new InvalidOperationException("The run is not over.");
        return new Persist.RunResult(Seed, deckId,
            new Persist.StatResult(State.DamageInfiniteTurn is null ? State.Damage : State.DamageFinite, State.DamageInfiniteTurn),
            new Persist.StatResult(State.LifeInfiniteTurn is null ? State.Life : State.LifeFinite, State.LifeInfiniteTurn),
            auto, DateTime.UtcNow);
    }

    public Persist.RunLog ToLog(string deckId, bool auto) =>
        new(ToResult(deckId, auto), new(State.DamageByCard), new(State.LifeByCard));

    public PlayCheck CanPlay(int handIndex)
    {
        if (IsOver) return PlayCheck.RunOver;
        if ((uint)handIndex >= (uint)State.Hand.Count)
            throw new ArgumentOutOfRangeException(nameof(handIndex));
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
            State.MaxCharge = SaturatingAdd(State.MaxCharge, card.WellCharge);
            State.Charge = SaturatingAdd(State.Charge, card.WellCharge);
        }

        return Resolver.Resolve(State, _rng, r => r.PlayCard(card));
    }

    /// <summary>Resolves turn-end triggers, then (unless the run is over) the next turn's draw and turn-start triggers.</summary>
    public IReadOnlyList<SimEvent> EndTurn()
    {
        if (IsOver) throw new InvalidOperationException("The run is over.");
        var events = Resolver.Resolve(State, _rng, r => r.FireTurnEdge(EventKind.TurnEnd));
        if (State.Turn >= RunState.TotalTurns)
        {
            IsOver = true;
            return events;
        }
        var next = BeginTurn(State.Turn + 1);
        return next.Count == 0 ? events : events.Concat(next).ToList();
    }

    private IReadOnlyList<SimEvent> BeginTurn(int turn)
    {
        State.Turn = turn;
        State.Charge = State.MaxCharge;
        State.WellPlayedThisTurn = false;
        return Resolver.Resolve(State, _rng, r =>
        {
            if (turn > 1) r.DrawCards(1);
            r.FireTurnEdge(EventKind.TurnStart);
        });
    }

    private static int SaturatingAdd(int a, int b) => (int)Math.Min((long)a + b, int.MaxValue);
}
