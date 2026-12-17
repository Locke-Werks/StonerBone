using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Godot;
using StonerBone.Core.Auto;
using StonerBone.Core.Cards;
using StonerBone.Core.Persist;
using StonerBone.Core.Sim;

namespace StonerBone.Game.Screens;

/// <summary>
/// Entry scene. Owns the router that swaps the other screens in and out.
/// Run with `-- --autotest --shotdir=DIR`: uses a temp SaveStore, completes two Auto runs through
/// Core, then screenshots the menu, the deck picker, Records and an expanded run.
/// </summary>
public partial class MainMenu : Control
{
    public const string StarterName = "Starter Machine";

    private CardPool _pool = null!;
    private SaveStore _store = null!;
    private ScreenRouter _router = null!;
    private Control _menu = null!;
    private Control _picker = null!;
    private VBoxContainer _pickerList = null!;
    private bool _autotest;
    private string _shotDir = "";

    public override void _Ready()
    {
        var args = OS.GetCmdlineUserArgs();
        _autotest = args.Contains("--autotest");
        var shotArg = args.FirstOrDefault(a => a.StartsWith("--shotdir="));
        if (shotArg != null) _shotDir = shotArg["--shotdir=".Length..].Replace('\\', '/');

        _pool = CardPool.LoadEmbedded();
        _store = _autotest
            ? new SaveStore(Path.Combine(Path.GetTempPath(), "StonerBone-menutest-" + Guid.NewGuid().ToString("N")))
            : new SaveStore();

        Theme = new Theme { DefaultFontSize = 32 };
        BuildUi();
        SeedStarterIfEmpty();
        if (_autotest) _ = RunAutotest();
        // An exported build cannot be told to start in Play.tscn, so route there for Play's own test.
        else if (args.Contains("--autotest-cascade")) StartPlay(LoadSortedDecks()[0]);
    }

    private static void Fill(Control c)
    {
        c.AnchorLeft = 0; c.AnchorTop = 0; c.AnchorRight = 1; c.AnchorBottom = 1;
        c.OffsetLeft = 0; c.OffsetTop = 0; c.OffsetRight = 0; c.OffsetBottom = 0;
    }

    private void BuildUi()
    {
        Fill(this);
        var bg = new ColorRect { Color = new Color("0e0f15"), MouseFilter = MouseFilterEnum.Ignore };
        Fill(bg);
        AddChild(bg);

        _menu = new CenterContainer();
        Fill(_menu);
        AddChild(_menu);
        var col = new VBoxContainer { CustomMinimumSize = new Vector2(620, 0) };
        col.AddThemeConstantOverride("separation", 22);
        _menu.AddChild(col);

        var title = new Label { Text = "StonerBone", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 112);
        title.AddThemeColorOverride("font_color", new Color("9be37a"));
        col.AddChild(title);
        var tag = new Label { Text = "Ten turns. Watch it go.", HorizontalAlignment = HorizontalAlignment.Center };
        tag.AddThemeColorOverride("font_color", new Color("9fa6b8"));
        col.AddChild(tag);
        col.AddChild(new Control { CustomMinimumSize = new Vector2(0, 30) });

        col.AddChild(MenuButton("Play", OpenPicker));
        col.AddChild(MenuButton("Decks", OpenDecks));
        col.AddChild(MenuButton("Records", () => OpenRecords()));
        col.AddChild(MenuButton("Quit", () => GetTree().Quit()));

        _router = new ScreenRouter();
        AddChild(_router);

        BuildPicker();
    }

    private static Button MenuButton(string text, Action onPressed)
    {
        var b = new Button { Text = text, CustomMinimumSize = new Vector2(0, 96), FocusMode = FocusModeEnum.None };
        b.AddThemeFontSizeOverride("font_size", 44);
        b.Pressed += onPressed;
        return b;
    }

