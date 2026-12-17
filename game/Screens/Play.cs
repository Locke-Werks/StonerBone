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

    private bool _ready, _busy, _auto, _usedAuto, _finished;
    private int _generation; // bumped per run so a pending Auto step from an old run does nothing
    private int _chain;
    private bool _autotest;
    private string _shotDir = "";

    public Run? CurrentRun => _run;
    public IPlaybackSink Sink => _sink;

    public override void _Ready()
    {
        _pool = CardPool.LoadEmbedded();

        foreach (var a in OS.GetCmdlineUserArgs())
        {
            if (a == "--autotest") _autotest = true;
            else if (a.StartsWith("--shots=")) _shotDir = a.Substring(8);
        }
        // An automated run must not touch the player's real records.
        var testRoot = Path.Combine(Path.GetTempPath(), "StonerBone-autotest");
        if (_autotest && Directory.Exists(testRoot)) Directory.Delete(testRoot, true); // fresh records each test run
        _store = _autotest
            ? new SaveStore(testRoot)
            : new SaveStore();
        _sink = new InstantPlayback(_ => RefreshAll());

        BuildUi();
        _ready = true;

        if (_deck != null) Start(_deck);
        else Start(DefaultDeck(_pool));

        if (_autotest) _ = RunAutotest();
    }

    /// <summary>Begins a new run with this deck and a fresh random seed.</summary>
    public void Start(Deck deck)
    {
        _deck = deck;
        if (!_ready) return; // started from _Ready
        var seed = (ulong)Random.Shared.NextInt64(long.MinValue, long.MaxValue);
        _run = Run.Start(deck.Expand(_pool), seed, _pool.ById.Values);
        _busy = false;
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
        _hand.HoverReason += r => { if (!_busy) _status.Text = r; };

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

        BuildResults();
    }

    private void BuildResults()
    {
        _results = new Control { Visible = false, ZIndex = 300 };
        AddChild(_results);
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
        _hand.SetHand(s.Hand, i => _run.CanPlay(i), s.Charge);
    }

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
        Route(_run.Play(index), null);
    }

    private void EndTurn()
    {
        if (_busy || _run == null || _run.IsOver) return;
        _status.Text = "";
        Route(_run.EndTurn(), null);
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

    private void StepAuto()
    {
        if (!_auto || _busy || _run == null || _run.IsOver || _deck == null) return;
        _usedAuto = true;
        Route(AutoPlayer.PlayTurn(_run, _deck), ScheduleAuto);
    }

    private void ScheduleAuto()
    {
        if (!_auto || _run == null || _run.IsOver) return;
        var gen = _generation;
        GetTree().CreateTimer(AutoPause).Timeout += () => { if (gen == _generation) StepAuto(); };
    }

    private void Route(IReadOnlyList<SimEvent> events, Action? then)
    {
        _busy = true;
        _chain = events.Count(e => e is TriggerFired);
        var run = _run!;
        _sink.Play(events, run.State, () =>
        {
            _busy = false;
            if (run != _run) return; // a new run started meanwhile
            RefreshAll();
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
            AddLine($"{name}:  {dmg.ToDisplay()} damage,  {life.ToDisplay()} life", 28, new Color("d8dbe6"));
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
            GD.Print($"[autotest] end turn -> turn {_run.State.Turn}, damage {_run.State.Damage.ToDisplay()}, life {_run.State.Life.ToDisplay()}");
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
