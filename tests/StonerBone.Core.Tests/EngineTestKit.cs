using StonerBone.Core.Cards;
using StonerBone.Core.Sim;

namespace StonerBone.Core.Tests;

internal static class EngineTestKit
{
    public static readonly CardPool Pool = CardPool.LoadFromJson(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "engine_cards.json")));

    public static CardDef C(string id) => Pool.ById[id];

    /// <summary>A run with an empty hand and the given permanents already on the board, in order.</summary>
    public static Run Setup(ulong seed, params string[] board)
    {
        var run = Run.Start(Enumerable.Repeat(C("big_well"), 30).ToList(), seed);
        run.State.Hand.Clear();
        run.State.Charge = 100;
        foreach (var id in board) Put(run, id);
        return run;
    }

    public static Permanent Put(Run run, string id)
    {
        var p = new Permanent { Uid = run.State.NextUid++, Def = C(id) };
        run.State.Board.Add(p);
        return p;
    }

    /// <summary>Plays a card through the resolver's lower-cap overload, so cap tests stay small.</summary>
    public static IReadOnlyList<SimEvent> PlayCapped(Run run, string id, int cap) =>
        Resolver.Resolve(run.State, new Rng(1), r => r.PlayCard(C(id)), cap);

    public static IReadOnlyList<SimEvent> PlayCard(Run run, string id)
    {
        run.State.Hand.Add(C(id));
        return run.Play(run.State.Hand.Count - 1);
    }
}
