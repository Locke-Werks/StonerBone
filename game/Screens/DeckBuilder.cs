using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using StonerBone.Core.Auto;
using StonerBone.Core.Cards;
using StonerBone.Core.Persist;
using StonerBone.Core.Sim;
using StonerBone.Game.Art;
using StonerBone.Game.Screens.DeckBuilding;

namespace StonerBone.Game.Screens;

/// <summary>
/// Deck editor. Left: the pool as a filterable grid (click adds one, right-click removes one).
/// Right: the deck list with counts, Auto priority, charge curve and validity.
/// Run with `-- --autotest` to round-trip a 61-card deck through a temp SaveStore and save screenshots.
/// </summary>
public partial class DeckBuilder : Control
{
    /// <summary>Raised with the current deck when the player presses Play. A C# event because Deck is not a Variant.</summary>
    public event Action<Deck>? PlayRequested;

    [Signal] public delegate void BackRequestedEventHandler();

    public const string StarterPath = "res://Data/starter_machine.json";
    private string _shotDir = "user://";

    private const float TileScale = 0.75f;
    private static readonly Vector2 TileSize = CardView.CardSize * TileScale;
    private const float PreviewScale = 1.25f;
    private const int UiFont = 26;

    private CardPool _pool = null!;
    private SaveStore _store = null!;
    private PackedScene _cardScene = null!;
    private readonly List<Deck> _decks = new();

    // The deck being edited.
    private string _deckId = "";
    private readonly Dictionary<string, int> _counts = new();
    private readonly Dictionary<string, AutoPriority> _priorities = new();
    private bool _dirty;

    private OptionButton _deckPicker = null!, _typeFilter = null!, _effectFilter = null!;
    private LineEdit _nameEdit = null!, _search = null!;
    private Label _status = null!, _total = null!, _validity = null!;
    private HFlowContainer _grid = null!;
    private VBoxContainer _deckList = null!;
    private CurveChart _curve = null!;
    private CardView _preview = null!;
    private readonly Dictionary<string, (Control Tile, Label Badge)> _tiles = new();

    private bool _autotest;

    public override void _Ready()
    {
        var args = OS.GetCmdlineUserArgs();
        _autotest = args.Contains("--autotest");
        var shotArg = args.FirstOrDefault(a => a.StartsWith("--shotdir="));
        if (shotArg != null)
        {
            _shotDir = shotArg["--shotdir=".Length..].Replace('\\', '/');
            if (!_shotDir.EndsWith('/')) _shotDir += "/";
        }
        _pool = CardPool.LoadEmbedded();
        _store = _autotest
            ? new SaveStore(Path.Combine(Path.GetTempPath(), "StonerBone-autotest-" + Guid.NewGuid().ToString("N")))
            : new SaveStore();
        _cardScene = GD.Load<PackedScene>("res://Art/CardView.tscn");

        BuildUi();
        SeedStarterIfEmpty();
        ReloadDecks(selectId: null);

        if (_autotest) RunAutotest();
    }

    // ---------------------------------------------------------------- layout

    private void BuildUi()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        var theme = new Theme { DefaultFontSize = UiFont };
        Theme = theme;

        var bg = new ColorRect { Color = new Color("0e0f15"), MouseFilter = MouseFilterEnum.Ignore };
        bg.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(bg);

        var margin = new MarginContainer();
        margin.SetAnchorsPreset(LayoutPreset.FullRect);
        foreach (var side in new[] { "left", "right", "top", "bottom" })
            margin.AddThemeConstantOverride("margin_" + side, 24);
        AddChild(margin);

        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", 18);
        margin.AddChild(root);

