using System.Runtime.CompilerServices;
using StonerBone.Core.Cards;

[assembly: InternalsVisibleTo("StonerBone.Core.Tests")]

namespace StonerBone.Core.Sim;

/// <summary>
/// Resolves one play (or turn edge) to completion. FIFO queue of pending triggers: each
/// emitted event enqueues every matching trigger on the board, in board order. Stops when
/// the queue empties or EventCap events have been emitted.
/// </summary>
/// <remarks>
/// A large board fans each event out to hundreds of triggers and a capped resolution processes
/// millions, so the queue and the in-flight trigger are structs, not objects. The emitted events
/// are the only per-step allocations that survive.
/// </remarks>
public sealed partial class Resolver
{
    public const int EventCap = 1_000_000;

    /// <summary>
    /// Bit length past which a total or amount counts as a cap hit (about 10^1000). Beyond this,
    /// BigInteger arithmetic per event grows with the number and a doubling loop goes quadratic
    /// long before the event cap.
    /// </summary>
    public const long MagnitudeCapBits = 3322;

    /// <summary>The trigger whose effect emitted an event, kept by value so CopyTrigger can re-enqueue it.</summary>
    private struct Cause
    {
        public Permanent? Source;
        public TriggerDef? Trigger;
        public EventKind On;
        public Num EventAmount;
        public bool IsCopy;
    }

    private struct Pending
    {
        public Permanent Source;
        public TriggerDef? Trigger;   // null for a card's on-play effects
        public EventKind On;
        public Num EventAmount;
        public int Depth;
        public Cause Cause;           // the trigger that emitted the triggering event
        public bool IsCopy;
    }

    /// <summary>
    /// One queue slot: a run of matching triggers from the board index (the fan-out of one event),
    /// expanded lazily one per step, or a single copied trigger. Same FIFO order as enqueuing each
    /// trigger separately.
    /// </summary>
    private struct Slot
    {
        public List<(Permanent P, TriggerDef T)>? List;
        public int Next, End;
        public Pending Single;
        public int Repeat;            // identical copies of Single queued back to back
        public EventKind On;
        public Num EventAmount;
        public int Depth;
        public Cause Cause;
    }

    private readonly RunState _s;
    private readonly Rng _rng;
    private readonly List<SimEvent> _events = new();
    private readonly List<(Permanent P, TriggerDef T)>[] _byKind;
    private readonly int _cap;

    /// <summary>The board's Engines in board order, kept so targeting never rescans the whole board.</summary>
    private readonly List<Permanent> _engines = new();

    private Slot[] _ring = new Slot[1024];
    private int _head, _count;

    private Pending _cur;
    private bool _hasCur;

    private int _emitted;
    private bool _capped;
    private int _damageLast = -1, _lifeLast = -1;   // _emitted when the stat last changed
    private bool _damageTripped, _lifeTripped;     // the stat's own total crossed the magnitude ceiling
    private readonly Num _damage0, _life0;
    private int _pendingDoubles;

    private Resolver(RunState s, Rng rng, int cap)
    {
        _s = s;
        _rng = rng;
        _cap = cap;
        _damage0 = s.Damage;
        _life0 = s.Life;
        _byKind = new List<(Permanent, TriggerDef)>[Enum.GetValues<EventKind>().Length];
        for (var i = 0; i < _byKind.Length; i++) _byKind[i] = new();
        foreach (var p in s.Board) Index(p);
    }

    public static IReadOnlyList<SimEvent> Resolve(RunState s, Rng rng, Action<Resolver> seed) =>
        Resolve(s, rng, seed, EventCap);

    internal static IReadOnlyList<SimEvent> Resolve(RunState s, Rng rng, Action<Resolver> seed, int cap)
    {
        var r = new Resolver(s, rng, cap);
        seed(r);
        r.Drain();
        r.Close();
        return r._events;
    }

    // ---- seeds ---------------------------------------------------------------------------

    /// <summary>A card is played (cost already paid): it gets a uid, enters if it is a permanent, then its on-play effects run.</summary>
    public void PlayCard(CardDef card) => EnterPlayed(card);

    /// <summary>Draws up to n cards (the turn draw). Stops quietly at an empty library.</summary>
    public void DrawCards(int n) => DrawCore(n, 0);

    /// <summary>Fires every TurnStart / TurnEnd trigger on the board.</summary>
    public void FireTurnEdge(EventKind kind) => Fan(kind, 1);

    // ---- core ----------------------------------------------------------------------------

    private void Drain()
    {
        while (!_capped && _count > 0)
        {
            ref var slot = ref _ring[_head];
            Pending item;
            if (slot.List is null)
            {
                item = slot.Single;
                if (--slot.Repeat <= 0) PopHead();
            }
            else
            {
                var (p, t) = slot.List[slot.Next++];
                item = new Pending
                {
                    Source = p, Trigger = t, On = slot.On, EventAmount = slot.EventAmount,
                    Depth = slot.Depth, Cause = slot.Cause,
                };
                if (slot.Next >= slot.End) PopHead();
            }

            if (!Emit(new TriggerFired(Seq(), item.Source.Uid, item.On, item.Depth))) break;
            _cur = item;
            _hasCur = true;
            foreach (var fx in item.Trigger!.Effects)
            {
                if (_capped) break;
                Apply(item.Source, fx, item.EventAmount);
            }
            _hasCur = false;
        }
    }

