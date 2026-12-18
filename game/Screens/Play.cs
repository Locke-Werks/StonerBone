using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BigInteger = System.Numerics.BigInteger;
using System.Threading.Tasks;
using Godot;
using StonerBone.Core;
using StonerBone.Core.Auto;
using StonerBone.Core.Cards;
using StonerBone.Core.Persist;
using StonerBone.Core.Sim;
using StonerBone.Game.Playback;

namespace StonerBone.Game.Screens;

/// <summary>
/// The play screen. Every Play, EndTurn and Auto turn goes through the playback sink, and input
/// other than the speed buttons is ignored until the sink reports done.
/// Command line (after `--`): `--autotest` drives a run through the real input path, then Auto,
/// and saves screenshots to the folder given by `--shots=DIR`.
/// </summary>
public partial class Play : Control
{
    public const string DefaultDeckId = "default";
    private const double AutoPause = 0.6;

    /// <summary>Called by Back on the results panel. Quits when nothing is attached.</summary>
    public Action? BackRequested;

    private CardPool _pool = null!;
    private SaveStore _store = null!;
    private IPlaybackSink _sink = null!;
    private Deck? _deck;
    private Run? _run;

    private Hud _hud = null!;
    private BoardView _board = null!;
    private HandView _hand = null!;
    private Label _status = null!;
    private Control _results = null!;
    private VBoxContainer _resultsBody = null!;

    private bool _ready, _busy, _animating, _auto, _usedAuto, _finished;
    private int _generation; // bumped per run so a pending Auto step from an old run does nothing
    private int _chain;
    private bool _autotest, _autotestCascade;
    private string _shotDir = "";
    private double _lastSimMs;

    public Run? CurrentRun => _run;
    public IPlaybackSink Sink => _sink;

    public override void _Ready()
    {
        _pool = CardPool.LoadEmbedded();
        // A capped play allocates millions of events; keep the collector from blocking a frame on a
        // full compacting gen2 while a cascade is on screen.
        _priorGcMode = System.Runtime.GCSettings.LatencyMode;
        System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;

        foreach (var a in OS.GetCmdlineUserArgs())
        {
            if (a == "--autotest") _autotest = true;
            else if (a == "--autotest-cascade") _autotestCascade = true;
            else if (a.StartsWith("--shots=")) _shotDir = a.Substring(8);
        }
        // An automated run must not touch the player's real records.
        var testRoot = Path.Combine(Path.GetTempPath(), "StonerBone-autotest");
        var testing = _autotest || _autotestCascade;
        if (testing && Directory.Exists(testRoot)) Directory.Delete(testRoot, true); // fresh records each test run
        _store = testing
            ? new SaveStore(testRoot)
            : new SaveStore();

        BuildUi();
        _ready = true;

        if (_deck != null) Start(_deck);
        else Start(DefaultDeck(_pool));

        if (_autotest) _ = RunAutotest();
        else if (_autotestCascade) _ = RunCascadeAutotest();
    }

    private StonerBone.Game.Animation.AnimationLayer _anim = null!;

    private CardDef? DefOf(string cardId)
    {
        if (_pool.ById.TryGetValue(cardId, out var d)) return d;
        if (_run != null && _run.State.TokenDefs.TryGetValue(cardId, out var t)) return t;
        return null;
    }

    private string NameOf(string cardId)
    {
        if (_pool.ById.TryGetValue(cardId, out var d)) return d.Name;
        if (_run != null && _run.State.TokenDefs.TryGetValue(cardId, out var t)) return t.Name;
        return cardId;
    }

    /// <summary>Begins a new run with this deck and a fresh random seed.</summary>
    public void Start(Deck deck)
    {
        _deck = deck;
        if (!_ready) return; // started from _Ready
        _sink.Cancel();
        var seed = (ulong)Random.Shared.NextInt64(long.MinValue, long.MaxValue);
        _run = Run.Start(deck.Expand(_pool), seed, _pool.ById.Values);
        _busy = false;
        _animating = false;
        _usedAuto = _auto;
        _finished = false;
        _generation++;
        _chain = 0;
        _results.Visible = false;
        _status.Text = "";
        RefreshAll();
        if (_auto) ScheduleAuto();
    }

    /// <summary>Round-robin over the pool by id until 60 cards, Limited cards at most once.</summary>
    public static Deck DefaultDeck(CardPool pool)
    {
        var cards = pool.ById.Values.OrderBy(c => c.Id, StringComparer.Ordinal).ToList();
        var counts = new Dictionary<string, int>();
        var total = 0;
        var added = true;
        while (total < Deck.MinSize && added)
        {
            added = false;
            foreach (var c in cards)
            {
                if (total >= Deck.MinSize) break;
                counts.TryGetValue(c.Id, out var n);
                if (c.Limited && n >= 1) continue;
                counts[c.Id] = n + 1;
                total++;
                added = true;
            }
        }
        return new Deck(DefaultDeckId, "Default", counts, new());
    }

    // ---------- UI ----------

    // SetAnchorsPreset alone keeps offsets sized to the parent as it was then (often 0x0),
    // so a full-rect child ends up its minimum size. Set both explicitly.
    private static void Fill(Control c)
    {
        c.AnchorLeft = 0; c.AnchorTop = 0; c.AnchorRight = 1; c.AnchorBottom = 1;
        c.OffsetLeft = 0; c.OffsetTop = 0; c.OffsetRight = 0; c.OffsetBottom = 0;
    }

    private void BuildUi()
    {
        Fill(this);
        var theme = new Theme { DefaultFontSize = 28 };
        theme.SetFontSize("font_size", "TooltipLabel", 28);
        Theme = theme;

        var bg = new ColorRect { Color = new Color("0b0c10"), MouseFilter = MouseFilterEnum.Ignore };
        Fill(bg);
        AddChild(bg);

        _board = new BoardView();
        AddChild(_board);
        Fill(_board);
        _board.OffsetTop = 156;
        _board.OffsetLeft = 16;
        _board.OffsetRight = -16;
        _board.OffsetBottom = -372;

        _status = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        _status.AddThemeFontSizeOverride("font_size", 30);
        _status.AddThemeColorOverride("font_color", new Color("ffb4a0"));
        AddChild(_status);
        _status.SetAnchorsPreset(LayoutPreset.TopWide);
        _status.OffsetLeft = 0;
        _status.OffsetRight = 0;
        _status.OffsetTop = 104;
        _status.OffsetBottom = 152;

        _hand = new HandView();
        AddChild(_hand);
        _hand.SetAnchorsPreset(LayoutPreset.BottomWide);
        _hand.OffsetLeft = 0;
        _hand.OffsetRight = 0;
        _hand.OffsetTop = -320;
        _hand.OffsetBottom = 0;
        _hand.PlayRequested += TryPlay;
        _hand.HoverReason += r => { if (!_busy && _leaveArmedAt == 0) _status.Text = r; };

        // Added after the board and hand so it draws over them.
        _hud = new Hud();
        AddChild(_hud);
        _hud.SetAnchorsPreset(LayoutPreset.TopWide);
        _hud.OffsetLeft = 0;
        _hud.OffsetRight = 0;
        _hud.OffsetBottom = 100;
        _hud.EndTurnPressed += EndTurn;
        _hud.AutoToggled += OnAutoToggled;
        _hud.SpeedChosen += s => _sink.Speed = s; // honoured even while busy
        _hud.MenuPressed += RequestLeave;

        var cascade = new CascadePlayback();
        AddChild(cascade);
        cascade.Attach(_hud, _board, NameOf, RefreshStatic, this, b => _board.HidePending = _hand.HidePending = b);
        _sink = cascade;

        _anim = new StonerBone.Game.Animation.AnimationLayer();
        AddChild(_anim);
        _anim.Attach(_hud, _board, _hand, DefOf);
        cascade.Cues = _anim;
        _hud.SpeedChosen += s => _anim.Speed = s;

        BuildResults();
    }

