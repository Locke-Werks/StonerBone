using System.Numerics;
using StonerBone.Core.Cards;

namespace StonerBone.Core.Sim;

public sealed partial class Resolver
{
    /// <summary>Upper bound on tokens one effect can create, so a huge amount cannot flood the board.</summary>
    public const int MaxTokensPerEffect = 1000;

    /// <summary>A CreateToken that would push the board past this many permanents creates nothing.</summary>
    public const int MaxBoardForTokens = 512;

    private void EnterPlayed(CardDef card)
    {
        var p = new Permanent { Uid = _s.NextUid++, Def = card };
        var onBoard = card.Type != CardType.Spark;
        if (onBoard) AddToBoard(p);

        if (!Emit(new CardPlayed(Seq(), p.Uid, card.Id))) return;
        Fan(EventKind.Played, 1);
        if (onBoard)
        {
            if (!Emit(new CardEntered(Seq(), p.Uid, card.Id))) return;
            Fan(EventKind.Entered, 1);
        }

        if (card.OnPlay.Count == 0) return;
        // On-play effects run now, as their own context: events they emit are caused by no trigger,
        // so a CopyTrigger among them has nothing to copy.
        var (prev, prevHas) = (_cur, _hasCur);
        _cur = new Pending { Source = p, Depth = CurrentDepth };
        _hasCur = true;
        foreach (var fx in card.OnPlay)
        {
            if (_capped) break;
            Apply(p, fx, 0);
        }
        (_cur, _hasCur) = (prev, prevHas);
    }

    private Num Amount(Permanent src, EffectDef fx, Num eventAmount)
    {
        var a = (fx.AmountFromEvent ? eventAmount : fx.Amount) + src.Bonus;
        if (_pendingDoubles > 0)
        {
            // Any shift past the ceiling trips it anyway; bounding it keeps a runaway count from allocating gigabits.
            a = new Num(a.Value << Math.Min(_pendingDoubles, (int)MagnitudeCapBits + 1));
            _pendingDoubles = 0;
        }
        return a;
    }

    private void Apply(Permanent src, EffectDef fx, Num eventAmount)
    {
        switch (fx.Kind)
        {
            case EffectKind.GainLife:
            {
                var a = Amount(src, fx, eventAmount);
                if (a <= 0) return;
                _s.Life += a;
                _lifeChanged = true;
                Credit(_s.LifeByCard, src, a);
                if (Emit(new LifeChanged(Seq(), src.Uid, a, _s.Life)) && !TooBig(_s.Life)) Fan(EventKind.LifeGained, a);
                return;
            }
            case EffectKind.DealDamage:
            {
                var a = Amount(src, fx, eventAmount);
                if (a <= 0) return;
                _s.Damage += a;
                _damageChanged = true;
                Credit(_s.DamageByCard, src, a);
                if (Emit(new DamageDone(Seq(), src.Uid, a, _s.Damage)) && !TooBig(_s.Damage)) Fan(EventKind.DamageDealt, a);
                return;
            }
            case EffectKind.PayLife:
            {
                var a = Amount(src, fx, eventAmount);
                if (a < 0) a = 0; // a negative payment is not a gain
                var after = _s.Life - a;
                if (after < 1) after = 1; // life never drops below 1
                var delta = after - _s.Life;
                if (delta == 0) return;
                _s.Life = after;
                _lifeChanged = true;
                Emit(new LifeChanged(Seq(), src.Uid, delta, _s.Life));
                return;
            }
            case EffectKind.Draw:
                DrawCore(ToCount(Amount(src, fx, eventAmount), _s.Library.Count), src.Uid);
                return;
            case EffectKind.Dig:
                Dig(ToCount(Amount(src, fx, eventAmount), _s.Library.Count));
                return;
            case EffectKind.ProduceCharge:
            {
                var a = Amount(src, fx, eventAmount);
                if (a <= 0) return;
                var sum = (BigInteger)_s.Charge + a.Value;
                _s.Charge = sum >= int.MaxValue ? int.MaxValue : (int)sum;
                if (Emit(new ChargeChanged(Seq(), _s.Charge, src.Uid))) Fan(EventKind.ChargeProduced, a);
                return;
            }
            case EffectKind.CopyTrigger:
            {
                // Re-enqueue the trigger that caused the current one, once. A copy is never copied
                // again, otherwise any copier listening to its own target's output loops forever.
                if (!_hasCur) return;
                var c = _cur.Cause;
                if (c.Trigger is null || c.IsCopy) return;
                PushCopy(new Pending
                {
                    Source = c.Source!, Trigger = c.Trigger, On = c.On, EventAmount = c.EventAmount,
                    Depth = _cur.Depth + 1, IsCopy = true,
                });
                return;
            }
            case EffectKind.DoubleNext:
                _pendingDoubles++;
                return;
            case EffectKind.CreateToken:
            {
                if (fx.TokenId is null || !_s.TokenDefs.TryGetValue(fx.TokenId, out var def)) return;
                var n = ToCount(Amount(src, fx, eventAmount), MaxTokensPerEffect);
                if (_s.Board.Count + n > MaxBoardForTokens) return;
                for (var i = 0; i < n && !_capped; i++)
                {
                    var t = new Permanent { Uid = _s.NextUid++, Def = def };
                    AddToBoard(t);
                    if (Emit(new CardEntered(Seq(), t.Uid, def.Id))) Fan(EventKind.Entered, 1);
                }
                return;
            }
            case EffectKind.GrowSelf:
            {
                var a = Amount(src, fx, eventAmount);
                foreach (var p in Targeting.Permanents(fx.Target, src, _engines, _rng))
                {
                    p.Bonus += a;
                    if (TooBig(p.Bonus)) return;
                }
                return;
            }
        }
    }

    private void DrawCore(int n, int sourceUid)
    {
        for (var i = 0; i < n && _s.Library.Count > 0 && !_capped; i++)
        {
            var card = _s.Library[^1];
            _s.Library.RemoveAt(_s.Library.Count - 1);
            _s.Hand.Add(card);
            if (Emit(new CardDrawn(Seq(), card.Id, sourceUid))) Fan(EventKind.CardDrawn, 1);
        }
    }

    /// <summary>Looks at the top n cards and plays the first non-Well among them for free.</summary>
    private void Dig(int n)
    {
        for (var i = 0; i < n; i++)
        {
            var idx = _s.Library.Count - 1 - i;
            var card = _s.Library[idx];
            if (card.Type == CardType.Well) continue;
            _s.Library.RemoveAt(idx);
            EnterPlayed(card);
            return;
        }
    }

    private static int ToCount(Num a, int max) =>
        a.Value <= 0 ? 0 : a.Value >= max ? max : (int)a.Value;

    private static void Credit(Dictionary<string, Num> by, Permanent src, Num a)
    {
        ref var v = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(by, src.Def.Id, out _);
        v += a;
    }
}