    private void BuildPicker()
    {
        _picker = new Control { Visible = false, ZIndex = 50 };
        Fill(_picker);
        AddChild(_picker);
        var dim = new ColorRect { Color = new Color(0, 0, 0, 0.75f) };
        Fill(dim);
        _picker.AddChild(dim);
        var center = new CenterContainer();
        Fill(center);
        _picker.AddChild(center);

        var panel = new PanelContainer { CustomMinimumSize = new Vector2(900, 0) };
        var style = new StyleBoxFlat { BgColor = new Color("1a1c26"), BorderColor = new Color("9be37a") };
        style.SetBorderWidthAll(4);
        style.SetCornerRadiusAll(20);
        style.SetContentMarginAll(32);
        panel.AddThemeStyleboxOverride("panel", style);
        center.AddChild(panel);

        var v = new VBoxContainer();
        v.AddThemeConstantOverride("separation", 14);
        panel.AddChild(v);
        var head = new Label { Text = "Pick a deck", HorizontalAlignment = HorizontalAlignment.Center };
        head.AddThemeFontSizeOverride("font_size", 48);
        head.AddThemeColorOverride("font_color", new Color("f5d76e"));
        v.AddChild(head);

        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(0, 520),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        v.AddChild(scroll);
        _pickerList = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _pickerList.AddThemeConstantOverride("separation", 10);
        scroll.AddChild(_pickerList);

        var cancel = new Button { Text = "Cancel", CustomMinimumSize = new Vector2(0, 76), FocusMode = FocusModeEnum.None };
        cancel.Pressed += () => _picker.Visible = false;
        v.AddChild(cancel);
    }

    // ---------------------------------------------------------------- navigation

    private void ShowMenu()
    {
        _router.Clear();
        _picker.Visible = false;
        _menu.Visible = true;
    }

    private void ShowScreen(Control screen)
    {
        _picker.Visible = false;
        _menu.Visible = false;
        _router.Show(screen);
    }