    /// <summary>
    /// Flags what went infinite and keeps the finite totals. A capped resolution flags a stat only
    /// when that stat's own total crossed the magnitude ceiling, or it changed during the last tenth
    /// of the resolution's events (a stat touched once early is incidental to the loop). CapReached
    /// carries only stats that became infinite now, so a later cap on an infinite stat flags nothing.
    /// A stat that is infinite after a capped resolution does not take that resolution's delta into
    /// its finite total: the cap size never scores.
    /// </summary>
    private void Close()
    {
        if (_capped)
        {
            var windowStart = _emitted - Math.Max(1, _emitted / 10);
            var damage = _damageTripped || (_damageLast >= 0 && _damageLast >= windowStart);
            var life = _lifeTripped || (_lifeLast >= 0 && _lifeLast >= windowStart);
            var newDamage = damage && _s.DamageInfiniteTurn is null;
            var newLife = life && _s.LifeInfiniteTurn is null;
            if (newDamage) _s.DamageInfiniteTurn = _s.Turn;
            if (newLife) _s.LifeInfiniteTurn = _s.Turn;
            _events.Add(new CapReached(Seq(), newDamage, newLife));
        }

        if (!_capped || _s.DamageInfiniteTurn is null) _s.DamageFinite += _s.Damage - _damage0;
        if (!_capped || _s.LifeInfiniteTurn is null) _s.LifeFinite += _s.Life - _life0;
    }

    private int Seq() => _s.NextSeq++;

    /// <summary>True (and the resolution capped) when n is past the magnitude ceiling.</summary>
    private bool TooBig(Num n)
    {
        if (n.Value.GetBitLength() <= MagnitudeCapBits) return false;
        _capped = true;
        return true;
    }

    private bool DamageTooBig()
    {
        if (!TooBig(_s.Damage)) return false;
        _damageTripped = true;
        return true;
    }

    private bool LifeTooBig()
    {
        if (!TooBig(_s.Life)) return false;
        _lifeTripped = true;
        return true;
    }

    /// <summary>Records an event. False once the cap is hit; the caller then stops.</summary>
    private bool Emit(SimEvent e)
    {
        if (_capped) return false;
        _events.Add(e);
        if (++_emitted >= _cap) _capped = true;
        return true;
    }

    /// <summary>The in-flight trigger as the cause of an event it emits. Empty for seeds and on-play effects.</summary>
    private Cause CurrentCause() => _hasCur && _cur.Trigger is not null
        ? new Cause { Source = _cur.Source, Trigger = _cur.Trigger, On = _cur.On, EventAmount = _cur.EventAmount, IsCopy = _cur.IsCopy }
        : default;

    private int CurrentDepth => _hasCur ? _cur.Depth : 0;

    /// <summary>Enqueues every trigger listening for kind, in board order.</summary>
    private void Fan(EventKind kind, Num amount)
    {
        if (_capped) return;
        var list = _byKind[(int)kind];
        if (list.Count == 0) return;
        // End is fixed now: a permanent entering later was not on the board when the event happened.
        Push(new Slot
        {
            List = list, Next = 0, End = list.Count, On = kind, EventAmount = amount,
            Depth = CurrentDepth + 1, Cause = CurrentCause(),
        });
    }

    /// <summary>Queues a single copied trigger, folding it into the tail slot when that holds the same copy.</summary>
    private void PushCopy(in Pending p)
    {
        if (_count > 0)
        {
            ref var tail = ref _ring[(_head + _count - 1) % _ring.Length];
            if (tail.List is null && ReferenceEquals(tail.Single.Source, p.Source) && ReferenceEquals(tail.Single.Trigger, p.Trigger)
                && tail.Single.On == p.On && tail.Single.Depth == p.Depth && tail.Single.EventAmount == p.EventAmount)
            {
                tail.Repeat++;
                return;
            }
        }
        Push(new Slot { Single = p, Repeat = 1 });
    }

    private void Push(in Slot slot)
    {
        if (_count == _ring.Length)
        {
            var bigger = new Slot[_ring.Length * 2];
            for (var i = 0; i < _count; i++) bigger[i] = _ring[(_head + i) % _ring.Length];
            _ring = bigger;
            _head = 0;
        }
        _ring[(_head + _count) % _ring.Length] = slot;
        _count++;
    }

    private void PopHead()
    {
        _ring[_head] = default; // drop references
        _head = (_head + 1) % _ring.Length;
        _count--;
    }

    private void Index(Permanent p)
    {
        if (p.Def.Type == CardType.Engine) _engines.Add(p);
        foreach (var t in p.Def.Triggers) _byKind[(int)t.On].Add((p, t));
    }

    private void AddToBoard(Permanent p)
    {
        _s.Board.Add(p);
        Index(p);
    }
}
