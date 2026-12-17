using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using StonerBone.Core;
using StonerBone.Core.Cards;
using StonerBone.Core.Persist;

namespace StonerBone.Game.Screens;

/// <summary>
/// Per-deck records: best damage, best life, and the last 20 runs, each expandable to the
/// per-card contribution behind its totals.
/// </summary>
public partial class Records : Control
{
    private const int MaxRuns = 20;

    public Action? BackRequested;

    private SaveStore _store = null!;
    private CardPool _pool = null!;
    private readonly List<Deck> _decks = new();
    private string? _selectedDeckId;

    private OptionButton _picker = null!;
    private Label _bestDamage = null!, _bestLife = null!, _empty = null!;
    private VBoxContainer _runList = null!;
    private readonly List<(Button Header, Control Body)> _rows = new();

    public void Setup(SaveStore store, CardPool pool, string? selectDeckId = null)
    {
        _store = store;
        _pool = pool;
        _selectedDeckId = selectDeckId;
    }

    public override void _Ready()
    {
        Theme = new Theme { DefaultFontSize = 30 };

        var bg = new ColorRect { Color = new Color("0e0f15"), MouseFilter = MouseFilterEnum.Ignore };
        Fill(bg);
        AddChild(bg);

        var margin = new MarginContainer();
        Fill(margin);
        foreach (var side in new[] { "left", "right", "top", "bottom" })
            margin.AddThemeConstantOverride("margin_" + side, 36);
        AddChild(margin);

        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", 20);
        margin.AddChild(root);

        var top = new HBoxContainer();
        top.AddThemeConstantOverride("separation", 20);
        root.AddChild(top);
        var back = new Button { Text = "Back", CustomMinimumSize = new Vector2(180, 72), FocusMode = FocusModeEnum.None };
        back.Pressed += () => BackRequested?.Invoke();
        top.AddChild(back);
        var title = new Label { Text = "Records", VerticalAlignment = VerticalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 56);
        title.AddThemeColorOverride("font_color", new Color("f5d76e"));
        top.AddChild(title);
        top.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _picker = new OptionButton { CustomMinimumSize = new Vector2(520, 72), FocusMode = FocusModeEnum.None };
        _picker.AddThemeFontSizeOverride("font_size", 32);
        _picker.ItemSelected += i => { _selectedDeckId = _decks[(int)i].Id; Rebuild(); };
        top.AddChild(_picker);

        var bests = new HBoxContainer();
        bests.AddThemeConstantOverride("separation", 60);
        root.AddChild(bests);
        _bestDamage = BigLabel(new Color("ff8f7a"));
        _bestLife = BigLabel(new Color("8ef0a0"));
        bests.AddChild(_bestDamage);
        bests.AddChild(_bestLife);

        var sub = new Label { Text = $"Last {MaxRuns} runs, newest first. Click a run for its cards." };
        sub.AddThemeColorOverride("font_color", new Color("9fa6b8"));
        root.AddChild(sub);

        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        root.AddChild(scroll);
        var inner = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        inner.AddThemeConstantOverride("separation", 8);
        scroll.AddChild(inner);
        _empty = new Label { Text = "No runs yet for this deck." };
        _empty.AddThemeColorOverride("font_color", new Color("a9afc2"));
        inner.AddChild(_empty);
        _runList = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _runList.AddThemeConstantOverride("separation", 8);
        inner.AddChild(_runList);

        LoadDecks();
        Rebuild();
    }

    private static void Fill(Control c)
    {
        c.AnchorLeft = 0; c.AnchorTop = 0; c.AnchorRight = 1; c.AnchorBottom = 1;
        c.OffsetLeft = 0; c.OffsetTop = 0; c.OffsetRight = 0; c.OffsetBottom = 0;
    }

    private static Label BigLabel(Color color)
    {
        var l = new Label();
        l.AddThemeFontSizeOverride("font_size", 46);
        l.AddThemeColorOverride("font_color", color);
        return l;
    }