        // Top bar
        var top = new HBoxContainer();
        top.AddThemeConstantOverride("separation", 12);
        root.AddChild(top);
        top.AddChild(MakeButton("Back", Back));
        _deckPicker = new OptionButton { CustomMinimumSize = new Vector2(340, 64), FitToLongestItem = false };
        _deckPicker.ItemSelected += i => SelectDeck((int)i);
        top.AddChild(_deckPicker);
        _nameEdit = new LineEdit { CustomMinimumSize = new Vector2(340, 64), PlaceholderText = "Deck name" };
        _nameEdit.TextChanged += _ => MarkDirty();
        top.AddChild(_nameEdit);
        top.AddChild(MakeButton("New", NewDeck));
        top.AddChild(MakeButton("Save", () => Save()));
        top.AddChild(MakeButton("Save As", () => SaveAs()));
        top.AddChild(MakeButton("Delete", Delete));
        _status = new Label { SizeFlagsHorizontal = SizeFlags.ExpandFill, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        _status.AddThemeColorOverride("font_color", new Color("9fa6b8"));
        top.AddChild(_status);
        var play = MakeButton("Play", Play);
        play.CustomMinimumSize = new Vector2(180, 64);
        play.AddThemeFontSizeOverride("font_size", 32);
        play.AddThemeColorOverride("font_color", new Color("9be37a"));
        top.AddChild(play);

        var body = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 24);
        root.AddChild(body);

