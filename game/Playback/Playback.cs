using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using BigInteger = System.Numerics.BigInteger;
using Godot;
using StonerBone.Core;
using StonerBone.Core.Playback;
using StonerBone.Core.Sim;
using StonerBone.Game.Animation;
using StonerBone.Game.Screens;

namespace StonerBone.Game.Playback;

/// <summary>
/// Animates a resolved event stream: the source card pulses, "+N" rises from it, the HUD counters
/// climb toward their new values, the chain counter counts triggers, and the screen shakes with
/// log10 of the damage. A cap that made a stat infinite gets its own moment, once per stat per run: flash, a big ∞, held ~1.5 s at 1x.
///
/// Pacing: one beat every 120 ms at 1x and 15 ms at Fast. The first DetailLimit steps get a beat
/// each. A long tail is folded so the whole cascade fits in roughly 22 s at 1x and 8 s at Fast;
/// every step's numbers still land in the totals, only the beat count shrinks.
///
/// Work: streams over SyncLimit events are batched on a background Task, so a 1M-event play never
/// costs the main thread more than per-beat bookkeeping. Skip finishes synchronously from the
/// button press, so it ends playback within the frame.
/// </summary>
public partial class CascadePlayback : Control, IPlaybackSink
{
    public const int DetailLimit = 60;
    private const int SyncLimit = 4000;
    private const double NormalInterval = 0.12, FastInterval = 0.015;
    private const double NormalBudget = 22.0, FastBudget = 8.0;
    private const double NormalCapHold = 1.5, FastCapHold = 0.7;
    private const float MaxShake = 12f;
    private const double FastFloatGap = 0.11;
    private double _sinceFloat = FastFloatGap;

    private static readonly Color DamageColor = new("ff7a4d");
    private static readonly Color LifeColor = new("8ef0a0");
    private static readonly Color LossColor = new("ff9fb0");
    private static readonly Color Gold = new("f5d76e");

    private Hud _hud = null!;
    private BoardView _board = null!;
    private Func<string, string> _nameOf = id => id;
    private Action _refreshStatic = () => { };
    private Action<bool> _setHidePending = _ => { };
    private Control _shakeTarget = null!;

    private PlaybackSpeed _speed = PlaybackSpeed.Normal;
    private bool _active;
    private Action? _done;
    private RunState? _final;
    private Task<Prepared>? _prep;
    private Prepared? _p;
    private int _index;
    private double _clock, _capHold, _tail;
    private Num _life, _damage, _shownLife, _shownDamage;
    private long _chain;
    private bool _capShown;

    private float _shakeAmp;
    private Vector2 _shakeBase;
    private bool _shaking;
    // Source pulses advance per frame from fixed slots: at Fast up to four start every frame, and a
    // tween each (with its tweeners and property paths) was a steady stream of garbage.
    private struct PulseSlot
    {
        public Control Tile;
        public float T, Dur;
    }

    private const int PulseSlots = 16;
    private const float PulseScale = 1.14f;
    private static readonly Color PulseColor = new(1.9f, 1.75f, 1.2f);
    private readonly PulseSlot[] _pulses = new PulseSlot[PulseSlots];
    private int _pulseCount;

    private Label _ticker = null!, _inf = null!, _infSub = null!;
    private ColorRect _flash = null!;
    private FloatTextPool _floats = null!;
    private double _capAge;

    // ---- read by the autotest
    public bool IsPlaying => _active;
    public bool IsPreparing => _active && _p == null;
    public bool InCapMoment => _active && _capHold > 0;
    public int StepIndex => _index;
    public int StepCount => _p?.Steps.Count ?? 0;
    public double LastPrepareMs { get; private set; }

    /// <summary>Optional animation sink. Null keeps playback exactly as it was.</summary>
    public ICueSink? Cues { get; set; }

    private const int MaxCuesPerFrame = 4;
    private int _cuesThisFrame;
    private int _pendingTriggers;
    private int _lastTriggerUid = -1;
    private string _lastTriggerCard = "";
    private bool _cancelling, _began;

