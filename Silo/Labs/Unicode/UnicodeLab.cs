using Serilog;
using Silo.Commanding;
using Silo.Hotkeys;
using Silo.Providers.Data;
using Silo.Storage;
using Silo.Tools.UnicodeExplorer;
using Silo.Unicode;
using Telefrag.DI;

namespace Silo.Labs.Unicode;

/// <summary>
///     The Unicode Lab: find, inspect, collect and keep characters. It studies a bit of text (the characters in it are looked up); opened with nothing,
///     it browses every character.
/// </summary>
[Singleton(typeof(ILab))]
public sealed class UnicodeLab : LabBase<string>
{
    /// <summary>The longest text "Open in Lab" offers to look up: beyond that it is a document, not a few characters.</summary>
    private const int MaxText = 64;

    public override string Description => "Find, inspect, collect and keep characters: search every Unicode character by name, category, block or script, " +
                                          "see everything known about one, and keep collections, palettes and hotkeys in the Silo.";

    public override string IconKey => "Unicode";

    public override string Id => "unicode";

    public override string Name => "Unicode Lab";

    public override int Order => 90;

    public override LabSession<string> CreateSession() => new UnicodeLabSession(this);

    public override bool TryParse(string text, out string? value)
    {
        value = text.Length is > 0 and <= MaxText && !text.Contains('\n') ? text : null;
        return value is not null;
    }
}

/// <summary>
///     One Unicode Lab window. The browser (search and results) is the main view; the details, the collection, the generators and crafting are panes the
///     window docks, floats and remembers like any other; the Library lists what was saved in the Silo (characters, strings, hotkeys).
/// </summary>
public sealed class UnicodeLabSession : LabSession<string>, ILabLive
{
    private readonly UnicodeExplorerView         _view = new();
    private readonly IReadOnlyList<LabInspector> _inspectors;
    private readonly IReadOnlyList<LabMenu>      _menus;
    private          string?                     _text;
    private          bool                        _watching;

    public UnicodeLabSession(UnicodeLab lab) : base(lab)
    {
        _inspectors =
        [
            new UnicodePane(UnicodeExplorerView.DetailsPaneKey, "Details", "Analysis", LabDock.Right, 0, LabPaneKind.Other, () => _view.DetailsView),
            new UnicodePane(UnicodeExplorerView.CollectionPaneKey, "Collection", "Layers", LabDock.Bottom, 0, LabPaneKind.Entity, () => _view.CollectionView),
            new UnicodePane(UnicodeExplorerView.GeneratePaneKey, "Generators", "Flask", LabDock.Bottom, 1, LabPaneKind.Other, () => _view.GenerateView),
            new UnicodePane(UnicodeExplorerView.CraftPaneKey, "Crafting", "Link", LabDock.Bottom, 2, LabPaneKind.Other, () => _view.CraftView)
        ];
        _menus = UnicodeLabMenus.For(_view);

        _view.Said     += message => Status = message;
        _view.ShowPane =  id => Host?.ShowInspector(id);
        Watch(true);
    }

    public override string? CurrentValue => _text;

    public override string Title => LabOf.Name;

    public override string? MainPaneTitle => "Browser";

    /// <summary>Version 2: the browser, details, collection and generators became panes of their own.</summary>
    public override int LayoutVersion => 2;

    public override bool LibraryOpensWithWindow => true;

    protected override bool RecentOnOpen => false;

    public override IReadOnlyList<LabInspector> Inspectors => _inspectors;

    public override IEnumerable<LabMenu> Menus => _menus.Where(m => m.Header switch
                                                                    {
                                                                        UnicodeLabMenus.Palette   => UnicodeExplorerView.PaletteMenuShown,
                                                                        UnicodeLabMenus.Developer => UnicodeExplorerView.DeveloperMenuShown,
                                                                        _                         => true
                                                                    });

    /// <summary>Raised when what the Library lists changed (a constant or a hotkey was saved, changed or deleted).</summary>
    public event EventHandler? Changed;

    public override UIElement BuildMainView() => _view;

    protected override Task OpenValueAsync(string value)
    {
        _text = value;
        _view.LookUp(value);
        RaiseValueChanged();
        return Task.CompletedTask;
    }

    // ---- the Library: what was saved from the Lab --------------------------------------------------------------------