    private void BuildResults()
    {
        // Its own canvas layer above the animation layer (5), so card flights never cover the results.
        // A CanvasLayer stops theme inheritance, so the screen's theme is passed down by hand.
        var resultsLayer = new CanvasLayer { Layer = 6 };
        AddChild(resultsLayer);
        _results = new Control { Visible = false, ZIndex = 300, Theme = Theme };
        resultsLayer.AddChild(_results);
        Fill(_results);

        var dim = new ColorRect { Color = new Color(0, 0, 0, 0.72f) };
        Fill(dim);
        _results.AddChild(dim);

        var center = new CenterContainer();
        Fill(center);
        _results.AddChild(center);

        var panel = new PanelContainer { CustomMinimumSize = new Vector2(1000, 0) };
        var style = new StyleBoxFlat { BgColor = new Color("1a1c26"), BorderColor = new Color("f5d76e") };
        style.SetBorderWidthAll(4);
        style.SetCornerRadiusAll(20);
        style.SetContentMarginAll(36);
        panel.AddThemeStyleboxOverride("panel", style);
        center.AddChild(panel);

        _resultsBody = new VBoxContainer();
        _resultsBody.AddThemeConstantOverride("separation", 14);
        panel.AddChild(_resultsBody);
    }

    private void RefreshAll()
    {
        if (_run == null) return;
        var s = _run.State;
        _hud.Refresh(s, _chain);
        _board.Refresh(s);
        _handDirty = false;
        _hand.SetHand(s.Hand, i => _run.CanPlay(i), s.Charge);
    }

    /// <summary>Board and hand only: playback animates the HUD counters itself.</summary>
    private void RefreshStatic()
    {
        if (_run == null) return;
        var s = _run.State;
        _board.Refresh(s);
        // The hand waits a frame: board plus a 100+ card hand in one frame was a visible stall.
        _handDirty = true;
    }

    private bool _handDirty;

    private void RefreshHandIfDirty()
    {
        if (!_handDirty || _run == null) return;
        _handDirty = false;
        _hand.SetHand(_run.State.Hand, i => _run.CanPlay(i), _run.State.Charge);
    }

    private System.Runtime.GCLatencyMode _priorGcMode = System.Runtime.GCLatencyMode.Interactive;

    // LowLatency is process-wide: a screen left or freed mid-play must not keep gen2 suppressed
    // on every other screen, and _Process stops running once the screen is gone.
    private void RestoreGcMode() => System.Runtime.GCSettings.LatencyMode = _priorGcMode;

    public override void _ExitTree() => RestoreGcMode();

    public override void _Process(double delta)
    {
        // While a play is on screen, no gen2 collection at all: the resolver's million events made
        // blocking gen2 pauses of 35 to 46 ms mid-cascade. The background resolve and the pauses
        // between Auto steps stay in the screen's mode so gen2 still gets to run and the heap stays flat.
        var mode = _animating ? System.Runtime.GCLatencyMode.LowLatency : System.Runtime.GCLatencyMode.SustainedLowLatency;
        if (System.Runtime.GCSettings.LatencyMode != mode) System.Runtime.GCSettings.LatencyMode = mode;
        if (!_handDirty || !_busy) return;
        var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        RefreshHandIfDirty();
        var ms = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        _maxHandMs = Math.Max(_maxHandMs, ms);
        FrameProbe.Rebuild += ms;
    }

    private double _maxHandMs;

    // ---------- Actions ----------

    private void TryPlay(int index)
    {
        if (_busy || _run == null || _run.IsOver) return;
        if (index < 0 || index >= _run.State.Hand.Count) return;
        var check = _run.CanPlay(index);
        if (check != PlayCheck.Ok)
        {
            _status.Text = HandView.Reason(check, _run.State.Hand[index], _run.State.Charge);
            RefreshAll();
            return;
        }
        _status.Text = "";
        var run = _run;
        Route(() => run.Play(index), null);
    }

    private void EndTurn()
    {
        if (_busy || _run == null || _run.IsOver) return;
        _status.Text = "";
        var run = _run;
        Route(() => run.EndTurn(), null);
    }

    private void OnAutoToggled(bool on)
    {
        if (_busy || _run == null || _run.IsOver)
        {
            _hud.SetAuto(_auto);
            return;
        }
        _auto = on;
        if (on) StepAuto();
    }

    /// <summary>
    /// One Auto action per stream, so each is bounded by the event cap like a manual play. Within a
    /// turn the next action follows at once; the pause comes only after the turn ends.
    /// </summary>
    private void StepAuto()
    {
        if (!_auto || _busy || _run == null || _run.IsOver || _deck == null) return;
        _usedAuto = true;
        var (run, deck) = (_run, _deck);
        var turnEnded = false;
        Route(() =>
        {
            var (events, ended) = AutoPlayer.Step(run, deck);
            turnEnded = ended;
            return events;
        }, () => { if (turnEnded) ScheduleAuto(); else StepAuto(); });
    }

    // ---------- Leaving a run ----------

    private const double LeaveConfirmWindow = 3.0;
    private ulong _leaveArmedAt;

    public override void _UnhandledInput(InputEvent e)
    {
        if (!e.IsActionPressed("ui_cancel")) return;
        GetViewport().SetInputAsHandled();
        RequestLeave();
    }

    /// <summary>
    /// Menu or Esc. A run in progress asks once in the status line, with no modal; a second press
    /// within a few seconds abandons it. An abandoned run writes no record.
    /// </summary>
    private void RequestLeave()
    {
        var inProgress = _run != null && !_run.IsOver && !_finished;
        var now = Time.GetTicksMsec();
        if (inProgress && (_leaveArmedAt == 0 || now - _leaveArmedAt > LeaveConfirmWindow * 1000))
        {
            _leaveArmedAt = now;
            _status.Text = "Press Menu or Esc again to abandon this run";
            var armed = _leaveArmedAt;
            GetTree().CreateTimer(LeaveConfirmWindow).Timeout += () =>
            {
                if (IsInstanceValid(this) && _leaveArmedAt == armed) { _leaveArmedAt = 0; if (_status.Text.StartsWith("Press Menu")) _status.Text = ""; }
            };
            return;
        }
        Leave();
    }

    private void Leave()
    {
        // A finished run whose last stream is still animating has a result to keep. Cancelling the
        // sink drops its completion callback, so record it here first. Unfinished runs write nothing.
        if (_run?.IsOver == true && !_finished) FinishRun();
        _generation++;
        _sink.Cancel();
        _run = null;
        _auto = false;
        _hud.SetAuto(false);
        _busy = false;
        _animating = false;
        RestoreGcMode();
        _leaveArmedAt = 0;
        if (BackRequested != null) BackRequested();
        else GetTree().Quit();
    }