    private List<Deck> LoadSortedDecks()
    {
        var result = _store.LoadDecks(_pool);
        foreach (var w in result.Warnings) GD.PushWarning(w);
        return result.Decks.OrderBy(d => d.Name == StarterName ? 0 : 1)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void OpenPicker()
    {
        foreach (var c in _pickerList.GetChildren()) c.QueueFree();
        var decks = LoadSortedDecks();
        if (decks.Count == 0)
            _pickerList.AddChild(new Label { Text = "No saved decks. Build one in Decks." });
        foreach (var d in decks)
        {
            var v = d.Validate(_pool);
            var b = new Button
            {
                Text = v.IsValid ? $"{d.Name}    {d.Size} cards" : $"{d.Name}    {d.Size} cards, not playable",
                Alignment = HorizontalAlignment.Left,
                CustomMinimumSize = new Vector2(0, 84),
                Disabled = !v.IsValid,
                FocusMode = FocusModeEnum.None,
            };
            b.AddThemeFontSizeOverride("font_size", 36);
            var deck = d;
            b.Pressed += () => StartPlay(deck);
            _pickerList.AddChild(b);
        }
        _picker.Visible = true;
    }

    private void StartPlay(Deck deck)
    {
        var scene = GD.Load<PackedScene>("res://Screens/Play.tscn");
        var play = scene.Instantiate<Play>();
        play.BackRequested = ShowMenu;
        play.Start(deck);          // stored until _Ready, which starts the run once
        ShowScreen(play);
    }

    private void OpenDecks()
    {
        var scene = GD.Load<PackedScene>("res://Screens/DeckBuilder.tscn");
        var builder = scene.Instantiate<DeckBuilder>();
        builder.PlayRequested += StartPlay;
        builder.BackRequested += ShowMenu;
        ShowScreen(builder);
    }

    private Records OpenRecords()
    {
        var scene = GD.Load<PackedScene>("res://Screens/Records.tscn");
        var rec = scene.Instantiate<Records>();
        rec.Setup(_store, _pool);
        rec.BackRequested = ShowMenu;
        ShowScreen(rec);
        return rec;
    }

    // ---------------------------------------------------------------- first launch

    private sealed record StarterFile(string Id, string Name, Dictionary<string, int> Counts, Dictionary<string, AutoPriority>? Priorities);

    // Same data and store path as DeckBuilder, so Play works before the deck editor was ever opened.
    private void SeedStarterIfEmpty()
    {
        if (_store.LoadDecks(_pool).Decks.Count > 0) return;
        try
        {
            var text = Godot.FileAccess.GetFileAsString(DeckBuilder.StarterPath);
            var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            opts.Converters.Add(new JsonStringEnumConverter());
            var f = JsonSerializer.Deserialize<StarterFile>(text, opts) ?? throw new InvalidDataException("empty");
            var counts = f.Counts.Where(kv => _pool.ById.ContainsKey(kv.Key) && kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value);
            var prios = (f.Priorities ?? new()).Where(kv => counts.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
            _store.SaveDeck(new Deck(f.Id, f.Name, counts, prios));
        }
        catch (Exception e)
        {
            GD.PushError($"Could not seed Starter Machine: {e.Message}");
        }
    }

    // ---------------------------------------------------------------- autotest

    private async Task RunAutotest()
    {
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); GD.Print((ok ? "PASS " : "FAIL ") + what); }

        await Frames(10);
        var decks = LoadSortedDecks();
        Check(decks.Count > 0 && decks[0].Name == StarterName, "Starter Machine seeded and listed first");
        var deck = decks[0];
        Shot("task-13-menu.png");

        OpenPicker();
        await Frames(8);
        Shot("task-13-picker.png");
        _picker.Visible = false;

        Check(_store.LoadRuns(deck.Id).Count == 0, "no runs before playing");
        var damages = new List<StonerBone.Core.Num>();
        foreach (var seed in new ulong[] { 111UL, 4242UL })
        {
            var run = Run.Start(deck.Expand(_pool), seed, _pool.ById.Values);
            for (var t = 0; t < 20 && !run.IsOver; t++) AutoPlayer.PlayTurn(run, deck);
            Check(run.IsOver, $"auto run seed {seed} finished");
            var log = run.ToLog(deck.Id, true);
            _store.AppendRun(log);
            damages.Add(log.Result.Damage.Total);
            var best = _store.Best(deck.Id, r => r.Damage)!;
            GD.Print($"run seed {seed}: damage {Records.Stat(log.Result.Damage)}, life {Records.Stat(log.Result.Life)}; best damage now {Records.Stat(best.Damage)} (seed {best.Seed})");
        }
        Check(_store.LoadRuns(deck.Id).Count == 2, "both runs logged");

        var rec = OpenRecords();
        await Frames(10);
        Check(rec.RunCount == 2, $"Records lists both runs (got {rec.RunCount})");
        Check(rec.BestDamageText.StartsWith("Best damage  ") && !rec.BestDamageText.EndsWith("none"), "best damage shown: " + rec.BestDamageText);
        Shot("task-13-records.png");

        rec.Expand(0);
        await Frames(10);
        Shot("task-13-records-expanded.png");

        ShowMenu();
        await Frames(3);
        Check(_menu.Visible && _router.Current == null, "Back returns to the menu");

        GD.Print(failures.Count == 0 ? "AUTOTEST OK" : $"AUTOTEST FAILED: {failures.Count}");
        try { Directory.Delete(_store.Root, recursive: true); } catch (IOException) { }
        GetTree().Quit(failures.Count == 0 ? 0 : 1);
    }

    private async Task Frames(int n)
    {
        for (var i = 0; i < n; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private void Shot(string file)
    {
        if (_shotDir.Length == 0) return;
        var dir = _shotDir.TrimEnd('/');
        GetViewport().GetTexture().GetImage().SavePng(dir + "/" + file);
        GD.Print("shot " + dir + "/" + file);
    }
}