    private void LoadDecks()
    {
        _decks.Clear();
        var loaded = _store.LoadDecks(_pool).Decks;
        // Starter Machine first, the rest by name.
        _decks.AddRange(loaded.OrderBy(d => d.Name == MainMenu.StarterName ? 0 : 1)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase));
        _picker.Clear();
        foreach (var d in _decks) _picker.AddItem(d.Name);
        var index = _selectedDeckId == null ? 0 : Math.Max(0, _decks.FindIndex(d => d.Id == _selectedDeckId));
        if (_decks.Count > 0)
        {
            _picker.Selected = index;
            _selectedDeckId = _decks[index].Id;
        }
    }

    private void Rebuild()
    {
        foreach (var c in _runList.GetChildren()) c.QueueFree();
        _rows.Clear();

        if (_selectedDeckId == null)
        {
            _bestDamage.Text = "Best damage  none";
            _bestLife.Text = "Best life  none";
            _empty.Text = "No saved decks.";
            _empty.Visible = true;
            return;
        }

        var best = _store.Best(_selectedDeckId, r => r.Damage);
        var bestLife = _store.Best(_selectedDeckId, r => r.Life);
        _bestDamage.Text = "Best damage  " + (best == null ? "none" : Stat(best.Damage));
        _bestLife.Text = "Best life  " + (bestLife == null ? "none" : Stat(bestLife.Life));

        var runs = _store.LoadRuns(_selectedDeckId).OrderByDescending(r => r.Result.At).Take(MaxRuns).ToList();
        _empty.Text = "No runs yet for this deck.";
        _empty.Visible = runs.Count == 0;
        foreach (var log in runs) _runList.AddChild(MakeRun(log));
    }

    public static string Stat(StatResult s) =>
        s.InfiniteTurn is int t ? $"\u221e on turn {t}" : s.Total.ToDisplay();

    private Control MakeRun(RunLog log)
    {
        var r = log.Result;
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 4);

        var auto = r.Auto ? "   Auto" : "";
        var header = new Button
        {
            Text = $"{r.At.ToLocalTime():yyyy-MM-dd HH:mm}    Damage {Stat(r.Damage)}    Life {Stat(r.Life)}    Seed {r.Seed}{auto}",
            Alignment = HorizontalAlignment.Left,
            ToggleMode = true,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(0, 68),
            ClipText = true,
        };
        var body = new VBoxContainer { Visible = false };
        body.AddThemeConstantOverride("separation", 2);
        header.Toggled += on =>
        {
            if (on && body.GetChildCount() == 0) FillBody(body, log);
            body.Visible = on;
        };
        box.AddChild(header);
        box.AddChild(body);
        _rows.Add((header, body));
        return box;
    }

    private void FillBody(VBoxContainer body, RunLog log)
    {
        var panel = new PanelContainer();
        var style = new StyleBoxFlat { BgColor = new Color("1a1c26") };
        style.SetCornerRadiusAll(8);
        style.SetContentMarginAll(16);
        panel.AddThemeStyleboxOverride("panel", style);
        body.AddChild(panel);
        var list = new VBoxContainer();
        list.AddThemeConstantOverride("separation", 4);
        panel.AddChild(list);

        var cards = CardContributions(log);
        if (cards.Count == 0)
        {
            list.AddChild(new Label { Text = "No card dealt damage or gained life." });
            return;
        }
        foreach (var (id, dmg, life) in cards)
        {
            var name = _pool.ById.TryGetValue(id, out var d) ? d.Name : id;
            var row = new HBoxContainer();
            var n = new Label { Text = name, SizeFlagsHorizontal = SizeFlags.ExpandFill, ClipText = true };
            var dl = new Label { Text = $"{dmg.ToDisplay()} damage", CustomMinimumSize = new Vector2(380, 0),
                HorizontalAlignment = HorizontalAlignment.Right };
            dl.AddThemeColorOverride("font_color", new Color("ff8f7a"));
            var ll = new Label { Text = $"{life.ToDisplay()} life", CustomMinimumSize = new Vector2(340, 0),
                HorizontalAlignment = HorizontalAlignment.Right };
            ll.AddThemeColorOverride("font_color", new Color("8ef0a0"));
            row.AddChild(n);
            row.AddChild(dl);
            row.AddChild(ll);
            list.AddChild(row);
        }
    }

    /// <summary>Every card that contributed, ranked by damage then life.</summary>
    public static List<(string Id, Num Damage, Num Life)> CardContributions(RunLog log) =>
        log.DamageByCard.Keys.Union(log.LifeByCard.Keys)
            .Select(id => (Id: id,
                Damage: log.DamageByCard.TryGetValue(id, out var dv) ? dv : Num.Zero,
                Life: log.LifeByCard.TryGetValue(id, out var lv) ? lv : Num.Zero))
            .Where(t => t.Damage > Num.Zero || t.Life > Num.Zero)
            .OrderByDescending(t => t.Damage).ThenByDescending(t => t.Life).ThenBy(t => t.Id, StringComparer.Ordinal)
            .ToList();

    /// <summary>Test hook: opens the nth run row.</summary>
    public void Expand(int index)
    {
        if (index < _rows.Count) _rows[index].Header.ButtonPressed = true;
    }

    public int RunCount => _rows.Count;
    public string BestDamageText => _bestDamage.Text;
}