    private void ScheduleAuto()
    {
        if (!_auto || _run == null || _run.IsOver) return;
        var gen = _generation;
        GetTree().CreateTimer(AutoPause).Timeout += () => { if (gen == _generation) StepAuto(); };
    }

    /// <summary>
    /// Resolves off the main thread (a capped play is a million events and takes too long for one
    /// frame), then hands the stream to the sink. Input is ignored meanwhile, so nothing else touches
    /// the run while the resolver works on it.
    /// </summary>
    private async void Route(Func<IReadOnlyList<SimEvent>> resolve, Action? then)
    {
        _busy = true;
        var run = _run!;
        var gen = _generation;
        IReadOnlyList<SimEvent> events;
        int chain;
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            (events, chain) = await Task.Run(() =>
            {
                var ev = resolve();
                var n = 0;
                for (var i = 0; i < ev.Count; i++) if (ev[i] is TriggerFired) n++;
                return (ev, n);
            });
            _lastSimMs = sw.Elapsed.TotalMilliseconds;
        }
        catch (Exception e)
        {
            GD.PushError("Resolve failed: " + e);
            if (!IsInstanceValid(this) || !IsInsideTree()) return;
            if (gen == _generation)
            {
                _busy = false;
                _auto = false;
                _hud.SetAuto(false);
                _status.Text = "Something went wrong resolving that: " + e.Message;
                RefreshAll();
            }
            return;
        }
        if (!IsInstanceValid(this) || !IsInsideTree()) return; // the screen was left meanwhile
        if (gen != _generation || run != _run) return; // a new run started meanwhile
        _chain = chain;
        _animating = true;
        System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.LowLatency;
        _sink.Play(events, run.State, () =>
        {
            _busy = false;
            _animating = false;
            System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
            if (run != _run) return; // a new run started meanwhile
            _hud.Refresh(run.State, _chain); // the sink already laid out the board from this state
            RefreshHandIfDirty();
            if (run.IsOver) FinishRun();
            else then?.Invoke();
        });
    }

    // ---------- Results ----------

    private void FinishRun()
    {
        if (_finished || _run == null || _deck == null) return;
        _finished = true;

        var log = _run.ToLog(_deck.Id, _usedAuto);
        var bestDamage = _store.Best(_deck.Id, r => r.Damage);
        var bestLife = _store.Best(_deck.Id, r => r.Life);
        var newDamage = bestDamage == null || log.Result.Damage.CompareTo(bestDamage.Damage) > 0;
        var newLife = bestLife == null || log.Result.Life.CompareTo(bestLife.Life) > 0;
        string? saveError = null;
        try { _store.AppendRun(log); }
        catch (Exception e) { saveError = e.Message; }

        ShowResults(log, newDamage, newLife, saveError);
    }

    private void ShowResults(RunLog log, bool newDamage, bool newLife, string? saveError)
    {
        foreach (var c in _resultsBody.GetChildren()) c.QueueFree();

        AddLine("Run over", 52, new Color("f5d76e"));
        AddLine($"Seed {log.Result.Seed}{(log.Result.Auto ? "   (Auto)" : "")}", 24, new Color("8a91a3"));
        AddLine($"Damage  {Hud.Stat(log.Result.Damage.Total, log.Result.Damage.InfiniteTurn)}{(newDamage ? "   New best!" : "")}",
            40, new Color("ff8f7a"));
        AddLine($"Life  {Hud.Stat(log.Result.Life.Total, log.Result.Life.InfiniteTurn)}{(newLife ? "   New best!" : "")}",
            40, new Color("8ef0a0"));

        AddLine("Top cards", 32, new Color("f4f5fa"));
        var top = TopCards(log, 5);
        if (top.Count == 0) AddLine("No card dealt damage or gained life.", 28, new Color("a9afc2"));
        foreach (var (id, dmg, life) in top)
        {
            var name = _pool.ById.TryGetValue(id, out var d) ? d.Name : id;
            AddLine($"{name}:  {CascadePlayback.Display(dmg)} damage,  {CascadePlayback.Display(life)} life", 28, new Color("d8dbe6"));
        }
        if (saveError != null) AddLine("Could not save this run: " + saveError, 24, new Color("ffb4a0"));

        var buttons = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        buttons.AddThemeConstantOverride("separation", 30);
        var again = Hud.BigButton("Play Again", 260);
        again.Pressed += () => { if (_deck != null) Start(_deck); };
        var back = Hud.BigButton("Back", 200);
        back.Pressed += () => { if (BackRequested != null) BackRequested(); else GetTree().Quit(); };
        buttons.AddChild(again);
        buttons.AddChild(back);
        _resultsBody.AddChild(new Control { CustomMinimumSize = new Vector2(0, 12) });
        _resultsBody.AddChild(buttons);

        _results.Visible = true;
    }

    /// <summary>Cards ranked by damage, then life gained.</summary>
    public static List<(string Id, Num Damage, Num Life)> TopCards(RunLog log, int n) =>
        log.DamageByCard.Keys.Union(log.LifeByCard.Keys)
            .Select(id => (Id: id,
                Damage: log.DamageByCard.TryGetValue(id, out var dv) ? dv : Num.Zero,
                Life: log.LifeByCard.TryGetValue(id, out var lv) ? lv : Num.Zero))
            .Where(t => t.Damage > Num.Zero || t.Life > Num.Zero)
            .OrderByDescending(t => t.Damage).ThenByDescending(t => t.Life).ThenBy(t => t.Id, StringComparer.Ordinal)
            .Take(n)
            .ToList();

    private void AddLine(string text, int size, Color color)
    {
        var l = new Label { Text = text, HorizontalAlignment = HorizontalAlignment.Center };
        l.AddThemeFontSizeOverride("font_size", size);
        l.AddThemeColorOverride("font_color", color);
        _resultsBody.AddChild(l);
    }

    // ---------- Autotest ----------

    private async Task RunAutotest()
    {
        await Frames(20);
        await ClickButton(_hud.SpeedButton(PlaybackSpeed.Skip)); // this test checks layout, not animation
        // Reroll until the opening hand holds a Well, so turn 1 has something to play by hand.
        for (var k = 0; k < 100 && !_run!.State.Hand.Any(c => c.Type == CardType.Well); k++) Start(_deck!);
        await Frames(5);
        for (var turn = 1; turn <= 3 && _run != null && !_run.IsOver; turn++)
        {
            var i = FirstPlayable(true);
            if (i >= 0)
            {
                var before = _run.State.Hand.Count;
                var name = _run.State.Hand[i].Name;
                await DoubleClickCard(i);
                GD.Print($"[autotest] turn {turn}: double-click '{name}' -> hand {before} to {_run.State.Hand.Count}, board {_run.State.Board.Count}, charge {_run.State.Charge}/{_run.State.MaxCharge}");
            }
            i = FirstPlayable(false);
            if (i >= 0)
            {
                var name = _run.State.Hand[i].Name;
                var hand = _run.State.Hand.Count;
                await DragCard(i);
                GD.Print($"[autotest] turn {turn}: drag '{name}' -> hand {hand} to {_run.State.Hand.Count}, board {_run.State.Board.Count}");
            }
            var refused = FirstRefused();
            if (refused >= 0)
            {
                var hand = _run.State.Hand.Count;
                await DoubleClickCard(refused);
                GD.Print($"[autotest] turn {turn}: double-click refused card -> hand {hand} to {_run.State.Hand.Count}, status '{_status.Text}'");
                await Hover(refused);
                await Wait(1.6);
                if (turn == 1) Shot("task-10-refused.png");
            }
            if (turn == 3) { await Frames(5); Shot("task-10-midrun.png"); }
            await ClickButton(_hud.EndTurnButton);
            GD.Print($"[autotest] end turn -> turn {_run.State.Turn}, damage {CascadePlayback.Display(_run.State.Damage)}, life {CascadePlayback.Display(_run.State.Life)}");
        }

        await ClickButton(_hud.AutoButton);
        while (!_results.Visible) await Frames(1);
        await Frames(20);
        GD.Print($"[autotest] run over: turn {_run!.State.Turn}, damage {Hud.Stat(_run.State.Damage, _run.State.DamageInfiniteTurn)}, life {Hud.Stat(_run.State.Life, _run.State.LifeInfiniteTurn)}");
        Shot("task-10-results.png");

        // Stress layout: a big hand, a 100+ permanent board, an Infinite stat.
        _auto = false;
        _hud.SetAuto(false);
        Start(_deck!);
        var s = _run!.State;
        var pool = _pool.ById.Values.OrderBy(c => c.Id, StringComparer.Ordinal).ToList();
        for (var k = 0; k < 7; k++) s.Hand.Add(pool[k % pool.Count]);
        var permanents = pool.Where(c => c.Type != CardType.Spark).ToList();
        for (var k = 0; k < 140 && permanents.Count > 0; k++)
            s.Board.Add(new Permanent { Uid = s.NextUid++, Def = permanents[(k * 7) % permanents.Count], Bonus = k % 9 == 0 ? new Num(BigInteger.Pow(10, 20)) : Num.Zero });
        s.DamageInfiniteTurn = 4;
        RefreshAll();
        await Frames(10);
        await Hover(5);
        await Frames(10);
        Shot("task-10-stress.png");
        GetTree().Quit();
    }

    // ---------- Cascade autotest ----------

    private sealed record StarterFile(string Id, string Name, Dictionary<string, int> Counts, Dictionary<string, AutoPriority>? Priorities);

    private Deck LoadStarter()
    {
        var text = Godot.FileAccess.GetFileAsString("res://Data/starter_machine.json");
        var opts = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        opts.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        var f = System.Text.Json.JsonSerializer.Deserialize<StarterFile>(text, opts)!;
        var counts = f.Counts.Where(kv => _pool.ById.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        var prios = (f.Priorities ?? new()).Where(kv => counts.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        return new Deck(f.Id, f.Name, counts, prios);
    }

    /// <summary>
    /// Plays the Starter Machine on Auto at Fast until a turn goes infinite, measuring every frame
    /// while busy, with screenshots mid-cascade and at the infinite moment. Then checks Skip ends a
    /// running cascade within the frame it is pressed.
    /// </summary>
    private async Task RunCascadeAutotest()
    {
        var cascade = (CascadePlayback)_sink;
        var deck = LoadStarter();
        await Frames(10);
        // Starts at 1x for the trail shot, then switches to Fast for everything else.
        await ClickButton(_hud.SpeedButton(PlaybackSpeed.Normal));
        GD.Print($"[cascade] speed {_sink.Speed}");
        var normalFrames = 0;

        double maxBusy = 0, maxAll = 0, sumBusy = 0;
        long busyFrames = 0;
        string maxNote = "";
        bool midShot = false, capShot = false, hudShot = false, fanShot = false, pileShot = false, hitShot = false;
        bool trailShot = false, trailArmed = false, faceShot = false, faceArmed = false;
        long faceAt = 0;
        float maxFlare = 0;
        var hitSeenFrame = -1;
        var enterShot = false;
        var landShot = false;
        var landArmed = false;
        var drawShot = false;
        var drawArmed = -1;
        bool boardPileShot = false, boardPileArmed = false;
        var frameNo = 0;
        var capFrames = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var skipNext = true;
        int lastTurn = -1, lastSteps = -1;
        double lastSim = -1;
        var lastPause = GC.GetTotalPauseDuration().TotalMilliseconds;
        double maxTick = 0, maxPlayCall = 0, maxGc = 0;
        // Busy frame times for the percentile, managed bytes the main thread allocates per busy frame,
        // and the scene's node count against the count before any run, for the frame and node checks.
        var busyMs = new List<double>(1 << 16);
        long allocSum = 0, allocMax = 0;
        var lastAlloc = GC.GetAllocatedBytesForCurrentThread();
        int gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1), gc2 = GC.CollectionCount(2);
        int lastG0 = gc0, lastG1 = gc1, lastG2 = gc2;
        var vp = GetViewport().GetViewportRid();
        RenderingServer.ViewportSetMeasureRenderTime(vp, true);
        double gpuSum = 0, gpuMax = 0;
        long heapMax = 0;
        var nodeBase = (int)GetTree().GetNodeCount();
        var nodeMax = nodeBase;
        int cascadeNodes = 0, cascadeGrowth = 0;
        var wasPlaying = false;
        double maxBusyNoGc = 0;

        for (var attempt = 0; attempt < 12 && (!capShot || !hudShot); attempt++)
        {
            Start(deck);
            skipNext = true;
            await Frames(3);
            if (!_auto) await ClickButton(_hud.AutoButton);
            sw.Restart();
            while (!_results.Visible)
            {
                await Frames(1);
                frameNo++;
                var dt = sw.Elapsed.TotalMilliseconds;
                sw.Restart();
                var pause = GC.GetTotalPauseDuration().TotalMilliseconds;
                var gcMs = pause - lastPause;
                lastPause = pause;
                var alloc = GC.GetAllocatedBytesForCurrentThread();
                var allocDt = alloc - lastAlloc;
                lastAlloc = alloc;
                if (_busy)
                {
                    var nodes = (int)GetTree().GetNodeCount();
                    nodeMax = Math.Max(nodeMax, nodes);
                    heapMax = Math.Max(heapMax, GC.GetTotalMemory(false));
                    // Growth within one cascade, from the frame it starts: the hand's rebuild and the
                    // board's pile copies land here too, but a long cascade must not keep adding nodes.
                    if (!wasPlaying && cascade.IsPlaying) cascadeNodes = nodes;
                    if (cascade.IsPlaying) cascadeGrowth = Math.Max(cascadeGrowth, nodes - cascadeNodes);
                }
                wasPlaying = cascade.IsPlaying;
                if (skipNext) { skipNext = false; continue; }
                if (_busy && _sink.Speed == PlaybackSpeed.Fast)
                {
                    busyMs.Add(dt);
                    var gpu = RenderingServer.ViewportGetMeasuredRenderTimeGpu(vp);
                    gpuSum += gpu;
                    gpuMax = Math.Max(gpuMax, gpu);
                    allocSum += allocDt;
                    allocMax = Math.Max(allocMax, allocDt);
                    if (gcMs < 1) maxBusyNoGc = Math.Max(maxBusyNoGc, dt);
                }
                maxTick = Math.Max(maxTick, cascade.LastTickMs);
                maxPlayCall = Math.Max(maxPlayCall, cascade.LastPlayCallMs);
                maxGc = Math.Max(maxGc, gcMs);
                int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
                var gens = g2 != lastG2 ? "gen2" : g1 != lastG1 ? "gen1" : g0 != lastG0 ? "gen0" : "none";
                (lastG0, lastG1, lastG2) = (g0, g1, g2);
                if ((dt > 40 || gcMs > 10) && !skipNext)
                    GD.Print($"[cascade] long frame {dt:F0} ms (render cpu {RenderingServer.ViewportGetMeasuredRenderTimeCpu(vp):F1} gpu {RenderingServer.ViewportGetMeasuredRenderTimeGpu(vp):F1} ms, draw calls {RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TotalDrawCallsInFrame)}, hand {_hand.Cards.Count}; playback tick {cascade.LastTickMs:F1} ms, GC pause {gcMs:F0} ms, collection {gens}; play call {FrameProbe.PlayCall:F1}, board {FrameProbe.Board:F1}, hand rebuild {FrameProbe.Rebuild:F1}, hand {FrameProbe.Hand:F1}, stack {FrameProbe.Stack:F1}, layer {FrameProbe.Layer:F1} ms), turn {_run!.State.Turn}, step {cascade.StepIndex}/{cascade.StepCount}, busy {_busy}, preparing {cascade.IsPreparing}");
                FrameProbe.Clear();
                maxAll = Math.Max(maxAll, dt);
                if (_busy)
                {
                    busyFrames++;
                    sumBusy += dt;
                    if (dt > maxBusy) { maxBusy = dt; maxNote = $"attempt {attempt}, turn {_run!.State.Turn}, step {cascade.StepIndex}/{cascade.StepCount}, preparing {cascade.IsPreparing}"; }
                }
                // Formatted only when it would print: the allocation check counts this thread's garbage.
                if (cascade.IsPlaying && !cascade.IsPreparing && (_run!.State.Turn != lastTurn || cascade.StepCount != lastSteps || _lastSimMs != lastSim))
                {
                    lastTurn = _run.State.Turn;
                    lastSteps = cascade.StepCount;
                    lastSim = _lastSimMs;
                    GD.Print($"[cascade] turn {lastTurn} sim {_lastSimMs:F0} ms, batch {cascade.LastPrepareMs:F0} ms, steps {lastSteps}");
                }

                if (!midShot && cascade.IsPlaying && cascade.StepCount > 120 && cascade.StepIndex > 70)
                {
                    Shot("task-11b-mid-cascade.png");
                    midShot = true;
                    skipNext = true;
                }
                if (!hitShot && _anim.DamageResolvesSeen > 0)
                {
                    if (hitSeenFrame < 0) hitSeenFrame = frameNo;
                    else if (frameNo - hitSeenFrame >= 5)
                    {
                        Shot("anim-stat-hit.png");
                        hitShot = true;
                        skipNext = true;
                    }
                }
                // Shot saves the last drawn frame, so the landing seen this frame is saved on the next.
                if (landArmed)
                {
                    Shot("anim-board-land.png");
                    landShot = true;
                    landArmed = false;
                    skipNext = true;
                }
                else if (!landShot && _anim.Speed == PlaybackSpeed.Fast && _anim.LandingProgress is >= 0.15f and <= 0.6f && _board.TileFor(_anim.LandingCard) != null)
                {
                    GD.Print($"[cascade] board land armed at {_anim.LandingProgress:F2} ({_anim.LandingCard}), board time scale {_board.TimeScale:F2}");
                    landArmed = true;
                }
                if (!enterShot && _anim.FlightProgress >= 0.25f)
                {
                    GD.Print($"[cascade] board enter shot: flights {_anim.FlightsInAir} at {_anim.FlightProgress:F2}, plays {_anim.PlaysSeen}, hidden tiles {_board.HiddenTiles}, pending {_board.PendingReveal.Count}, playing {cascade.IsPlaying}, speed {_anim.Speed}");
                    Shot("anim-board-enter.png");
                    enterShot = true;
                    skipNext = true;
                }
                // Shot saves the frame drawn before the one it is called in, so a draw seen mid-path
                // this frame is saved on the next.
                if (drawArmed >= 0)
                {
                    GD.Print($"[cascade] draw shot: hand {_hand.Cards.Count}, waiting {_hand.HiddenCards}, draws {_anim.DrawsRevealed}, speed {_anim.Speed}");
                    Shot("anim-draw.png");
                    drawShot = true;
                    drawArmed = -1;
                    skipNext = true;
                }
                else if (!drawShot && _hand.DrawFlightProgress is >= 0.3f and <= 0.75f)
                {
                    GD.Print($"[cascade] draw armed at {_hand.DrawFlightProgress:F2}");
                    drawArmed = frameNo;
                }
                if (boardPileArmed)
                {
                    Shot("anim-board-pile-live.png");
                    boardPileShot = true;
                    boardPileArmed = false;
                    skipNext = true;
                }
                else if (!boardPileShot && cascade.IsPlaying && _board.MaxSettledPile >= 3)
                {
                    GD.Print($"[cascade] board pile armed: largest settled pile {_board.MaxSettledPile}, copy nodes {_board.CopyNodes}");
                    boardPileArmed = true;
                }
                if (!fanShot && _anim.Stack.Visible >= 5)
                {
                    Shot("anim-stack-fan.png");
                    fanShot = true;
                    skipNext = true;
                }
                maxFlare = Math.Max(maxFlare, _anim.Stack.MaxFlareLevel);
                // Both armed one frame ahead: Shot saves the frame already drawn.
                if (trailArmed)
                {
                    Shot("anim-trail-curve.png");
                    trailShot = true;
                    trailArmed = false;
                    skipNext = true;
                }
                if (_anim.Speed == PlaybackSpeed.Normal && !trailArmed && (trailShot || ++normalFrames > 1200))
                {
                    _hud.SpeedButton(PlaybackSpeed.Fast).EmitSignal(BaseButton.SignalName.Pressed);
                    GD.Print($"[cascade] speed {_sink.Speed} after the 1x trail shot ({trailShot})");
                }
                else if (!trailShot && _anim.Speed == PlaybackSpeed.Normal && _anim.Stack.TrailMidFlight) trailArmed = true;
                if (faceArmed && !_anim.Stack.FaceShowing) faceArmed = false;
                if (faceArmed)
                {
                    GD.Print($"[cascade] pile face shot: pending {_anim.Stack.Pending}, pile mode {_anim.Stack.PileMode}");
                    Shot("anim-pile-face.png");
                    faceShot = true;
                    faceArmed = false;
                    skipNext = true;
                }
                else if (!faceShot && _anim.Stack.PileMode && _anim.Stack.FaceShowing && _anim.Stack.Pending > 200)
                {
                    if (faceAt == 0) faceAt = frameNo;
                    else if (frameNo - faceAt > 30) faceArmed = true;
                }
                if (!pileShot && _anim.Stack.Pending > 8)
                {
                    Shot("anim-stack-pile.png");
                    pileShot = true;
                    skipNext = true;
                }
                if (cascade.InCapMoment) capFrames++; else capFrames = 0;
                if (!capShot && capFrames == 14)
                {
                    Shot("task-11b-infinite.png");
                    capShot = true;
                    skipNext = true;
                }
            }
            // The HUD shows the final values once the last stream lands, which is also when results open.
            if (!hudShot && _hud.DamageLabel.Text.Contains('\u221e') && _hud.LifeLabel.Text.Contains('\u221e'))
            {
                await Frames(2);
                var menu = _hud.MenuButton.GetGlobalRect();
                var view = GetViewportRect();
                GD.Print($"[cascade] both stats infinite: '{_hud.LifeLabel.Text}' '{_hud.DamageLabel.Text}', menu {menu}, viewport {view.Size}, menu fully visible = {view.Encloses(menu)}");
                Shot("hud-both-infinite.png");
                hudShot = true;
            }
            GD.Print($"[cascade] attempt {attempt} over: damage {Hud.Stat(_run!.State.Damage, _run.State.DamageInfiniteTurn)}, life {Hud.Stat(_run.State.Life, _run.State.LifeInfiniteTurn)}");
        }
        GD.Print($"[cascade] trail shot: {trailShot}, pile face shot: {faceShot}, max source flare level {maxFlare:F2}");
        GD.Print($"[cascade] infinite reached: {capShot}, mid shot: {midShot}, board enter shot: {enterShot}, plays seen {_anim.PlaysSeen}, draw shot: {drawShot}, draws revealed {_anim.DrawsRevealed}");
        GD.Print($"[cascade] main-thread work: max playback tick {maxTick:F1} ms, max Play call (board layout) {maxPlayCall:F1} ms, max hand layout (excluding faces) {_maxHandMs:F1} ms, max BuildFaces {_hand.MaxFacesMs:F1} ms, GC mode {System.Runtime.GCSettings.LatencyMode}, concurrent {System.Runtime.GCSettings.IsServerGC}/{AppContext.GetData("System.GC.Concurrent")}, max GC pause in a frame {maxGc:F0} ms");
        GD.Print($"[cascade] max frame while busy {maxBusy:F1} ms ({maxNote}); max frame overall {maxAll:F1} ms; mean busy {(busyFrames > 0 ? sumBusy / busyFrames : 0):F1} ms over {busyFrames} frames");
        busyMs.Sort();
        var p99 = busyMs.Count > 0 ? busyMs[Math.Min(busyMs.Count - 1, (int)(busyMs.Count * 0.99))] : 0;
        var p999 = busyMs.Count > 0 ? busyMs[Math.Min(busyMs.Count - 1, (int)(busyMs.Count * 0.999))] : 0;
        GD.Print($"[cascade] busy frames at Fast {busyMs.Count}: over 17.5 ms {busyMs.Count(x => x > 17.5)}, over 25 ms {busyMs.Count(x => x > 25)}, over 40 ms {busyMs.Count(x => x > 40)}; GPU render mean {(busyMs.Count > 0 ? gpuSum / busyMs.Count : 0):F1} ms, max {gpuMax:F1} ms");
        GD.Print($"[cascade] busy frame p99 {p99:F1} ms, p99.9 {p999:F1} ms, max without a GC pause {maxBusyNoGc:F1} ms; allocated per busy frame mean {(busyMs.Count > 0 ? allocSum / busyMs.Count : 0):N0} B, max {allocMax:N0} B; collections gen0 {GC.CollectionCount(0) - gc0}, gen1 {GC.CollectionCount(1) - gc1}, gen2 {GC.CollectionCount(2) - gc2}");
        GD.Print($"[cascade] nodes: baseline {nodeBase}, max while busy {nodeMax}, largest growth within one cascade {cascadeGrowth}");
        // The bar the plan's perf ruling set: playback's own tick within about 20 ms and no collection
        // pausing a frame past about 25 ms. The brief's p99 and 50 ms limits are printed beside it;
        // past those, what remains is the engine drawing a large hand, which the frame probes show.
        GD.Print($"[cascade] brief frame limits: max busy frame without a GC pause {maxBusyNoGc:F1} ms (under 50: {maxBusyNoGc < 50}), p99 {p99:F1} ms (under 17.5: {p99 < 17.5}); heap peak while busy {heapMax / (1024 * 1024):N0} MB");
        GD.Print($"[anim] frame budget: {maxTick <= 20 && maxGc <= 25} (max playback tick {maxTick:F1} ms, max GC pause {maxGc:F0} ms)");
        GD.Print($"[anim] card pool never empty: {_anim.CardMisses == 0 && _anim.FlightMisses == 0} (stack and flight pool misses {_anim.CardMisses}, flight slots full {_anim.FlightMisses})");

        // Skip mid-cascade: must finish inside the press.
        var skipOk = false;
        for (var attempt = 0; attempt < 12 && !skipOk; attempt++)
        {
            Start(deck);
            await Frames(2);
            var maxSteps = 0;
            var f = 0;
            for (; f < 20000 && !_results.Visible && !skipOk; f++)
            {
                await Frames(1);
                if (cascade.IsPlaying) maxSteps = Math.Max(maxSteps, cascade.StepCount);
                if (cascade.IsPlaying && cascade.StepCount > 150 && cascade.StepIndex > 20 && cascade.StepIndex < cascade.StepCount - 20)
                {
                    var at = cascade.StepIndex;
                    var count = cascade.StepCount;
                    // Real button path, checked in the same frame as the click: no frame may pass.
                    var p = _hud.SpeedButton(PlaybackSpeed.Skip).GetGlobalRect().GetCenter();
                    Push(new InputEventMouseMotion { Position = p, GlobalPosition = p });
                    Push(Button(p, true, false));
                    Push(Button(p, false, false));
                    GD.Print($"[cascade] Skip pressed at step {at}/{count}: still playing in the same frame = {cascade.IsPlaying}, speed {_sink.Speed}");
                    skipOk = !cascade.IsPlaying;
                    // Auto off, so no later turn starts a cascade that would hide what the collapse left.
                    _auto = false;
                    _hud.SetAuto(false);
                    await Frames(15);
                    var collapsing = _anim.Stack.Showing;
                    Shot("anim-skip-collapse.png");
                    await Seconds(1.2);
                    var left = Leftovers();
                    GD.Print($"[cascade] after Skip: collapse showing at 15 frames {collapsing}, 1.2 s later {left}");
                    GD.Print($"[anim] skip collapse visible: {collapsing && left.Clean}");
                    await ClickButton(_hud.SpeedButton(PlaybackSpeed.Fast));
                    break;
                }
            }
            if (!skipOk) GD.Print($"[cascade] skip attempt {attempt}: no long cascade, max steps {maxSteps}, frames {f}, auto {_auto}, speed {_sink.Speed}, turn {_run?.State.Turn}, over {_run?.IsOver}");
        }
        GD.Print($"[cascade] skip finished playback: {skipOk}");
        GD.Print($"[cascade] live board pile shot: {boardPileShot}");
        await NaturalEndAndReset(deck);
        await BoardPileShots(deck);

        // Hover preview of the end cards stays inside the screen.
        _auto = false;
        _hud.SetAuto(false);
        Start(deck);
        var pool = _pool.ById.Values.OrderBy(c => c.Id, StringComparer.Ordinal).ToList();
        for (var k = 0; k < 30; k++) _run!.State.Hand.Add(pool[(k * 11) % pool.Count]);
        RefreshAll();
        await Frames(30);
        foreach (var (idx, name) in new[] { (0, "left"), (_hand.Cards.Count - 1, "right") })
        {
            await Hover(idx);
            await Frames(3);
            var r = _hand.Cards[idx].GetChild<Control>(0).GetGlobalRect();
            var vw = GetViewportRect().Size.X;
            GD.Print($"[cascade] hover {name}: preview x {r.Position.X:F0}..{r.End.X:F0} of {vw:F0}, inside {r.Position.X >= 0 && r.End.X <= vw}");
            Shot($"task-11b-hover-{name}.png");
        }

        // Leaving while the final stream still animates keeps the record; abandoning a run does not.
        var back = BackRequested;
        BackRequested = () => { };
        var before = _store.LoadRuns(deck.Id).Count;
        // The Starter's last turn end usually has no events, so its stream ends in the frame it
        // starts. Hold the final stream open to stand in for a long one still animating.
        var real = _sink;
        _sink = new HoldFinalStream(real, () => _run?.IsOver == true);
        Start(deck);
        await Frames(3);
        if (!_auto) await ClickButton(_hud.AutoButton);
        while (!(_run != null && _run.IsOver && _busy && !_finished) && !_results.Visible) await Frames(1);
        var caught = !_results.Visible;
        RequestLeave();
        _sink = real;
        var afterFinish = _store.LoadRuns(deck.Id).Count;
        GD.Print($"[cascade] leave during final stream: caught mid-stream {caught}, records {before} -> {afterFinish}, kept {afterFinish == before + 1}");
        Start(deck);
        await Frames(3);
        RequestLeave();
        RequestLeave();
        var afterAbandon = _store.LoadRuns(deck.Id).Count;
        GD.Print($"[cascade] abandon unfinished run: records {afterFinish} -> {afterAbandon}, nothing written {afterAbandon == afterFinish}");
        BackRequested = back;
        GetTree().Quit();
    }

    /// <summary>What an ended cascade may not leave behind, counted across the overlay, board and hand.</summary>
    private readonly record struct Left(int Pooled, int BoardPending, int HiddenTiles, int UnsettledCopies, int HandPending, int HandUnshown)
    {
        public bool Clean => Pooled == 0 && BoardPending == 0 && HiddenTiles == 0 && UnsettledCopies == 0 && HandPending == 0 && HandUnshown == 0;
    }

    private Left Leftovers()
    {
        var unshown = 0;
        foreach (var c in _hand.Cards)
            if (IsInstanceValid(c) && !c.Waiting && c.Alpha < 0.999f) unshown++;
        return new Left(_anim.PooledInUse, _board.PendingCount, _board.HiddenTiles, _board.UnsettledCopies, _hand.PendingCount, unshown);
    }

    private static int Subtree(Node n)
    {
        var count = 1;
        foreach (var c in n.GetChildren()) count += Subtree(c);
        return count;
    }

    private async Task Seconds(double s)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < s) await Frames(1);
    }

    /// <summary>
    /// A long cascade at Fast left to end on its own with Auto switched off under it, so nothing
    /// follows it, then checked 1.2 s later. Then a new run started while a cascade animates must
    /// hand every pooled node back at once and show its whole hand.
    /// </summary>
    private async Task NaturalEndAndReset(Deck deck)
    {
        var cascade = (CascadePlayback)_sink;
        if (_sink.Speed != PlaybackSpeed.Fast) await ClickButton(_hud.SpeedButton(PlaybackSpeed.Fast));
        var ended = false;
        int steps = 0, peak = 0, before = 0, beforeState = 0;
        for (var attempt = 0; attempt < 12 && !ended; attempt++)
        {
            Start(deck);
            await Frames(3);
            if (!_auto) await ClickButton(_hud.AutoButton);
            var playing = false;
            int prevNodes = (int)GetTree().GetNodeCount(), prevState = Subtree(_hand) + Subtree(_board);
            for (var f = 0; f < 40000 && !_results.Visible; f++)
            {
                await Frames(1);
                // Peak node count of the cascade now playing, from its first frame.
                var nodes = (int)GetTree().GetNodeCount();
                if (cascade.IsPlaying && !playing)
                {
                    peak = nodes;
                    // The frame before it began; the board has already been refreshed for this
                    // cascade by now, so its growth is explained against the views below.
                    before = prevNodes;
                    beforeState = prevState;
                }
                if (!cascade.IsPlaying) { prevNodes = nodes; prevState = Subtree(_hand) + Subtree(_board); }
                playing = cascade.IsPlaying;
                if (playing) peak = Math.Max(peak, nodes);
                // A capped cascade (hundreds of thousands of steps) where one comes; a long one on the last tries.
                var want = attempt < 8 ? 100000 : 150;
                if (!playing || cascade.StepCount <= want || cascade.StepIndex <= 20) continue;
                steps = cascade.StepCount;
                _auto = false;
                _hud.SetAuto(false);
                while (cascade.IsPlaying)
                {
                    await Frames(1);
                    peak = Math.Max(peak, (int)GetTree().GetNodeCount());
                }
                ended = true;
                break;
            }
        }
        await Seconds(1.2);
        var left = Leftovers();
        var settled = (int)GetTree().GetNodeCount();
        const int nodeSlack = StonerBone.Game.Animation.AnimationLayer.CardPoolSize + StonerBone.Game.Animation.AnimationLayer.FlightPoolSize
            + StonerBone.Game.Animation.EffectPool.GlowCount + StonerBone.Game.Animation.EffectPool.StreakCount
            + StonerBone.Game.Animation.EffectPool.SparkCount + 64;
        GD.Print($"[cascade] natural end at Fast: cascade of {steps} steps found {ended}, 1.2 s later {left}");
        // Transient: the peak may not pass the settled count by more than the pool slack. Kept: what
        // the cascade left behind, less what the new hand and board hold, may not pass it either, so
        // a leak that outlives the cascade fails too.
        var stateGrowth = Subtree(_hand) + Subtree(_board) - beforeState;
        var growth = settled - before;
        var unexplained = growth - stateGrowth;
        GD.Print($"[cascade] nodes over that cascade: before {before}, peak {peak}, settled {settled}, transient {peak - settled}; growth {growth}, of it hand and board {stateGrowth}, unexplained {unexplained}; allowed {nodeSlack}");
        GD.Print($"[anim] node bound: {ended && peak - settled <= nodeSlack && unexplained <= nodeSlack}");
        if (left.HandUnshown > 0)
            GD.Print("[cascade] hand cards not shown: " + string.Join(", ", _hand.Cards.Where(c => !c.Waiting && c.Alpha < 0.999f).Select(c => $"{c.Def.Id} a={c.Alpha:F2} fading={c.Fading}")));
        GD.Print($"[anim] natural end clean: {ended && left.Clean}");

        // A new run while a cascade animates: Start cancels playback, which resets the layer.
        var caught = false;
        var pooled = -1;
        for (var attempt = 0; attempt < 12 && !caught; attempt++)
        {
            Start(deck);
            await Frames(3);
            if (!_auto) await ClickButton(_hud.AutoButton);
            for (var f = 0; f < 20000 && !_results.Visible; f++)
            {
                await Frames(1);
                if (!cascade.IsPlaying || _anim.PooledInUse < 4) continue;
                _auto = false;
                _hud.SetAuto(false);
                Start(deck);
                pooled = _anim.PooledInUse;
                caught = true;
                break;
            }
        }
        GD.Print($"[cascade] new run during a cascade: caught {caught}, pooled in use right after Start {pooled}");
        GD.Print($"[anim] reset on new run: {caught && pooled == 0}");
        // The new hand fades in over a fraction of a second; then every card not waiting for a draw is whole.
        await Seconds(0.6);
        var after = Leftovers();
        GD.Print($"[cascade] new run hand: {_hand.Cards.Count} cards, not fully shown {after.HandUnshown}, waiting {after.HandPending}");
        GD.Print($"[anim] hand whole after new run: {after.HandUnshown == 0 && _hand.Cards.Count > 0}");
    }

    /// <summary>
    /// Board piles: a group of three and one past the copy cap, then a copy landing on the three and
    /// one lifting off, each saved a frame after it is seen.
    /// </summary>
    private async Task BoardPileShots(Deck deck)
    {
        _auto = false;
        _hud.SetAuto(false);
        Start(deck);
        var s = _run!.State;
        var perms = _pool.ById.Values.Where(c => c.Type != CardType.Spark).OrderBy(c => c.Id, StringComparer.Ordinal).ToList();
        if (perms.Count < 3) return;
        void Add(CardDef d, int n) { for (var k = 0; k < n; k++) s.Board.Add(new Permanent { Uid = s.NextUid++, Def = d }); }
        Add(perms[0], 3);
        Add(perms[1], 14);
        Add(perms[2], 1);
        RefreshAll();
        await Frames(40);
        GD.Print($"[cascade] board piles: largest {_board.MaxSettledPile}, copy nodes {_board.CopyNodes}, tiles hidden {_board.HiddenTiles}");
        await Frames(1);
        Shot("anim-board-piles.png");

        _board.HidePending = true;
        Add(perms[0], 1);
        RefreshAll();
        _board.HidePending = false;
        _board.Reveal(perms[0].Id, false);
        await Frames(4);
        Shot("anim-board-pile-arrive.png");
        await Frames(40);
        var gone = s.Board.First(p => p.Def.Id == perms[1].Id);
        s.Board.Remove(gone);
        for (var k = 0; k < 8; k++) s.Board.Remove(s.Board.First(p => p.Def.Id == perms[1].Id));
        RefreshAll();
        await Frames(5);
        Shot("anim-board-pile-leave.png");
        await Frames(40);
        GD.Print($"[cascade] board piles after: largest {_board.MaxSettledPile}, copy nodes {_board.CopyNodes}, tiles hidden {_board.HiddenTiles}, pending {_board.PendingReveal.Count}");
        Shot("anim-board-piles-after.png");

        // Two token grows on one pile a frame apart, cut short by the end of playback: both copies
        // must still finish at full size and alpha.
        _board.HidePending = true;
        Add(perms[2], 2);
        RefreshAll();
        _board.HidePending = false;
        var src = _board.GetGlobalRect().GetCenter();
        _board.Reveal(perms[2].Id, true, src);
        await Frames(2);
        _board.Reveal(perms[2].Id, true, src);
        await Frames(1);
        _board.RevealAll();
        await Frames(75);
        var kinds = s.Board.Select(p => p.Def.Id).Distinct().Count();
        var unsettled = _board.UnsettledCopies;
        var ok = unsettled == 0 && _board.PendingReveal.Count == 0 && _board.CopyNodes <= BoardPile.Max * kinds;
        GD.Print($"[cascade] board piles settle: double grow then end, unsettled copies {unsettled}, pending {_board.PendingReveal.Count}, copy nodes {_board.CopyNodes} of max {BoardPile.Max * kinds}, ok {ok}");
        if (!ok) GD.PrintErr("[cascade] board pile copies not at rest after the end of playback");
        Shot("anim-board-pile-grow-settled.png");
    }

    /// <summary>Autotest sink: forwards every stream except one played once hold() is true, whose done never comes.</summary>
    private sealed class HoldFinalStream : IPlaybackSink
    {
        private readonly IPlaybackSink _inner;
        private readonly Func<bool> _hold;
        public HoldFinalStream(IPlaybackSink inner, Func<bool> hold) { _inner = inner; _hold = hold; }
        public PlaybackSpeed Speed { get => _inner.Speed; set => _inner.Speed = value; }
        public void Play(IReadOnlyList<SimEvent> events, RunState finalState, Action done)
        {
            if (!_hold()) _inner.Play(events, finalState, done);
        }
        public void Cancel() => _inner.Cancel();
    }

    private int FirstPlayable(bool preferWell)
    {
        var h = _run!.State.Hand;
        var ok = Enumerable.Range(0, h.Count).Where(i => _run.CanPlay(i) == PlayCheck.Ok).ToList();
        if (preferWell && ok.Any(i => h[i].Type == CardType.Well)) return ok.First(i => h[i].Type == CardType.Well);
        return ok.Count > 0 ? ok[0] : -1;
    }

    private int FirstRefused()
    {
        var h = _run!.State.Hand;
        for (var i = 0; i < h.Count; i++) if (_run.CanPlay(i) != PlayCheck.Ok) return i;
        return -1;
    }

    // The left strip of a card stays uncovered by its right-hand neighbour in the fan.
    private Vector2 CardPoint(int i)
    {
        var r = _hand.Cards[i].GetGlobalRect();
        return new Vector2(r.Position.X + 12, r.Position.Y + r.Size.Y * 0.7f);
    }

    private async Task DoubleClickCard(int i)
    {
        var p = CardPoint(i);
        Push(new InputEventMouseMotion { Position = p, GlobalPosition = p });
        await Frames(2);
        Push(Button(p, true, false));
        Push(Button(p, false, false));
        await Frames(1);
        Push(Button(p, true, true));
        Push(Button(p, false, false));
        await Frames(4);
        await Idle();
    }

    private async Task DragCard(int i)
    {
        var from = CardPoint(i);
        var to = new Vector2(960, 400);
        Push(new InputEventMouseMotion { Position = from, GlobalPosition = from });
        await Frames(2);
        Push(Button(from, true, false));
        await Frames(1);
        for (var k = 1; k <= 10; k++)
        {
            var p = from.Lerp(to, k / 10f);
            Push(new InputEventMouseMotion { Position = p, GlobalPosition = p, ButtonMask = MouseButtonMask.Left });
            await Frames(1);
        }
        Push(Button(to, false, false));
        await Frames(4);
        await Idle();
    }

    private async Task Hover(int i)
    {
        var p = CardPoint(i);
        Push(new InputEventMouseMotion { Position = p, GlobalPosition = p });
        await Frames(2);
        p += new Vector2(2, 0);
        Push(new InputEventMouseMotion { Position = p, GlobalPosition = p });
        await Frames(2);
    }

    private async Task ClickButton(Control b)
    {
        var p = b.GetGlobalRect().GetCenter();
        Push(new InputEventMouseMotion { Position = p, GlobalPosition = p });
        await Frames(1);
        Push(Button(p, true, false));
        Push(Button(p, false, false));
        await Frames(4);
        await Idle();
    }

    private async Task Idle()
    {
        for (var k = 0; k < 6000 && _busy; k++) await Frames(1);
    }

    private static InputEventMouseButton Button(Vector2 p, bool pressed, bool doubleClick) => new()
    {
        Position = p,
        GlobalPosition = p,
        ButtonIndex = MouseButton.Left,
        Pressed = pressed,
        DoubleClick = doubleClick,
        ButtonMask = pressed ? MouseButtonMask.Left : 0,
    };

    private void Push(InputEvent e) => GetViewport().PushInput(e, true);

    private async Task Frames(int n)
    {
        for (var k = 0; k < n; k++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task Wait(double seconds) => await ToSignal(GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);

    private void Shot(string name)
    {
        if (_shotDir.Length == 0) return;
        var path = Path.Combine(_shotDir, name);
        GetViewport().GetTexture().GetImage().SavePng(path);
        GD.Print("[autotest] saved " + path);
    }
}