    public override IReadOnlyList<LabLibrarySection> LibrarySections(string filter)
    {
        var sections = new List<LabLibrarySection>();
        if (!YourConstants.Default.IsAvailable)
        {
            sections.Add(new LabLibrarySection("Characters", "Unicode", [], Note: "No Silo is open: your characters, strings and hotkeys are kept in it"));
            return sections;
        }

        try
        {
            var constants = YourConstants.Default.List().Where(c => Matches(c, filter)).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var hotkeys   = GlobalHotkeyService.Current.Prefs.Shortcuts.Where(h => Matches(h, filter)).OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase).ToList();

            sections.Add(new LabLibrarySection("Characters", "Unicode", constants.Where(c => !c.IsList).Select(ConstantEntry).ToList(),
                                               Note: filter.Length == 0 && !constants.Any(c => !c.IsList) ? "None yet: Collection ▸ Silo ▸ Save as Global Constant keeps one here" : null));
            sections.Add(new LabLibrarySection("Strings", "Unicode", constants.Where(c => c.IsList).Select(ConstantEntry).ToList(),
                                               Note: filter.Length == 0 && !constants.Any(c => c.IsList) ? "None yet: Collection ▸ Silo ▸ Save chars keeps the collection here" : null));
            sections.Add(new LabLibrarySection("Hotkeys", "Play", hotkeys.Select(HotkeyEntry).ToList()));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Listing what the Unicode Lab saved failed");
            sections.Add(new LabLibrarySection("Characters", "Unicode", [], Note: "What you saved could not be read: " + ex.Message));
        }

        // what Add to Silo kept: text to look up again
        sections.AddRange(SavedLibrary(filter).Where(s => s.Entries.Count > 0));
        return sections;
    }

    private LabLibraryEntry ConstantEntry(ConstantValue constant)
    {
        string detail = constant.IsList ? $"{constant.CodePoints.Count:N0} characters" : constant.CodePoints[0].Hex;
        return new LabLibraryEntry($"{Shorten(constant.Text)}   {constant.FullName}", constant.IsList ? "String" : "Character", detail, "Unicode",
                                   () => _view.CollectSaved(constant.FullName, constant.CodePoints),
                                   ToolTip: $"{constant.FullName} = {Shorten(constant.Text, 80)}\nSaved {constant.Modified.ToLocalTime():g}\nDouble-click to put its characters in the collection",
                                   Delete: () => YourConstants.Default.Delete(constant.Name));
    }

    private LabLibraryEntry HotkeyEntry(IGlobalShortcutPref pref)
    {
        string key = pref.Shortcut.IsSet ? pref.Shortcut.ToString() : "no key";
        return new LabLibraryEntry(pref.Name, pref.Enabled ? key : key + " (off)", pref.Action, "Play", () => EditHotkey(pref),
                                   ToolTip: $"{key}: {pref.Action}\nDouble-click to change the key or the action",
                                   Delete: () => GlobalHotkeyService.Current.Prefs.Remove(pref.Name));
    }

    private void EditHotkey(IGlobalShortcutPref pref)
    {
        var prefs = GlobalHotkeyService.Current.Prefs;
        if (HotkeyDialog.Ask(_view.DialogOwner, prefs, pref.Value, pref.Storage, pref.Name) is not { } chosen) return;

        try
        {
            prefs.Save(chosen.Binding, chosen.Storage, pref.Name);
            Status = $"Saved {chosen.Binding.Name}.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            Status = ex.Message;
        }
    }

    private static bool Matches(ConstantValue c, string filter)
    {
        return filter.Length == 0 || c.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) || c.Text.Contains(filter, StringComparison.Ordinal) ||
               c.CodePoints.Any(p => p.Hex.Contains(filter, StringComparison.OrdinalIgnoreCase));
    }

    private static bool Matches(IGlobalShortcutPref h, string filter)
    {
        return filter.Length == 0 || h.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) || h.Action.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
               h.Shortcut.ToString().Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private static string Shorten(string text, int max = 24) => text.Length <= max ? text : text[..(max - 1)] + "…";

    // ---- keeping the Library up to date ------------------------------------------------------------------------------

    private void Watch(bool on)
    {
        if (_watching == on) return;

        _watching = on;
        if (on)
        {
            Stored.Changed                            += OnStoredChanged;
            GlobalHotkeyService.Current.StatusChanged += OnHotkeysChanged;
        }
        else
        {
            Stored.Changed                            -= OnStoredChanged;
            GlobalHotkeyService.Current.StatusChanged -= OnHotkeysChanged;
        }
    }

    private void OnStoredChanged(object? sender, StoredChangedEventArgs e)
    {
        // the collection and the other things the Lab keeps change all the time; only constants, hotkeys and saved values are listed
        if (e.Key.StartsWith(YourConstants.Prefix + ":", StringComparison.OrdinalIgnoreCase) ||
            e.Key.StartsWith(GlobalShortcutPref.KeyPrefix, StringComparison.OrdinalIgnoreCase) ||
            e.Key.StartsWith($"lab:{Lab.Id}:saved:", StringComparison.OrdinalIgnoreCase))
            Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnHotkeysChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

    protected override void OnDispose() => Watch(false);
}

/// <summary>A pane of the Unicode Lab that shows one of the browser's views.</summary>
internal sealed class UnicodePane(string id, string title, string iconKey, LabDock dock, int lane, LabPaneKind kind, Func<UIElement> view) : LabInspector
{
    public override string Id => id;

    public override string Title => title;

    public override string IconKey => iconKey;

    public override LabDock Dock => dock;

    public override int Lane => lane;

    public override LabPaneKind Kind => kind;

    protected override UIElement BuildView() => view();
}