        // Left: pool
        var left = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1.55f };
        left.AddThemeConstantOverride("separation", 12);
        body.AddChild(left);

        var filters = new HBoxContainer();
        filters.AddThemeConstantOverride("separation", 12);
        left.AddChild(filters);
        _search = new LineEdit { PlaceholderText = "Search name or rules text", SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 60), ClearButtonEnabled = true };
        _search.TextChanged += _ => ApplyFilters();
        filters.AddChild(_search);

        _typeFilter = new OptionButton { CustomMinimumSize = new Vector2(200, 60) };
        _typeFilter.AddItem("All types");
        foreach (var t in Enum.GetValues<CardType>()) _typeFilter.AddItem(t.ToString());
        _typeFilter.ItemSelected += _ => ApplyFilters();
        filters.AddChild(_typeFilter);

        _effectFilter = new OptionButton { CustomMinimumSize = new Vector2(260, 60) };
        _effectFilter.AddItem("All effects");
        _effectFilter.AddItem("Converts");
        foreach (var k in Enum.GetValues<EffectKind>()) _effectFilter.AddItem(Spaced(k.ToString()));
        _effectFilter.ItemSelected += _ => ApplyFilters();
        filters.AddChild(_effectFilter);

        var poolScroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        left.AddChild(poolScroll);
        _grid = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _grid.AddThemeConstantOverride("h_separation", 12);
        _grid.AddThemeConstantOverride("v_separation", 12);
        poolScroll.AddChild(_grid);

        foreach (var def in _pool.ById.Values.OrderBy(d => d.Type).ThenBy(d => d.Cost).ThenBy(d => d.Name, StringComparer.Ordinal))
            _grid.AddChild(MakeTile(def));

        // Right: deck
        var right = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1f };
        right.AddThemeConstantOverride("separation", 10);
        body.AddChild(right);

        _total = new Label();
        _total.AddThemeFontSizeOverride("font_size", 34);
        right.AddChild(_total);
        _validity = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        right.AddChild(_validity);
        var curveTitle = new Label { Text = "Charge curve" };
        curveTitle.AddThemeColorOverride("font_color", new Color("9fa6b8"));
        right.AddChild(curveTitle);
        _curve = new CurveChart();
        right.AddChild(_curve);

        var deckScroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        right.AddChild(deckScroll);
        _deckList = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _deckList.AddThemeConstantOverride("separation", 6);
        deckScroll.AddChild(_deckList);

        // Hover preview floats above everything.
        _preview = _cardScene.Instantiate<CardView>();
        _preview.Scale = new Vector2(PreviewScale, PreviewScale);
        _preview.Visible = false;
        _preview.MouseFilter = MouseFilterEnum.Ignore;
        _preview.ZIndex = 10;
        AddChild(_preview);
    }

    private Button MakeButton(string text, Action onPressed)
    {
        var b = new Button { Text = text, CustomMinimumSize = new Vector2(130, 64), FocusMode = FocusModeEnum.None };
        b.Pressed += onPressed;
        return b;
    }

    private Control MakeTile(CardDef def)
    {
        var tile = new Control { CustomMinimumSize = TileSize, Size = TileSize, TooltipText = "" };
        var view = _cardScene.Instantiate<CardView>();
        view.Scale = new Vector2(TileScale, TileScale);
        view.Ready += () => FitName(view, def);
        view.MouseFilter = MouseFilterEnum.Ignore;
        tile.AddChild(view);
        view.Bind(def);

        var badge = new Label { Visible = false, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Position = new Vector2(TileSize.X - 68, 140),
            Size = new Vector2(56, 40), MouseFilter = MouseFilterEnum.Ignore };
        badge.AddThemeFontSizeOverride("font_size", 28);
        var badgeBg = new StyleBoxFlat { BgColor = new Color("9be37a") };
        badgeBg.SetCornerRadiusAll(10);
        badge.AddThemeStyleboxOverride("normal", badgeBg);
        badge.AddThemeColorOverride("font_color", new Color("10140c"));
        tile.AddChild(badge);

        // One hit area on top, so the card's own children never swallow clicks.
        var hit = new Control { MouseFilter = MouseFilterEnum.Stop, MouseDefaultCursorShape = CursorShape.PointingHand };
        hit.SetAnchorsPreset(LayoutPreset.FullRect);
        hit.GuiInput += e => OnCardInput(def, e);
        hit.MouseEntered += () => ShowPreview(def, tile);
        hit.MouseExited += HidePreview;
        tile.AddChild(hit);

        _tiles[def.Id] = (tile, badge);
        return tile;
    }

    // CardView's title clips long names; on a pool tile shrink the font until the whole name fits.
    private static void FitName(CardView view, CardDef def)
    {
        var label = view.GetChildren().OfType<Label>().FirstOrDefault();
        if (label == null) return;
        var font = label.GetThemeFont("font");
        var size = label.GetThemeFontSize("font_size");
        while (size > 15 && font.GetStringSize(def.Name, HorizontalAlignment.Left, -1, size).X > label.Size.X - 4) size--;
        label.AddThemeFontSizeOverride("font_size", size);
    }

    private static readonly AutoPriority[] PriorityItems =
        { AutoPriority.First, AutoPriority.Normal, AutoPriority.Hold, AutoPriority.Last };

    private void OnCardInput(CardDef def, InputEvent e)
    {
        if (e is not InputEventMouseButton { Pressed: true } mb) return;
        if (mb.ButtonIndex == MouseButton.Left) AddCard(def.Id, 1);
        else if (mb.ButtonIndex == MouseButton.Right) AddCard(def.Id, -1);
        else return;
        AcceptEvent();
    }

    private void ShowPreview(CardDef def, Control anchor)
    {
        _preview.Bind(def);
        var size = CardView.CardSize * PreviewScale;
        var a = anchor.GetGlobalRect();
        var view = GetViewportRect().Size;
        var x = a.End.X + 16;
        if (x + size.X > view.X - 8) x = a.Position.X - size.X - 16;
        var y = Mathf.Clamp(a.Position.Y + a.Size.Y / 2 - size.Y / 2, 8, view.Y - size.Y - 8);
        _preview.GlobalPosition = new Vector2(Mathf.Max(8, x), y);
        _preview.Visible = true;
    }

    private void HidePreview() => _preview.Visible = false;

    // ---------------------------------------------------------------- filters

    private void ApplyFilters()
    {
        var q = _search.Text.Trim();
        var type = _typeFilter.Selected <= 0 ? (CardType?)null : Enum.GetValues<CardType>()[_typeFilter.Selected - 1];
        var effectSel = _effectFilter.Selected;
        foreach (var (id, (tile, _)) in _tiles)
        {
            var def = _pool.ById[id];
            var show = (type is null || def.Type == type)
                && (q.Length == 0 || def.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || def.RulesText.Contains(q, StringComparison.OrdinalIgnoreCase))
                && MatchesEffect(def, effectSel);
            tile.Visible = show;
        }
    }

    private static bool MatchesEffect(CardDef def, int sel)
    {
        if (sel <= 0) return true;
        var effects = def.OnPlay.Concat(def.Triggers.SelectMany(t => t.Effects));
        if (sel == 1) return effects.Any(e => e.AmountFromEvent);
        var kind = Enum.GetValues<EffectKind>()[sel - 2];
        return effects.Any(e => e.Kind == kind);
    }

    private static string Spaced(string pascal) =>
        string.Concat(pascal.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + c : c.ToString()));

    // ---------------------------------------------------------------- deck editing

    private void AddCard(string id, int delta)
    {
        var def = _pool.ById[id];
        _counts.TryGetValue(id, out var n);
        var next = n + delta;
        if (def.Limited && next > 1) { SetStatus($"{def.Name} is Limited: one copy."); return; }
        if (next <= 0)
        {
            if (n == 0) return;
            _counts.Remove(id);
            _priorities.Remove(id);
        }
        else _counts[id] = next;
        MarkDirty();
        RefreshDeck();
    }

    private void SetPriority(string id, AutoPriority p)
    {
        if (p == AutoPriority.Normal) _priorities.Remove(id);
        else _priorities[id] = p;
        MarkDirty();
    }

    private void MarkDirty()
    {
        _dirty = true;
        SetStatus("Unsaved changes");
    }

    private void SetStatus(string text) => _status.Text = text;

    private Deck CurrentDeck() => new(
        _deckId,
        string.IsNullOrWhiteSpace(_nameEdit.Text) ? "Untitled" : _nameEdit.Text.Trim(),
        new Dictionary<string, int>(_counts),
        new Dictionary<string, AutoPriority>(_priorities));

    private void LoadIntoEditor(Deck d)
    {
        _deckId = d.Id;
        _counts.Clear();
        _priorities.Clear();
        foreach (var (k, v) in d.Counts) _counts[k] = v;
        foreach (var (k, v) in d.Priorities) _priorities[k] = v;
        _nameEdit.Text = d.Name;
        _dirty = false;
        RefreshDeck();
    }

    private void RefreshDeck()
    {
        HidePreview(); // the row under the mouse may be rebuilt or gone
        var deck = CurrentDeck();
        var v = deck.Validate(_pool);
        _total.Text = $"{deck.Size} cards   ({Deck.MinSize} to {Deck.MaxSize})";
        _total.AddThemeColorOverride("font_color", v.IsValid ? new Color("9be37a") : new Color("f08a7a"));
        _validity.Text = v.IsValid ? "Ready to play." : string.Join("\n", v.Errors.Take(4));
        _validity.AddThemeColorOverride("font_color", v.IsValid ? new Color("9be37a") : new Color("f0b07a"));

        var cards = _counts.Select(kv => (Def: _pool.ById[kv.Key], Count: kv.Value))
            .OrderBy(c => c.Def.Type).ThenBy(c => c.Def.Cost).ThenBy(c => c.Def.Name, StringComparer.Ordinal).ToList();
        _curve.SetDeck(cards);

        foreach (var (id, (_, badge)) in _tiles)
        {
            badge.Visible = _counts.TryGetValue(id, out var n);
            badge.Text = n.ToString();
        }

        foreach (var c in _deckList.GetChildren()) c.QueueFree();
        foreach (var (def, count) in cards) _deckList.AddChild(MakeRow(def, count));
    }

    private Control MakeRow(CardDef def, int count)
    {
        var panel = new PanelContainer { CustomMinimumSize = new Vector2(0, 60) };
        var style = new StyleBoxFlat { BgColor = new Color("1a1c26") };
        style.SetCornerRadiusAll(8);
        style.ContentMarginLeft = 12;
        style.ContentMarginRight = 8;
        panel.AddThemeStyleboxOverride("panel", style);
        panel.GuiInput += e => OnCardInput(def, e);
        panel.MouseEntered += () => ShowPreview(def, panel);
        panel.MouseExited += HidePreview;

        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 10);
        panel.AddChild(row);

        var countLbl = new Label { Text = $"{count}x", CustomMinimumSize = new Vector2(64, 0),
            VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
        countLbl.AddThemeColorOverride("font_color", new Color("9be37a"));
        row.AddChild(countLbl);

        var costText = def.Type == CardType.Well ? $"+{def.WellCharge}" : def.Cost.ToString();
        var costLbl = new Label { Text = costText, CustomMinimumSize = new Vector2(44, 0),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore };
        costLbl.AddThemeColorOverride("font_color", def.Type == CardType.Well ? new Color("5fb3d9") : new Color("d9a65f"));
        row.AddChild(costLbl);

        var name = new Label { Text = def.Limited ? def.Name + "  (L)" : def.Name, SizeFlagsHorizontal = SizeFlags.ExpandFill,
            VerticalAlignment = VerticalAlignment.Center, ClipText = true, MouseFilter = MouseFilterEnum.Ignore };
        row.AddChild(name);

        var prio = new OptionButton { CustomMinimumSize = new Vector2(150, 52), FocusMode = FocusModeEnum.None,
            TooltipText = "Auto priority" };
        foreach (var p in PriorityItems) prio.AddItem(p.ToString());
        prio.Selected = Array.IndexOf(PriorityItems, _priorities.TryGetValue(def.Id, out var cur) ? cur : AutoPriority.Normal);
        prio.ItemSelected += i => SetPriority(def.Id, PriorityItems[(int)i]);
        row.AddChild(prio);

        var minus = new Button { Text = "-", CustomMinimumSize = new Vector2(52, 52), FocusMode = FocusModeEnum.None };
        minus.Pressed += () => AddCard(def.Id, -1);
        row.AddChild(minus);
        var plus = new Button { Text = "+", CustomMinimumSize = new Vector2(52, 52), FocusMode = FocusModeEnum.None };
        plus.Pressed += () => AddCard(def.Id, 1);
        row.AddChild(plus);
        return panel;
    }

    // ---------------------------------------------------------------- deck files

    private void ReloadDecks(string? selectId)
    {
        var result = _store.LoadDecks(_pool);
        foreach (var w in result.Warnings) GD.PushWarning(w);
        _decks.Clear();
        _decks.AddRange(result.Decks.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase));
        _deckPicker.Clear();
        foreach (var d in _decks) _deckPicker.AddItem(d.Name);

        var index = selectId is null ? -1 : _decks.FindIndex(d => d.Id == selectId);
        if (index < 0 && selectId is null && _decks.Count > 0) index = 0;
        if (index >= 0)
        {
            _deckPicker.Selected = index;
            LoadIntoEditor(_decks[index]);
        }
        else if (selectId is null) NewDeck();
        if (result.Warnings.Count > 0) SetStatus(result.Warnings[0]);
    }

    private void SelectDeck(int index)
    {
        HidePreview();
        var targetId = _decks[index].Id;
        if (!AutoSave())
        {
            _deckPicker.Selected = _decks.FindIndex(d => d.Id == _deckId);
            return;
        }
        ReloadDecks(targetId);
        SetStatus("");
    }

    /// <summary>Saves pending edits instead of discarding them. False when the save failed.</summary>
    private bool AutoSave()
    {
        if (!_dirty) return true;
        if (_deckId.Length == 0 && _counts.Count == 0) return true; // an untouched new deck holds nothing
        return Save();
    }

    private void Back()
    {
        if (!AutoSave()) return;
        EmitSignal(SignalName.BackRequested);
    }

    private void NewDeck()
    {
        _deckId = "";
        _counts.Clear();
        _priorities.Clear();
        _nameEdit.Text = "New Deck";
        _deckPicker.Selected = -1;
        _dirty = true;
        RefreshDeck();
        SetStatus("New deck, not saved yet");
    }

    private bool Save()
    {
        if (_deckId.Length == 0) return SaveAs();
        return Write(CurrentDeck());
    }

    private bool SaveAs()
    {
        var baseName = CurrentDeck().Name;
        var name = baseName;
        for (var i = 1; _decks.Any(d => d.Name == name); i++)
            name = i == 1 ? $"{baseName} copy" : $"{baseName} copy {i}";
        var deck = CurrentDeck() with { Id = UniqueId(name), Name = name };
        if (!Write(deck)) return false;
        _nameEdit.Text = name;
        return true;
    }

    // _deckId only moves to the new deck once the file is on disk.
    private bool Write(Deck deck)
    {
        try { _store.SaveDeck(deck); }
        catch (Exception e)
        {
            SetStatus($"Save failed: {e.Message}");
            GD.PushError($"Save failed for '{deck.Name}': {e}");
            return false;
        }
        _deckId = deck.Id;
        _dirty = false;
        ReloadDecks(deck.Id);
        SetStatus($"Saved {deck.Name}");
        return true;
    }

    private void Delete()
    {
        if (_deckId.Length == 0) { NewDeck(); return; }
        var name = CurrentDeck().Name;
        _store.DeleteDeck(_deckId);
        ReloadDecks(selectId: null);
        SetStatus($"Deleted {name} (moved to decks/.trash)");
    }

    private void Play()
    {
        var deck = CurrentDeck();
        var v = deck.Validate(_pool);
        if (!v.IsValid) { SetStatus(v.Errors[0]); return; }
        if ((_dirty || _deckId.Length == 0) && !Save()) return;
        PlayRequested?.Invoke(CurrentDeck());
    }

    private string UniqueId(string name)
    {
        var slug = new string(name.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        while (slug.Contains("--")) slug = slug.Replace("--", "-");
        if (slug.Length == 0) slug = "deck";
        if (slug.Length > 40) slug = slug[..40].Trim('-');
        if (!SaveStore.IsValidId(slug)) slug = "deck-" + slug; // Con, Aux, Com1 and the like
        var id = slug;
        for (var i = 2; _decks.Any(d => d.Id == id); i++) id = $"{slug}-{i}";
        return id;
    }

    private sealed record StarterFile(string Id, string Name, Dictionary<string, int> Counts, Dictionary<string, AutoPriority>? Priorities);

    private void SeedStarterIfEmpty()
    {
        if (_store.LoadDecks(_pool).Decks.Count > 0) return;
        try
        {
            var text = Godot.FileAccess.GetFileAsString(StarterPath);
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

    private async void RunAutotest()
    {
        var failures = new List<string>();
        void Check(bool ok, string what) { if (!ok) failures.Add(what); GD.Print((ok ? "PASS " : "FAIL ") + what); }

        Check(_decks.Any(d => d.Name == "Starter Machine"), "Starter Machine seeded on first launch");
        var starter = _decks.FirstOrDefault(d => d.Name == "Starter Machine");
        if (starter != null) GD.Print($"starter size {starter.Size}, valid {starter.Validate(_pool).IsValid}");
        await Frames(20);
        Shot("task-12-starter.png");

        // Build a 61-card deck through the same paths the mouse uses.
        NewDeck();
        _nameEdit.Text = "Autotest Sixty One";
        var ids = _pool.ById.Values.OrderBy(d => d.Id, StringComparer.Ordinal).ToList();
        for (var i = 0; CurrentDeck().Size < 61 && i < 10_000; i++) AddCard(ids[i % ids.Count].Id, 1);
        var nonLimited = ids.First(d => !d.Limited).Id;
        AddCard(nonLimited, -1);
        AddCard(nonLimited, 1);
        SetPriority(nonLimited, AutoPriority.Hold); // after the re-add: removing the last copy clears priority
        Check(_priorities.GetValueOrDefault(nonLimited, AutoPriority.Normal) == AutoPriority.Hold, "priority set in editor before save");
        Check(CurrentDeck().Size == 61, $"built deck has 61 cards (got {CurrentDeck().Size})");
        SaveAs();
        var saved = CurrentDeck();

        // A fresh store on the same root stands in for a restart.
        var reloaded = new SaveStore(_store.Root).LoadDecks(_pool).Decks.FirstOrDefault(d => d.Id == saved.Id);
        Check(reloaded != null, "saved deck reloads from a fresh SaveStore");
        if (reloaded != null)
        {
            Check(reloaded.Name == saved.Name, "name round-trips");
            Check(reloaded.Size == 61, "size round-trips");
            Check(reloaded.Counts.Count == saved.Counts.Count && reloaded.Counts.All(kv => saved.Counts.GetValueOrDefault(kv.Key) == kv.Value),
                "counts round-trip");
            Check(reloaded.Priorities.TryGetValue(nonLimited, out var rp) && rp == AutoPriority.Hold, "non-default priority (Hold) round-trips");

            // Play it: a full auto-played run.
            var run = Run.Start(reloaded.Expand(_pool), 12345UL, _pool.ById.Values);
            for (var t = 0; t < 20 && !run.IsOver; t++) AutoPlayer.PlayTurn(run, reloaded);
            var res = run.ToResult(reloaded.Id, auto: true);
            Check(run.IsOver, "reloaded deck plays a full run");
            GD.Print($"run: damage {res.Damage.Total} life {res.Life.Total}");
        }

        // Delete moves to .trash; the deck list stays usable.
        Save();
        await Frames(10);
        var hoverTile = (Control)_grid.GetChild(Math.Min(8, _grid.GetChildCount() - 1));
        var hoverId = _tiles.First(kv => kv.Value.Tile == hoverTile).Key;
        ShowPreview(_pool.ById[hoverId], hoverTile);
        await Frames(10);
        Shot("task-12-deck61.png");
        HidePreview();

        _typeFilter.Selected = 2; // Engine
        _typeFilter.EmitSignal(OptionButton.SignalName.ItemSelected, 2L);
        await Frames(10);
        Shot("task-12-filtered.png");

        var trashBefore = TrashCount();
        Delete();
        Check(TrashCount() == trashBefore + 1, "Delete moves the file to decks/.trash");
        Check(new SaveStore(_store.Root).LoadDecks(_pool).Decks.All(d => d.Id != saved.Id), "deleted deck no longer loads");

        // Save As never reuses a name.
        SelectDeck(_decks.FindIndex(d => d.Name == "Starter Machine"));
        SaveAs();
        Check(CurrentDeck().Name == "Starter Machine copy", $"first Save As is ' copy' (got '{CurrentDeck().Name}')");
        SelectDeck(_decks.FindIndex(d => d.Name == "Starter Machine"));
        SaveAs();
        Check(CurrentDeck().Name == "Starter Machine copy 2", $"second Save As is ' copy 2' (got '{CurrentDeck().Name}')");

        // Switching decks with unsaved edits saves them instead of discarding.
        var editedId = _deckId;
        AddCard(nonLimited, 1);
        SelectDeck(_decks.FindIndex(d => d.Name == "Starter Machine"));
        var edited = new SaveStore(_store.Root).LoadDecks(_pool).Decks.First(d => d.Id == editedId);
        Check(edited.Size == 251, "switching decks auto-saves pending edits");

        GD.Print(failures.Count == 0 ? "AUTOTEST OK" : $"AUTOTEST FAILED: {failures.Count}");
        try { Directory.Delete(_store.Root, recursive: true); } catch (IOException) { }
        GetTree().Quit(failures.Count == 0 ? 0 : 1);
    }

    private int TrashCount()
    {
        var dir = Path.Combine(_store.Root, "decks", ".trash");
        return Directory.Exists(dir) ? Directory.GetFiles(dir).Length : 0;
    }

    private async System.Threading.Tasks.Task Frames(int n)
    {
        for (var i = 0; i < n; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private void Shot(string file)
    {
        var img = GetViewport().GetTexture().GetImage();
        img.SavePng(_shotDir + file);
        GD.Print("shot " + _shotDir + file);
    }
}