    public PlaybackSpeed Speed
    {
        get => _speed;
        set
        {
            _speed = value;
            if (Cues != null) Cues.Speed = value;
            if (value == PlaybackSpeed.Skip && _active) Finish();
        }
    }

    /// <summary>Wires the sink to the play screen. Call once, after this node is in the tree.</summary>
    public void Attach(Hud hud, BoardView board, Func<string, string> nameOf, Action refreshStatic, Control shakeTarget, Action<bool> setHidePending)
    {
        _setHidePending = setHidePending;
        _hud = hud;
        _board = board;
        _nameOf = nameOf;
        _refreshStatic = refreshStatic;
        _shakeTarget = shakeTarget;
    }

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        AnchorLeft = 0; AnchorTop = 0; AnchorRight = 1; AnchorBottom = 1;
        OffsetLeft = OffsetTop = OffsetRight = OffsetBottom = 0;
        ZIndex = 250;

        _ticker = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _ticker.AddThemeFontSizeOverride("font_size", 40);
        _ticker.AddThemeColorOverride("font_color", Gold);
        _ticker.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0));
        _ticker.AddThemeConstantOverride("outline_size", 8);
        AddChild(_ticker);
        _ticker.AnchorLeft = 0; _ticker.AnchorRight = 1;
        _ticker.OffsetLeft = 0; _ticker.OffsetRight = 0; _ticker.OffsetTop = 100; _ticker.OffsetBottom = 156;

        _floats = new FloatTextPool(this, 48);

        _flash = new ColorRect { Color = new Color(1, 1, 1, 0), MouseFilter = MouseFilterEnum.Ignore, Visible = false };
        AddChild(_flash);
        _flash.AnchorRight = 1; _flash.AnchorBottom = 1;

        _inf = new Label
        {
            Text = "\u221e",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
        };
        _inf.AddThemeFontSizeOverride("font_size", 360);
        _inf.AddThemeColorOverride("font_color", Gold);
        _inf.AddThemeColorOverride("font_outline_color", new Color("3a2400"));
        _inf.AddThemeConstantOverride("outline_size", 24);
        AddChild(_inf);

        _infSub = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
        };
        _infSub.AddThemeFontSizeOverride("font_size", 64);
        _infSub.AddThemeColorOverride("font_color", new Color("fff4c8"));
        _infSub.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0));
        _infSub.AddThemeConstantOverride("outline_size", 12);
        AddChild(_infSub);

        // Draw every big glyph once, nearly invisible, so the first cascade does not pay to rasterize them.
        const string glyphs = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+-.,'\u00d7 ";
        _ticker.Text = glyphs;
        _infSub.Text = glyphs;
        _floats.Spawn(glyphs, DamageColor, 48, new Vector2(-2000, -2000));
        _inf.Visible = _infSub.Visible = _ticker.Visible = true;
        _inf.Modulate = _infSub.Modulate = _ticker.Modulate = new Color(1, 1, 1, 0.01f);
        _warmFrames = 3;
    }

    private int _warmFrames;

    // ------------------------------------------------------------------ IPlaybackSink

    public void Play(IReadOnlyList<SimEvent> events, RunState finalState, Action done)
    {
        var t0 = Stopwatch.GetTimestamp();
        try { Start(events, finalState, done); }
        finally { LastPlayCallMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds; FrameProbe.PlayCall += LastPlayCallMs; }
    }

    private void Start(IReadOnlyList<SimEvent> events, RunState finalState, Action done)
    {
        if (_active) Finish();
        _active = true;
        _done = done;
        _final = finalState;
        _p = null;
        _prep = null;
        _capShown = false;
        _capHold = 0;
        _tail = 0;

        // Board and hand jump to the final layout so new permanents are there to pulse.
        // New tiles wait hidden for the cue that brings them in; Finish reveals any left over.
        _setHidePending(_speed != PlaybackSpeed.Skip && events.Count > 0);
        try { _refreshStatic(); }
        finally { _setHidePending(false); }

        if (_speed == PlaybackSpeed.Skip || events.Count == 0)
        {
            Finish();
            return;
        }

        // Built here on the main thread: permanents from earlier plays are not in this stream.
        var known = new Dictionary<int, string>(finalState.Board.Count);
        foreach (var perm in finalState.Board) known[perm.Uid] = perm.Def.Id;

        if (events.Count <= SyncLimit)
        {
            _p = Prepare(events, known);
            Begin();
        }
        else
        {
            _ticker.Text = "Resolving...";
            _ticker.Modulate = Colors.White;
            _ticker.Visible = true;
            _prep = Task.Run(() => Prepare(events, known));
        }
    }

    public void Cancel()
    {
        if (_active)
        {
            _done = null;
            _cancelling = true;
            Finish();
            _cancelling = false;
        }
        Cues?.Reset();
    }

    // ------------------------------------------------------------------ preparation (any thread)

    private sealed class Prepared
    {
        public List<PlaybackStep> Steps = null!;
        public long[] Chain = null!;   // cumulative TriggerFired count after each step
        public Num LifeStart, DamageStart;
        public bool LifeSeen, DamageSeen, CapDamage, CapLife;
        public double Ms;
        // Running life and damage deltas before step b * SumBlock, built off the main thread. A
        // folded beat can cover a thousand steps, and adding a thousand big Nums on the main thread
        // made a megabyte of garbage a frame; with these a beat adds at most two partial blocks.
        public Num[] CumLife = null!, CumDamage = null!;

        /// <summary>Sum of life (or damage) deltas over steps [from, to).</summary>
        public Num Sum(int from, int to, bool life)
        {
            if (to - from <= 2 * SumBlock) return Partial(from, to, life);
            return Cum(to, life) - Cum(from, life);
        }

        private Num Cum(int i, bool life)
        {
            var b = i / SumBlock;
            return (life ? CumLife : CumDamage)[b] + Partial(b * SumBlock, i, life);
        }

        private Num Partial(int from, int to, bool life)
        {
            var s = Num.Zero;
            for (var i = from; i < to; i++)
            {
                var d = life ? Steps[i].LifeDelta : Steps[i].DamageDelta;
                if (d != Num.Zero) s += d;
            }
            return s;
        }
    }

    private const int SumBlock = 64;

    private static Prepared Prepare(IReadOnlyList<SimEvent> events, IReadOnlyDictionary<int, string> known)
    {
        var sw = Stopwatch.StartNew();
        var p = new Prepared { Steps = PlaybackBatcher.Batch(events, DetailLimit, known) };
        p.Chain = new long[p.Steps.Count];
        var e = 0;
        long chain = 0;
        for (var i = 0; i < p.Steps.Count; i++)
        {
            for (var k = 0; k < p.Steps[i].Count && e < events.Count; k++, e++)
            {
                switch (events[e])
                {
                    case TriggerFired: chain++; break;
                    case LifeChanged l when !p.LifeSeen: p.LifeSeen = true; p.LifeStart = l.NewLife - l.Delta; break;
                    case DamageDone d when !p.DamageSeen: p.DamageSeen = true; p.DamageStart = d.NewTotal - d.Amount; break;
                    case CapReached c: p.CapDamage |= c.DamageInfinite; p.CapLife |= c.LifeInfinite; break;
                }
            }
            p.Chain[i] = chain;
        }
        var blocks = p.Steps.Count / SumBlock + 1;
        p.CumLife = new Num[blocks];
        p.CumDamage = new Num[blocks];
        Num life = Num.Zero, damage = Num.Zero;
        for (var i = 0; i < p.Steps.Count; i++)
        {
            if (i % SumBlock == 0) { p.CumLife[i / SumBlock] = life; p.CumDamage[i / SumBlock] = damage; }
            if (p.Steps[i].LifeDelta != Num.Zero) life += p.Steps[i].LifeDelta;
            if (p.Steps[i].DamageDelta != Num.Zero) damage += p.Steps[i].DamageDelta;
        }
        if (p.Steps.Count % SumBlock == 0) { p.CumLife[blocks - 1] = life; p.CumDamage[blocks - 1] = damage; }
        p.Ms = sw.Elapsed.TotalMilliseconds;
        return p;
    }

    // ------------------------------------------------------------------ playback

    private void Begin()
    {
        var p = _p!;
        LastPrepareMs = p.Ms;
        _life = _shownLife = p.LifeSeen ? p.LifeStart : _final!.Life;
        _damage = _shownDamage = p.DamageSeen ? p.DamageStart : _final!.Damage;
        _chain = 0;
        _index = 0;
        _clock = Interval; // first beat fires on the next frame
        _ticker.Text = "";
        _ticker.Modulate = Colors.White;
        _ticker.Visible = true;
        _pendingTriggers = 0;
        _lastTriggerUid = -1;
        _lastTriggerCard = "";
        _cuesThisFrame = 0;
        if (Cues != null) { _began = true; Cues.Speed = _speed; Cues.Cue(new BeginCue(p.Steps.Count)); }
        PushHud();
    }

    private double Interval => _speed == PlaybackSpeed.Normal ? NormalInterval : FastInterval;

    private int StepsPerBeat()
    {
        if (_index < DetailLimit) return 1;
        var budget = _speed == PlaybackSpeed.Normal ? NormalBudget : FastBudget;
        var beats = Math.Max(1.0, budget / Interval - DetailLimit);
        var rest = Math.Max(0, _p!.Steps.Count - DetailLimit);
        return Math.Max(1, (int)Math.Ceiling(rest / beats));
    }

    /// <summary>Main-thread time the last _Process took, for the autotest's frame budget check.</summary>
    public double LastTickMs { get; private set; }

    /// <summary>Main-thread time the last Play call took (it lays out board and hand).</summary>
    public double LastPlayCallMs { get; private set; }

    public override void _Process(double delta)
    {
        var t0 = Stopwatch.GetTimestamp();
        Tick(delta);
        LastTickMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
    }

    private void Tick(double delta)
    {
        if (_warmFrames > 0 && --_warmFrames == 0 && !_active)
        {
            _inf.Visible = _infSub.Visible = _ticker.Visible = false;
            _inf.Modulate = _infSub.Modulate = _ticker.Modulate = Colors.White;
            _floats.StopAll();
        }
        UpdateShake(delta);
        if (_pulseCount > 0) UpdatePulses((float)delta);
        _sinceFloat += delta;
        _cuesThisFrame = 0;
        if (!_active) return;

        if (_p == null)
        {
            if (_prep == null || !_prep.IsCompleted) return;
            if (_prep.IsFaulted) { GD.PushError("Playback batching failed: " + _prep.Exception?.GetBaseException().Message); Finish(); return; }
            _p = _prep.Result;
            _prep = null;
            Begin();
        }

        if (_capHold > 0)
        {
            _capHold -= delta;
            AnimateCap(delta);
            if (_capHold <= 0) HideCap();
        }
        else if (_index < _p.Steps.Count)
        {
            _clock += delta;
            var interval = Interval;
            Beat? last = null;
            var beats = 0;
            while (_clock >= interval && _index < _p.Steps.Count && _capHold <= 0)
            {
                _clock -= interval;
                var b = ConsumeBeat();
                beats++;
                // Pulse every source this frame (bounded) but only float text for the biggest beat.
                if (beats <= 4) Pulse(b.CardId);
                if (last == null || b.Weight >= last.Value.Weight) last = b;
            }
            if (_clock > interval) _clock = interval; // a long frame does not queue a burst
            if (last is Beat show) Show(show);
        }
        else
        {
            _tail += delta;
            if (_tail >= (_speed == PlaybackSpeed.Normal ? 0.35 : 0.12)) { Finish(); return; }
        }

        TweenHud(delta);
    }

    private struct Beat
    {
        public string CardId;
        public string? Label;
        public int Count, TopCount;
        public bool SameSource;
        public Num Life, Damage;
        public double Weight;
    }

    private Beat ConsumeBeat()
    {
        var steps = _p!.Steps;
        var first = steps[_index];
        if (first.IsCap)
        {
            _index++;
            StartCap();
            return new Beat { CardId = "", Label = "INFINITE", Weight = double.MaxValue };
        }

        var k = StepsPerBeat();
        var start = _index;
        var count = 0;
        var top = first;
        var sameSource = true;
        var n = 0;
        while (n < k && _index < steps.Count && !steps[_index].IsCap)
        {
            var s = steps[_index];
            count += s.Count;
            if (s.SourceUid != first.SourceUid) sameSource = false;
            if (s.DamageDelta > top.DamageDelta || (top.DamageDelta == Num.Zero && s.LifeDelta > top.LifeDelta)) top = s;
            if (Cues != null) EmitCue(s);
            _index++;
            n++;
        }
        var life = _p.Sum(start, _index, true);
        var damage = _p.Sum(start, _index, false);
        _life += life;
        _damage += damage;
        _chain = _p.Chain[_index - 1];

        // The label is formatted in Show, for the one beat a frame that is shown.
        return new Beat { CardId = top.CardId, Count = count, TopCount = top.Count, SameSource = sameSource, Life = life, Damage = damage, Weight = Log10(damage) + Log10(life) * 0.5 };
    }

    private string LabelFor(in Beat b)
    {
        if (b.Label != null) return b.Label;
        if (b.CardId.Length == 0) return "";
        if (b.SameSource) return b.Count > 1 ? $"{_nameOf(b.CardId)} \u00d7{b.Count:N0}" : _nameOf(b.CardId);
        return b.TopCount > 1 ? $"{_nameOf(b.CardId)} \u00d7{b.TopCount:N0} and more" : $"{_nameOf(b.CardId)} and more";
    }

    /// <summary>
    /// Turns one step into at most one cue. Past the per-frame cap, trigger counts fold into the next
    /// TriggerCue so the totals still add up; other beats past the cap are dropped.
    /// </summary>
    private void EmitCue(PlaybackStep s)
    {
        var sink = Cues!;
        switch (s.Kind)
        {
            case StepKind.Trigger:
                _lastTriggerUid = s.SourceUid;
                _lastTriggerCard = s.CardId;
                if (_cuesThisFrame >= MaxCuesPerFrame) { _pendingTriggers += s.Count; return; }
                _cuesThisFrame++;
                sink.Cue(new TriggerCue(s.CardId, s.Count + _pendingTriggers));
                _pendingTriggers = 0;
                break;
            case StepKind.Stat when s.SourceUid == _lastTriggerUid:
                if (_cuesThisFrame >= MaxCuesPerFrame) return;
                _cuesThisFrame++;
                sink.Cue(new ResolveCue(s.CardId, s.Target, s.LifeDelta, s.DamageDelta, s.Count));
                break;
            case StepKind.Played:
                if (_cuesThisFrame >= MaxCuesPerFrame) return;
                _cuesThisFrame++;
                sink.Cue(new PlayCue(s.CardId));
                break;
            case StepKind.Entered when s.IsToken:
                if (_cuesThisFrame >= MaxCuesPerFrame) return;
                _cuesThisFrame++;
                sink.Cue(new TokenCue(s.CardId, _lastTriggerCard));
                break;
            case StepKind.Drawn:
                if (_cuesThisFrame >= MaxCuesPerFrame) return;
                _cuesThisFrame++;
                sink.Cue(new DrawCue(s.CardId));
                break;
        }
    }

    private static double Log10(Num n) => n.Value.Sign > 0 ? BigInteger.Log10(n.Value) : 0;

    /// <summary>
    /// Num.ToDisplay goes through BigInteger.ToString, which is quadratic in the digit count; past a
    /// cap a running total can be hundreds of thousands of digits and that one call stalls a frame
    /// for seconds. Above 10^300 this reads the exponent from the bit length instead. Same format.
    /// </summary>
    public static string Display(Num n)
    {
        var v = n.Value;
        if (v.IsZero || v.GetBitLength() < 1000) return n.ToDisplay();
        var sign = v.Sign < 0 ? "-" : "";
        var abs = BigInteger.Abs(v);
        // Keep the top 64 bits for the mantissa; the dropped bits only move it by 2^-60.
        var shift = (int)abs.GetBitLength() - 64;
        var top = (double)(abs >> shift);
        var log = Math.Log10(top) + shift * Math.Log10(2);
        var exp = (long)Math.Floor(log);
        var mant = Math.Pow(10, log - exp);
        var hundredths = (long)Math.Floor(mant * 100 + 1e-9);
        if (hundredths >= 1000) { hundredths /= 10; exp++; }
        return $"{sign}{hundredths / 100}.{hundredths % 100:D2}e{exp}";
    }

    private void Show(Beat b)
    {
        if (b.CardId.Length == 0 && b.Label == "INFINITE") return; // the cap moment draws itself

        var label = LabelFor(b);
        if (label.Length > 0)
        {
            _ticker.Text = label;
            _ticker.PivotOffset = _ticker.Size / 2;
            _ticker.Scale = Vector2.One * 1.08f;
        }

        if (b.Damage > Num.Zero)
        {
            var amp = (float)Math.Min(MaxShake, 1.5 + 1.6 * Log10(b.Damage));
            if (_speed != PlaybackSpeed.Normal) amp *= 0.45f;
            Shake(amp);
        }

        // At Fast a beat lands every frame; a float per beat piles up into an unreadable smear, so
        // floats are rationed while the pulse, ticker, shake and counters still move every beat.
        if (_speed != PlaybackSpeed.Normal && _sinceFloat < FastFloatGap) return;
        _sinceFloat = 0;

        // Scatter so back-to-back floats from one card do not stack into an unreadable smear.
        var at = Origin(b.CardId) + new Vector2((GD.Randf() - 0.5f) * 160f, (GD.Randf() - 0.5f) * 50f);
        if (b.Damage > Num.Zero)
            _floats.Spawn("+" + Display(b.Damage), DamageColor, 34 + (int)Math.Min(30, Log10(b.Damage) * 3), at + new Vector2(0, -10));
        if (b.Life != Num.Zero)
        {
            var text = b.Life > Num.Zero ? "+" + Display(b.Life) : Display(b.Life);
            var size = 30 + (int)Math.Min(24, Log10(b.Life > Num.Zero ? b.Life : Num.Zero - b.Life) * 3);
            _floats.Spawn(text, b.Life > Num.Zero ? LifeColor : LossColor, size, at + new Vector2(0, b.Damage > Num.Zero ? 44 : 0));
        }
    }

    /// <summary>Overlay-local point to launch float text from: the source tile, or the board's middle.</summary>
    private Vector2 Origin(string cardId)
    {
        var board = _board.GetGlobalRect();
        var tile = cardId.Length > 0 ? _board.TileFor(cardId) : null;
        var g = tile != null ? tile.GetGlobalRect().GetCenter() : board.GetCenter();
        // A tile scrolled out of view still launches from inside the board.
        g = new Vector2(Mathf.Clamp(g.X, board.Position.X + 60, board.End.X - 60), Mathf.Clamp(g.Y, board.Position.Y + 60, board.End.Y - 40));
        return g - GetGlobalRect().Position;
    }

    private void Pulse(string cardId)
    {
        if (cardId.Length == 0) return;
        var tile = _board.TileFor(cardId);
        // A tile waiting for its reveal, or mid enter, owns its own alpha and scale.
        if (tile == null || !_board.IsSettled(cardId)) return;
        // Restart the tile's own slot, else a free one, else the one closest to done.
        var slot = -1;
        for (var i = 0; i < _pulseCount; i++)
        {
            if (_pulses[i].Tile == tile) { slot = i; break; }
            if (slot < 0 || _pulses[i].T / _pulses[i].Dur > _pulses[slot].T / _pulses[slot].Dur) slot = i;
        }
        if ((slot < 0 || _pulses[slot].Tile != tile) && _pulseCount < PulseSlots) slot = _pulseCount++;
        else if (_pulses[slot].Tile != tile) EndPulse(ref _pulses[slot]);
        tile.PivotOffset = tile.Size / 2;
        tile.Scale = Vector2.One * PulseScale;
        tile.Modulate = PulseColor;
        _pulses[slot] = new PulseSlot { Tile = tile, Dur = _speed == PlaybackSpeed.Normal ? 0.22f : 0.12f };
    }

    private void UpdatePulses(float dt)
    {
        for (var i = 0; i < _pulseCount; i++)
        {
            ref var p = ref _pulses[i];
            if (!IsInstanceValid(p.Tile)) p.T = p.Dur;
            else p.T += dt;
            var k = Math.Min(1f, p.T / p.Dur);
            if (k < 1f)
            {
                var e = 1f - (1f - k) * (1f - k); // Quad Out, as the tween used
                p.Tile.Scale = Vector2.One * Mathf.Lerp(PulseScale, 1f, e);
                p.Tile.Modulate = PulseColor.Lerp(Colors.White, k);
                continue;
            }
            EndPulse(ref p);
            _pulses[i] = _pulses[--_pulseCount];
            _pulses[_pulseCount] = default;
            i--;
        }
    }

    private static void EndPulse(ref PulseSlot p)
    {
        if (p.Tile != null && IsInstanceValid(p.Tile)) { p.Tile.Scale = Vector2.One; p.Tile.Modulate = Colors.White; }
        p = default;
    }

    private void TweenHud(double delta)
    {
        var q = (int)(1024 * Math.Min(1.0, delta * 6));
        _shownLife = Approach(_shownLife, _life, q);
        _shownDamage = Approach(_shownDamage, _damage, q);
        _ticker.Scale = _ticker.Scale.Lerp(Vector2.One, (float)Math.Min(1.0, delta * 10));
        PushHud();
    }

    private static Num Approach(Num shown, Num target, int q)
    {
        if (target.Value == shown.Value) return shown; // settled: compare before subtracting allocates
        var diff = target.Value - shown.Value;
        var step = diff * q / 1024;
        return step.IsZero ? target : new Num(shown.Value + step);
    }

    private void PushHud()
    {
        var s = _final!;
        var p = _p;
        var hideLife = p != null && p.CapLife && !_capShown;
        var hideDamage = p != null && p.CapDamage && !_capShown;
        var life = s.LifeInfiniteTurn != null && !hideLife ? Hud.Stat(s.Life, s.LifeInfiniteTurn) : Shown(_shownLife, ref _lifeText);
        var damage = s.DamageInfiniteTurn != null && !hideDamage ? Hud.Stat(s.Damage, s.DamageInfiniteTurn) : Shown(_shownDamage, ref _damageText);
        _hud.SetLive(life, damage, _chain);
    }

    // The counters are pushed every frame but settle long before a cascade ends; formatting an
    // unchanged value again only makes garbage.
    private (Num Value, string Text) _lifeText = (Num.Zero, "0"), _damageText = (Num.Zero, "0");

    private static string Shown(Num n, ref (Num Value, string Text) cache)
    {
        if (n.Value != cache.Value.Value) cache = (n, Display(n));
        return cache.Text;
    }

    // ------------------------------------------------------------------ the infinite moment

    private void StartCap()
    {
        _capShown = true;
        _chain = _p!.Chain[_index - 1];
        _capHold = _speed == PlaybackSpeed.Normal ? NormalCapHold : FastCapHold;
        _capAge = 0;
        // A cap step exists only when a stat became infinite in this stream, once per stat per run.
        var dmg = _p.CapDamage;
        var life = _p.CapLife;
        var what = dmg && life ? "Damage and life" : dmg ? "Damage" : "Life";
        _infSub.Text = $"{what} went infinite";
        _ticker.Text = "INFINITE";
        _floats.StopAll(); // the moment gets a clean stage
        _flash.Visible = _inf.Visible = _infSub.Visible = true;
        _flash.Color = new Color(1f, 0.95f, 0.75f, 0.9f);
        LayoutCap();
        Shake(MaxShake);
    }

    private void LayoutCap()
    {
        var size = GetRect().Size;
        _inf.Size = new Vector2(size.X, 420);
        _inf.Position = new Vector2(0, size.Y * 0.5f - 300);
        _inf.PivotOffset = _inf.Size / 2;
        _infSub.Size = new Vector2(size.X, 90);
        _infSub.Position = new Vector2(0, size.Y * 0.5f + 110);
    }

    private void AnimateCap(double delta)
    {
        _capAge += delta;
        var t = (float)_capAge;
        _flash.Color = new Color(1f, 0.95f, 0.75f, Mathf.Max(0f, 0.9f - t * 2.2f));
        // Overshoot in, then a slow breathing glow while held.
        var pop = t < 0.25f ? Mathf.Lerp(0.3f, 1.15f, t / 0.25f) : Mathf.Lerp(1.15f, 1f, Mathf.Min(1f, (t - 0.25f) * 4f));
        _inf.Scale = Vector2.One * (pop + 0.03f * Mathf.Sin(t * 6f));
        var glow = 1f + 0.35f * (0.5f + 0.5f * Mathf.Sin(t * 5f));
        _inf.Modulate = new Color(glow, glow, glow * 0.9f, Mathf.Min(1f, t * 8f));
        _infSub.Modulate = new Color(1, 1, 1, Mathf.Clamp((t - 0.15f) * 4f, 0f, 1f));
    }

    private void HideCap()
    {
        _capHold = 0;
        _flash.Visible = _inf.Visible = _infSub.Visible = false;
    }

    // ------------------------------------------------------------------ shake

    private void Shake(float amp)
    {
        if (_shakeTarget == null) return;
        if (!_shaking) { _shakeBase = _shakeTarget.Position; _shaking = true; }
        _shakeAmp = Math.Max(_shakeAmp, amp);
    }

    private void UpdateShake(double delta)
    {
        if (!_shaking) return;
        _shakeAmp *= (float)Math.Exp(-delta * 10);
        if (_shakeAmp < 0.25f) { StopShake(); return; }
        var a = GD.Randf() * Mathf.Tau;
        _shakeTarget.Position = _shakeBase + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * _shakeAmp;
    }

    private void StopShake()
    {
        if (_shaking) _shakeTarget.Position = _shakeBase;
        _shaking = false;
        _shakeAmp = 0;
    }

    // ------------------------------------------------------------------ end

    private void Finish()
    {
        if (!_active) return;
        _active = false;
        _prep = null; // a batch still running is simply dropped
        var totalTriggers = _p is { Chain.Length: > 0 } pp ? pp.Chain[^1] : 0L;
        _p = null;
        var began = _began;
        _began = false;
        HideCap();
        _floats.StopAll();
        _ticker.Visible = false;
        StopShake();
        for (var i = 0; i < _pulseCount; i++) EndPulse(ref _pulses[i]);
        _pulseCount = 0;
        // Without an EndCue nothing else reveals tiles a cancelled or never-begun playback hid.
        if (!began || _cancelling || Cues == null) _board.RevealAll();
        var done = _done;
        _done = null;
        // Only after a BeginCue, so the sink never sees an End with no Begin. A throwing sink must
        // not strand the screen without its done callback.
        try
        {
            if (began && Cues != null && !_cancelling) Cues.Cue(new EndCue(_speed == PlaybackSpeed.Skip, totalTriggers));
        }
        finally
        {
            done?.Invoke();
        }
    }
}
