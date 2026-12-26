using System.IO;
using System.Text;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Silo.Storage;
using Silo.Ui.Windows;
using Silo.Unicode;

namespace Silo.Tools.UnicodeExplorer;

public sealed partial class UnicodeExplorerView
{
    private const string TrayKey      = "unicodeexplorer:tray"; // the collection before it had pages: read once, then kept as its first page
    private const string TrayPagesKey = "unicodeexplorer:traypages";

    /// <summary>The most characters the collection holds; every one is drawn, so it has to stay reasonable.</summary>
    private const int TrayLimit = 5000;

    private const double MinTrayCell = 28;
    private const double MaxTrayCell = 160;

    /// <summary>The size of a cell of the collection (see <see cref="ExplorerSettings.CollectionGlyphSize" />).</summary>
    private double TrayCell => Math.Clamp(Math.Round(_settings.CollectionGlyphSize), MinTrayCell, MaxTrayCell);

    /// <summary>Makes the collection's cells larger or smaller (to <paramref name="size" />, or the usual size when null) and draws it again.</summary>
    private void SetTraySize(double? size)
    {
        double now = TrayCell;
        _settings.CollectionGlyphSize = Math.Clamp(Math.Round(size ?? 44), MinTrayCell, MaxTrayCell);
        if (TrayCell == now) return;

        RefreshTray();
        SaveSettings();
    }

    /// <summary>Makes the results grid's cells larger or smaller (null: the usual size).</summary>
    private void SetGlyphSize(double? size) => _view.CellSize = size ?? ResultsView.GridCell;

    private CollectionBook _trayBook = CollectionPages.NewBook();

    /// <summary>The characters of the collection page shown: everything that acts on "the collection" acts on this page.</summary>
    private List<CollectedCharacter> _tray => _trayBook.Page().Items;

    /// <summary>The groups shown folded on the page shown, this session ("" is the characters in no group).</summary>
    private HashSet<string> _trayFolded => FoldedOf(_trayBook.Page());

    private HashSet<string> FoldedOf(CollectionPage page)
    {
        if (!_foldedByPage.TryGetValue(page, out var set)) _foldedByPage[page] = set = [];
        return set;
    }

    private readonly Dictionary<CollectionPage, HashSet<string>> _foldedByPage = [];
    private readonly WrapPanel                _trayTabs  = new() { Margin = new Thickness(0, 0, 0, 2) };
    private readonly HashSet<int>             _traySel = [];
    private readonly Dictionary<int, Border>  _trayCells = []; // by index in the collection: a folded group's characters have no cell
    private readonly WrapPanel                _trayPanel = new() { Margin = new Thickness(2) };
    private readonly ScrollViewer             _trayScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = true };
    private readonly TextBlock                _trayTitle = UiKit.Text("Collection", weight: FontWeights.SemiBold);
    private readonly TextBlock                _trayHint  = UiKit.Text("Double-click a character above (or press Enter) to collect it, or drag characters here. Paste text to collect its characters.", muted: true, wrap: true);
    private int                               _trayAnchor = -1;
    private bool                              _trayLoading;
    private Point?                            _trayPressAt;          // where the left button went down on a cell (a drag starts from there)
    private int                               _trayPressIndex = -1;
    private int                               _trayDeferredSelect = -1; // a plain click on one of several selected cells: selects just it on release, unless it was a drag

    // ---- building ------------------------------------------------------------------------------------------------

    private UIElement BuildTray()
    {
        var root = new DockPanel();

        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        _trayTitle.Margin = new Thickness(0, 0, 12, 0);
        bar.Children.Add(_trayTitle);
        bar.Children.Add(UiKit.MenuBtn("Copy", CopyMenuItems, "Copy the selected characters (or all of them) in a form you choose"));
        bar.Children.Add(UiKit.Btn("Paste text", PasteIntoTray, "Collect every character of the text on the clipboard"));
        bar.Children.Add(UiKit.Btn("Save As…", SaveTrayAs, "Save the collection to a file (text, JSON, TSV, CSV or a list of code points)"));
        bar.Children.Add(UiKit.Btn("Open…", OpenIntoTray, "Load characters from a file"));
        bar.Children.Add(UiKit.MenuBtn("Silo", SiloMenuItems, "Keep the collection in your Silo: as a list, as a constant, or on a hotkey"));
        bar.Children.Add(UiKit.Btn("Remove", RemoveSelected, "Remove the selected characters (Delete)"));
        bar.Children.Add(UiKit.Btn("Clear", ClearTray, "Remove all of them"));
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);

        DockPanel.SetDock(_trayTabs, Dock.Top);
        root.Children.Add(_trayTabs);

        var frame = new Border { BorderThickness = new Thickness(1) };
        frame.SetResourceReference(Border.BorderBrushProperty, "Theme.Border");
        frame.SetResourceReference(Border.BackgroundProperty, "Theme.BackgroundAlt");
        var inner = new Grid { Background = Brushes.Transparent, AllowDrop = true }; // transparent: the empty area takes drops too
        inner.DragEnter += OnTrayDragOver;
        inner.DragOver  += OnTrayDragOver;
        inner.DragLeave += (_, _) => GlyphDrag.Unmark(_trayPanel);
        inner.Drop      += OnTrayDrop;
        _trayHint.Margin = new Thickness(8);
        _trayHint.VerticalAlignment = VerticalAlignment.Center;
        _trayHint.HorizontalAlignment = HorizontalAlignment.Center;
        inner.Children.Add(_trayHint);
        _trayScroll.Content = _trayPanel;
        inner.Children.Add(_trayScroll);
        frame.Child = inner;
        root.Children.Add(frame);

        _trayScroll.PreviewKeyDown += OnTrayKeyDown;
        _trayScroll.PreviewMouseWheel += (_, e) =>
                                         {
                                             // Ctrl and the wheel: the cells get larger or smaller
                                             if (Keyboard.Modifiers != ModifierKeys.Control) return;

                                             SetTraySize(TrayCell + Math.Sign(e.Delta) * Math.Max(2, Math.Round(TrayCell * 0.08)) * Math.Max(1, Math.Abs(e.Delta) / 120.0));
                                             e.Handled = true;
                                         };
        _trayScroll.MouseDown      += (_, _) => _trayScroll.Focus();
        _trayScroll.MouseLeftButtonDown += (_, e) =>
                                           {
                                               if (ReferenceEquals(e.OriginalSource, _trayScroll) || ReferenceEquals(e.OriginalSource, _trayPanel)) SelectTray(-1);
                                           };
        _trayScroll.ContextMenu = new ContextMenu();
        _trayScroll.ContextMenuOpening += (_, e) =>
                                          {
                                              // the cells have menus of their own; this one is for the empty area
                                              _trayScroll.ContextMenu!.Items.Clear();
                                              _trayScroll.ContextMenu.Items.Add(UiKit.Item("Paste text", PasteIntoTray));
                                              _trayScroll.ContextMenu.Items.Add(UiKit.Item("Open…", OpenIntoTray));
                                              _trayScroll.ContextMenu.Items.Add(UiKit.Rule());
                                              _trayScroll.ContextMenu.Items.Add(UiKit.Item("New Page", () => NewTrayPage(null)));
                                          };
        RefreshTray();
        return root;
    }

    // ---- the collection ------------------------------------------------------------------------------------------

    /// <summary>The characters to act on: the selected ones, or all of them when none is selected.</summary>
    private IReadOnlyList<CollectedCharacter> TrayTarget()
    {
        return _traySel.Count == 0 ? _tray.ToList() : _traySel.OrderBy(i => i).Where(i => i < _tray.Count).Select(i => _tray[i]).ToList();
    }

    private bool HasTrayRoom(int adding)
    {
        if (_tray.Count + adding <= TrayLimit) return true;
        Say($"The collection holds up to {TrayLimit:N0} characters.");
        return false;
    }

    /// <summary>Adds a character to the collection; one that is already there is selected instead.</summary>
    private void AddToTray(CodePoint cp)
    {
        int at = _tray.FindIndex(c => c.CodePoint == cp);
        if (at >= 0)
        {
            SelectTray(at);
            Say($"{cp.Hex} is already in the collection.");
            return;
        }

        if (!HasTrayRoom(1)) return;

        _tray.Add(new CollectedCharacter(cp));
        RefreshTray();
        SelectTray(_tray.Count - 1);
        _trayScroll.ScrollToEnd();
        SaveTray();
    }

    private void AddAllResultsToTray()
    {
        var all = _results.Where(IsCollectable).ToArray();
        if (all.Length > 1000)
        {
            var (button, _) = PromptDialog.Show("Add all results", $"Add {all.Length:N0} characters to the collection?", ["Add", "Cancel"]);
            if (button != 0) return;
        }

        AddMany(all, "the results");
    }

    private bool IsCollectable(int cp) => _db?.Get(cp).IsAssigned ?? true;

    private void AddMany(IEnumerable<int> values, string from)
    {
        var have  = _tray.Select(c => c.CodePoint.Value).ToHashSet();
        var fresh = values.Where(v => have.Add(v)).ToList();
        if (fresh.Count == 0)
        {
            Say($"Everything from {from} is already in the collection.");
            return;
        }

        if (!HasTrayRoom(fresh.Count)) return;

        foreach (int v in fresh) _tray.Add(new CollectedCharacter(new CodePoint(v)));
        RefreshTray();
        SaveTray();
        Say($"Added {fresh.Count:N0} character{(fresh.Count == 1 ? "" : "s")} from {from}.");
    }

    private void PasteIntoTray()
    {
        string? text;
        try
        {
            text = Clipboard.ContainsText() ? Clipboard.GetText() : null;
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            Say("The clipboard is busy.");
            return;
        }

        if (string.IsNullOrEmpty(text))
        {
            Say("There is no text on the clipboard.");
            return;
        }

        // pasting keeps the text as it is, order and repeats included
        var items = CodePoint.Enumerate(text).Select(c => new CollectedCharacter(c)).ToList();
        if (!HasTrayRoom(items.Count)) return;

        _tray.AddRange(items);
        RefreshTray();
        SaveTray();
        Say($"Added {items.Count:N0} character{(items.Count == 1 ? "" : "s")} from the clipboard.");
    }

    private void RemoveSelected()
    {
        if (_traySel.Count == 0)
        {
            Say("Select the characters to remove first.");
            return;
        }

        int first = _traySel.Min();
        foreach (int i in _traySel.OrderByDescending(i => i)) if (i < _tray.Count) _tray.RemoveAt(i);
        _traySel.Clear();
        RefreshTray();
        SelectTray(_tray.Count == 0 ? -1 : Math.Min(first, _tray.Count - 1));
        SaveTray();
    }

    private void ClearTray()
    {
        if (_tray.Count == 0) return;
        if (_tray.Count > 1)
        {
            var (button, _) = PromptDialog.Show("Clear the collection", $"Remove all {_tray.Count:N0} characters from the collection?", ["Clear", "Cancel"]);
            if (button != 0) return;
        }

        _tray.Clear();
        _traySel.Clear();
        RefreshTray();
        SaveTray();
    }

    private void MoveSelected(int by)
    {
        if (_traySel.Count == 0) return;

        var order = by < 0 ? _traySel.OrderBy(i => i).ToList() : _traySel.OrderByDescending(i => i).ToList();
        if (order.Any(i => i + by < 0 || i + by >= _tray.Count)) return;

        foreach (int i in order)
        {
            // a character moved past one in another group joins that group (the one it passed keeps its own)
            string? group = _traySel.Contains(i + by) ? _tray[i].Group : _tray[i + by].Group;
            (_tray[i], _tray[i + by]) = (_tray[i + by], _tray[i]);
            _tray[i + by] = _tray[i + by] with { Group = group };
        }

        var moved = _traySel.Select(i => i + by).ToList();
        _traySel.Clear();
        foreach (int i in moved) _traySel.Add(i);
        _trayAnchor += by;
        RefreshTray();
        SaveTray();
    }

    private void SortTray()
    {
        var sorted = GlyphGroups.SortWithin(_tray, c => c.Group, c => c.CodePoint.Value);
        _tray.Clear();
        _tray.AddRange(sorted);
        _traySel.Clear();
        RefreshTray();
        SaveTray();
    }

    private void RemoveTrayDuplicates()
    {
        var seen  = new HashSet<int>();
        int before = _tray.Count;
        _tray.RemoveAll(c => !seen.Add(c.CodePoint.Value));
        _traySel.Clear();
        RefreshTray();
        SaveTray();
        Say(before == _tray.Count ? "There were no repeated characters." : $"Removed {before - _tray.Count:N0} repeated character{(before - _tray.Count == 1 ? "" : "s")}.");
    }

    private void LabelSelected()
    {
        if (_traySel.Count != 1) return;

        int at = _traySel.First();
        var item = _tray[at];
        // OK with nothing in the box takes the label away; Cancel leaves it as it is
        string? label = PromptDialog.AskOptional("Label", $"Your own name for {item.CodePoint.Hex} in this collection (leave empty for none):", "OK", item.Label ?? string.Empty);
        if (label is null) return;

        SetTrayLabel(at, string.IsNullOrWhiteSpace(label) ? null : label);
    }

    private void SetTrayLabel(int index, string? label)
    {
        if (index < 0 || index >= _tray.Count || _tray[index].Label == label) return;

        _tray[index] = _tray[index] with { Label = label };
        RefreshTray();
        SaveTray();
    }

    /// <summary>Takes the label off every selected character that has one.</summary>
    private void ClearSelectedLabels()
    {
        bool any = false;
        foreach (int i in _traySel.Where(i => i < _tray.Count && !string.IsNullOrEmpty(_tray[i].Label)).ToList())
        {
            _tray[i] = _tray[i] with { Label = null };
            any = true;
        }

        if (!any) return;

        RefreshTray();
        SaveTray();
    }

    // ---- showing it ----------------------------------------------------------------------------------------------

    private void RefreshTray()
    {
        _trayPanel.Children.Clear();
        _trayCells.Clear();
        _traySel.RemoveWhere(i => i >= _tray.Count);

        // groups: a header line over each run of characters in the same group (none when nothing is grouped); a folded group shows only its header
        bool grouped = GlyphGroups.Any(_tray.Count, i => _tray[i].Group);
        foreach (var run in GlyphGroups.Runs(_tray.Count, i => _tray[i].Group))
        {
            string key       = run.Name ?? string.Empty;
            bool   collapsed = grouped && _trayFolded.Contains(key);
            if (grouped)
                _trayPanel.Children.Add(GroupHeaders.Create(_trayScroll, run.Name ?? "Ungrouped", run.Count, collapsed, run.Start, () => ToggleTrayGroup(key), () => TrayGroupMenu(run.Name)));

            if (collapsed) continue;

            for (int i = run.Start; i < run.Start + run.Count; i++) AddTrayCell(i);
        }

        PaintTray();
        RefreshTrayTabs();
        _trayHint.Visibility = _tray.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _trayScroll.Visibility = _tray.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        int total = _trayBook.Pages.Sum(p => p.Items.Count);
        _trayTitle.Text = total == 0 ? "Collection" : $"Collection ({total:N0})";
    }

    private void AddTrayCell(int i)
    {
        {
            int index = i;
            var item  = _tray[i];
            var info  = _db?.Get(item.CodePoint);
            var cell  = UiKit.Cell(info?.Glyph ?? item.CodePoint.Text, Math.Round(TrayCell * 0.45), TrayCell, TrayCell, string.IsNullOrEmpty(item.Label) ? null : item.Label);
            cell.ToolTip = $"{item.CodePoint.Hex}  {info?.Name ?? string.Empty}" + (string.IsNullOrEmpty(item.Label) ? string.Empty : $"\nLabel: {item.Label}");
            UiKit.MarkCell(cell, ColorOfCodePoint(item.CodePoint.Value), _settings.ColorMode);
            cell.MouseEnter += (_, _) => UiKit.Paint(cell, _traySel.Contains(index), hot: true);
            cell.MouseLeave += (_, _) => UiKit.Paint(cell, _traySel.Contains(index));
            cell.MouseLeftButtonDown += (_, e) =>
                                        {
                                            _trayPressAt    = e.GetPosition(_trayPanel);
                                            _trayPressIndex = index;

                                            // pressing one of several selected cells may start dragging them all: what it selects waits for the release
                                            if (Keyboard.Modifiers == ModifierKeys.None && _traySel.Count > 1 && _traySel.Contains(index) && e.ClickCount == 1)
                                                _trayDeferredSelect = index;
                                            else TrayClick(index);

                                            _trayScroll.Focus();
                                            if (e.ClickCount == 2) LabelSelected();
                                            e.Handled = true;
                                        };
            cell.MouseMove += (_, e) =>
                              {
                                  if (_trayPressAt is not { } start || _trayPressIndex != index || e.LeftButton != MouseButtonState.Pressed) return;
                                  if (!GlyphDrag.FarEnough(start, e.GetPosition(_trayPanel))) return;

                                  _trayPressAt        = null;
                                  _trayDeferredSelect = -1;
                                  DragFromTray(cell, index);
                              };
            cell.MouseLeftButtonUp += (_, _) =>
                                      {
                                          if (_trayDeferredSelect == index) SelectTray(index);
                                          _trayDeferredSelect = -1;
                                          _trayPressAt        = null;
                                      };
            cell.ContextMenu = new ContextMenu();
            cell.ContextMenuOpening += (_, _) =>
                                       {
                                           if (!_traySel.Contains(index)) SelectTray(index);
                                           FillTrayMenu(cell.ContextMenu);
                                       };
            _trayCells[index] = cell;
            GlyphDrag.SetIndex(cell, index);
            _trayPanel.Children.Add(cell);
        }
    }

    private void PaintTray()
    {
        foreach (var (i, cell) in _trayCells) UiKit.Paint(cell, _traySel.Contains(i));
    }

    // ---- groups --------------------------------------------------------------------------------------------------

    private void ToggleTrayGroup(string key)
    {
        if (!_trayFolded.Remove(key)) _trayFolded.Add(key);
        RefreshTray();
    }

    private void SetAllTrayGroupsFolded(bool folded)
    {
        _trayFolded.Clear();
        if (folded)
        {
            foreach (string name in GlyphGroups.Names(_tray.Count, i => _tray[i].Group)) _trayFolded.Add(name);
            if (_tray.Any(c => GlyphGroups.Clean(c.Group) is null)) _trayFolded.Add(string.Empty);
        }

        RefreshTray();
    }

    /// <summary>The group an item is in (null for none, or an index that is not there).</summary>
    private string? TrayGroupOf(int index) => index >= 0 && index < _tray.Count ? GlyphGroups.Clean(_tray[index].Group) : null;

    /// <summary>Puts the selected characters in a group (null: in none). They go to the end of that group and stay selected.</summary>
    private void GroupSelected(string? group)
    {
        if (_traySel.Count == 0)
        {
            Say("Select the characters to group first.");
            return;
        }

        var picked = _traySel.OrderBy(i => i).ToList();
        int first  = GlyphGroups.Assign(_tray, picked, group, c => c.Group, (c, g) => c with { Group = g });
        if (first < 0) return;

        if (GlyphGroups.Clean(group) is not null)
        {
            _traySel.Clear();
            for (int i = 0; i < picked.Count; i++) _traySel.Add(first + i);
            _trayAnchor = first;
            _trayFolded.Remove(GlyphGroups.Clean(group)!); // what was just put in it is meant to be seen
        }

        RefreshTray();
        SaveTray();
    }

    private void NewTrayGroup()
    {
        string? name = PromptDialog.Ask("New group", "A name for the group the selected characters go in:", "Group", string.Empty);
        if (GlyphGroups.Clean(name) is { } clean) GroupSelected(clean);
    }

    private void RenameTrayGroup(string name)
    {
        string? to = PromptDialog.Ask("Rename group", $"A new name for the group \"{name}\" (empty: no group):", "Rename", name);
        if (to is null) return;

        GlyphGroups.Rename(_tray, name, to, c => c.Group, (c, g) => c with { Group = g });
        if (_trayFolded.Remove(name) && GlyphGroups.Clean(to) is { } kept) _trayFolded.Add(kept);
        RefreshTray();
        SaveTray();
    }

    private void SelectTrayGroup(string name)
    {
        _traySel.Clear();
        for (int i = 0; i < _tray.Count; i++)
            if (TrayGroupOf(i) == name)
                _traySel.Add(i);

        _trayAnchor = _traySel.Count > 0 ? _traySel.Min() : -1;
        if (_traySel.Count > 0) InspectFromTray(_traySel.Min());
        PaintTray();
    }

    /// <summary>The right-click menu of a group's header (null: the characters that are in no group).</summary>
    private IEnumerable<Control> TrayGroupMenu(string? group)
    {
        if (group is not null)
        {
            yield return UiKit.Item("Select Its Characters", () => SelectTrayGroup(group));
            yield return UiKit.Item("Rename Group…", () => RenameTrayGroup(group));
            yield return UiKit.Item("Ungroup (keep the characters)", () => UngroupTray(group));
            yield return UiKit.Item("Save Group as Constant…", () => SaveGroupAsConstant(group), tip: "Keep this group's characters as one constant in your Silo, like your:permission_modes");
            yield return UiKit.Rule();
        }

        yield return UiKit.Item("Move First", () => MoveTrayGroup(group, GroupMove.First), CanMoveTrayGroup(group, GroupMove.First), "Put this group before all the others");
        yield return UiKit.Item("Move Up", () => MoveTrayGroup(group, GroupMove.Up), CanMoveTrayGroup(group, GroupMove.Up), "Swap this group with the one before it");
        yield return UiKit.Item("Move Down", () => MoveTrayGroup(group, GroupMove.Down), CanMoveTrayGroup(group, GroupMove.Down), "Swap this group with the one after it");
        yield return UiKit.Item("Move Last", () => MoveTrayGroup(group, GroupMove.Last), CanMoveTrayGroup(group, GroupMove.Last), "Put this group after all the others");
        yield return UiKit.Rule();

        yield return UiKit.Item("Create Palette from This Group…", () => CreatePaletteFrom(CharactersOfGroup(group), false, group ?? "Palette"),
                                tip: "A palette window with this group's characters");
        yield return AddToPaletteItem(() => CharactersOfGroup(group), "Add This Group to Palette", group ?? "Palette");
        yield return UiKit.Rule();

        yield return UiKit.Item("Fold All Groups", () => SetAllTrayGroupsFolded(true));
        yield return UiKit.Item("Unfold All Groups", () => SetAllTrayGroupsFolded(false));
    }

    private bool CanMoveTrayGroup(string? group, GroupMove move) => GlyphGroups.CanMove(_tray.Count, i => _tray[i].Group, group, move);

    /// <summary>Moves a whole group among the others (null: the characters in no group); its characters end up selected.</summary>
    private void MoveTrayGroup(string? group, GroupMove move)
    {
        if (!GlyphGroups.MoveGroup(_tray, group, move, c => c.Group)) return;

        _traySel.Clear();
        for (int i = 0; i < _tray.Count; i++)
            if (TrayGroupOf(i) == GlyphGroups.Clean(group))
                _traySel.Add(i);

        _trayAnchor = _traySel.Count > 0 ? _traySel.Min() : -1;
        RefreshTray();
        if (_trayAnchor >= 0 && _trayCells.TryGetValue(_trayAnchor, out var cell)) cell.BringIntoView();
        SaveTray();
    }

    /// <summary>Takes a group's characters out of it, without asking for a name.</summary>
    private void UngroupTray(string name)
    {
        GlyphGroups.Rename(_tray, name, null, c => c.Group, (c, g) => c with { Group = g });
        _trayFolded.Remove(name);
        RefreshTray();
        SaveTray();
    }

    /// <summary>The "Group" submenu of the characters' menu: a new group, one of the existing groups, or none.</summary>
    private MenuItem TrayGroupItems()
    {
        var item = new MenuItem { Header = "Group" };
        item.Items.Add(UiKit.Item("New Group…", NewTrayGroup));
        foreach (string name in GlyphGroups.Names(_tray.Count, i => _tray[i].Group))
        {
            string captured = name;
            item.Items.Add(UiKit.Item(name.Replace("_", "__"), () => GroupSelected(captured)));
        }

        if (_traySel.Any(i => TrayGroupOf(i) is not null))
        {
            item.Items.Add(UiKit.Rule());
            item.Items.Add(UiKit.Item("Remove from Group", () => GroupSelected(null)));
        }

        return item;
    }

    private void SelectTray(int index)
    {
        _traySel.Clear();
        if (index >= 0 && index < _tray.Count)
        {
            _traySel.Add(index);
            _trayAnchor = index;
            if (_trayCells.TryGetValue(index, out var cell)) cell.BringIntoView();
            InspectFromTray(index);
        }

        PaintTray();
    }

    /// <summary>Shows a collection character in the details, remembering that it was picked here (colors then go to the collection's selection).</summary>
    private void InspectFromTray(int index)
    {
        if (_db is null || index < 0 || index >= _tray.Count) return;

        Inspect(_tray[index].CodePoint.Value);
        _inspectedFromTray = true;
    }

    private void TrayClick(int index)
    {
        var mods = Keyboard.Modifiers;
        if (mods.HasFlag(ModifierKeys.Shift) && _trayAnchor >= 0)
        {
            _traySel.Clear();
            for (int i = Math.Min(_trayAnchor, index); i <= Math.Max(_trayAnchor, index); i++) _traySel.Add(i);
            InspectFromTray(index);
            PaintTray();
        }
        else if (mods.HasFlag(ModifierKeys.Control))
        {
            if (!_traySel.Remove(index)) _traySel.Add(index);
            _trayAnchor = index;
            if (_traySel.Contains(index)) InspectFromTray(index);
            else if (_traySel.Count > 0) InspectFromTray(_traySel.Max());
            PaintTray();
        }
        else SelectTray(index);
    }

    private void FillTrayMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        bool one = _traySel.Count == 1;
        menu.Items.Add(UiKit.Item("Copy character" + (_traySel.Count > 1 ? "s" : string.Empty), () => CopyTray(CollectionFormat.Text, "characters"), gesture: "Ctrl+C"));
        if (_traySel.Count > 0 && _traySel.Min() < _tray.Count)
        {
            var first = _tray[_traySel.Min()].CodePoint;
            menu.Items.Add(UiKit.Item($"Go to {first.Hex} in the Browser", () => ShowCodePoint(first), gesture: "Ctrl+G", tip: "Show this character in the full list of the browser"));
            menu.Items.Add(UiKit.Item("Find Related", () => FindRelated(first), tip: "Characters whose names differ only by a paired word: LEFTWARDS / RIGHTWARDS, CAPITAL / SMALL, BLACK / WHITE, UPPER / LOWER…"));
            menu.Items.Add(UiKit.Item("Send to Crafting", () => CraftInsert(TrayTarget().Select(c => c.CodePoint)), tip: "Add the selected characters to the sequence in the Crafting pane"));
        }

        menu.Items.Add(UiKit.Rule());
        menu.Items.Add(UiKit.Item("Label…", LabelSelected, one, "Your own name for this character (kept with the collection, saved in files, used as the constant name suggestion); OK with the box empty takes the label away"));
        menu.Items.Add(UiKit.Item("Clear Label", ClearSelectedLabels, _traySel.Any(i => i < _tray.Count && !string.IsNullOrEmpty(_tray[i].Label)), "Take the label off the selected characters"));
        menu.Items.Add(UiKit.Rule());
        menu.Items.Add(UiKit.Item("Move left", () => MoveSelected(-1), gesture: "Alt+Left"));
        menu.Items.Add(UiKit.Item("Move right", () => MoveSelected(1), gesture: "Alt+Right"));
        menu.Items.Add(ColorMenu(() => TrayTarget().Select(c => c.CodePoint.Value).ToArray()));
        menu.Items.Add(TrayGroupItems());
        menu.Items.Add(MoveToPageItems());
        menu.Items.Add(AddToPaletteItem(() => TrayTarget(), "Add to Palette"));
        menu.Items.Add(UiKit.Rule());
        menu.Items.Add(UiKit.Item("Sort by code point", SortTray, tip: "Orders the characters inside each group; the groups stay where they are"));
        menu.Items.Add(UiKit.Item("Remove repeated characters", RemoveTrayDuplicates));
        menu.Items.Add(UiKit.Rule());
        menu.Items.Add(UiKit.Item("Remove", RemoveSelected, gesture: "Delete"));
    }

    private void OnTrayKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        switch (e.Key)
        {
            case Key.Delete:
                RemoveSelected();
                break;
            case Key.F2 when mods == ModifierKeys.None:
                // one character: its label; several that sit in one group: that group's name
                var groups = _traySel.Select(TrayGroupOf).Distinct().ToList();
                if (_traySel.Count == 1) LabelSelected();
                else if (groups is [{ } only]) RenameTrayGroup(only);
                break;
            case Key.A when mods == ModifierKeys.Control:
                for (int i = 0; i < _tray.Count; i++) _traySel.Add(i);
                if (!_inspectedFromTray && _tray.Count > 0) InspectFromTray(_trayAnchor >= 0 && _trayAnchor < _tray.Count ? _trayAnchor : 0);
                PaintTray();
                break;
            case Key.C when mods == ModifierKeys.Control:
                CopyTray(CollectionFormat.Text, "characters");
                break;
            case Key.V when mods == ModifierKeys.Control:
                PasteIntoTray();
                break;
            case Key.PageUp when mods == ModifierKeys.Control:
                ShowTrayPage(_trayBook.Current - 1);
                break;
            case Key.PageDown when mods == ModifierKeys.Control:
                ShowTrayPage(_trayBook.Current + 1);
                break;
            case Key.G when mods == ModifierKeys.Control:
                if (_traySel.Count > 0 && _traySel.Min() < _tray.Count) ShowCodePoint(_tray[_traySel.Min()].CodePoint);
                else GoToCodePoint();
                break;
            case var _ when ZoomStep(e.Key, mods) is { } step:
                SetTraySize(step == 0 ? null : TrayCell + step * Math.Max(4, Math.Round(TrayCell * 0.12)));
                break;
            case Key.Left when mods == ModifierKeys.Alt:
                MoveSelected(-1);
                break;
            case Key.Right when mods == ModifierKeys.Alt:
                MoveSelected(1);
                break;
            case Key.Left when mods == ModifierKeys.None && _tray.Count > 0:
                SelectTray(Math.Max(0, (_traySel.Count == 0 ? _tray.Count : _traySel.Min()) - 1));
                break;
            case Key.Right when mods == ModifierKeys.None && _tray.Count > 0:
                SelectTray(Math.Min(_tray.Count - 1, (_traySel.Count == 0 ? -1 : _traySel.Max()) + 1));
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    /// <summary>Ctrl and + or - (either keyboard's) zoom in or out, Ctrl+0 back to the usual size: +1, -1 or 0; null for any other key.</summary>
    private static int? ZoomStep(Key key, ModifierKeys mods)
    {
        if (mods != ModifierKeys.Control) return null;

        return key switch
               {
                   Key.OemPlus or Key.Add       => 1,
                   Key.OemMinus or Key.Subtract => -1,
                   Key.D0 or Key.NumPad0        => 0,
                   _                            => null
               };
    }

    // ---- drag and drop ------------------------------------------------------------------------------------------

    /// <summary>Drags the selected characters (or the one under the mouse when it is not selected): out to a palette, another program, or to a new place in the collection.</summary>
    private void DragFromTray(Border cell, int index)
    {
        var indexes = _traySel.Contains(index) ? _traySel.Where(i => i < _tray.Count).OrderBy(i => i).ToList() : new List<int> { index };
        if (!_traySel.Contains(index)) SelectTray(index);

        var codePoints = indexes.Select(i => _tray[i].CodePoint.Value).ToList();
        DragDrop.DoDragDrop(cell, GlyphDrag.Create(codePoints, _tray, indexes), DragDropEffects.Copy | DragDropEffects.Move);
        GlyphDrag.Unmark(_trayPanel);
    }

    private void OnTrayDragOver(object sender, DragEventArgs e)
    {
        if (GlyphDrag.Read(e.Data) is not { } payload)
        {
            e.Effects = DragDropEffects.None;
            GlyphDrag.Unmark(_trayPanel);
        }
        else
        {
            e.Effects = ReferenceEquals(payload.Source, _tray) ? DragDropEffects.Move : DragDropEffects.Copy;
            GlyphDrag.Mark(_trayPanel, GlyphDrag.Spot(_trayPanel, e.GetPosition(_trayPanel), _tray.Count));
        }

        e.Handled = true;
    }

    /// <summary>Characters from the collection move to where they are dropped; characters from anywhere else are collected there (ones already collected are not).</summary>
    private void OnTrayDrop(object sender, DragEventArgs e)
    {
        GlyphDrag.Unmark(_trayPanel);
        e.Handled = true;
        if (GlyphDrag.Read(e.Data) is not { } payload) return;

        var spot = GlyphDrag.Spot(_trayPanel, e.GetPosition(_trayPanel), _tray.Count);
        int at   = spot.Index;

        // what is dropped joins the group it lands in
        string? group = TrayGroupOf(spot.GroupFrom);
        if (ReferenceEquals(payload.Source, _tray))
        {
            int first = PaletteRules.Move(_tray, payload.Indexes, at);
            if (first < 0) return;

            for (int i = first; i < first + payload.Indexes.Count && i < _tray.Count; i++) _tray[i] = _tray[i] with { Group = group };

            _traySel.Clear();
            for (int i = 0; i < payload.Indexes.Count; i++) _traySel.Add(first + i);
            _trayAnchor = first;
            RefreshTray();
            SaveTray();
            e.Effects = DragDropEffects.Move;
            return;
        }

        var have  = _tray.Select(c => c.CodePoint.Value).ToHashSet();
        var fresh = payload.CodePoints.Where(have.Add).Where(IsCollectable).ToList();
        if (fresh.Count == 0)
        {
            Say("Those characters are already in the collection.");
            return;
        }

        if (!HasTrayRoom(fresh.Count)) return;

        at = Math.Clamp(at, 0, _tray.Count);
        _tray.InsertRange(at, fresh.Select(v => new CollectedCharacter(new CodePoint(v), Group: group)));
        _traySel.Clear();
        for (int i = 0; i < fresh.Count; i++) _traySel.Add(at + i);
        _trayAnchor = at;
        RefreshTray();
        SaveTray();
        Say($"Collected {fresh.Count:N0} character{(fresh.Count == 1 ? "" : "s")}.");
        e.Effects = DragDropEffects.Copy;
    }

    // ---- copy ----------------------------------------------------------------------------------------------------

    private IEnumerable<Control> CopyMenuItems()
    {
        bool any = _tray.Count > 0;
        string which = _traySel.Count > 0 ? "selected" : "all";
        yield return UiKit.Item($"Characters ({which})", () => CopyTray(CollectionFormat.Text, "characters"), any);
        yield return UiKit.Item("Code points, one per line", () => CopyTray(CollectionFormat.CodePointList, "code points"), any);
        yield return UiKit.Item("JSON", () => CopyTray(CollectionFormat.Json, "JSON"), any);
        yield return UiKit.Item("Table (tab-separated)", () => CopyTray(CollectionFormat.Tsv, "table"), any);
        yield return UiKit.Item("Table (comma-separated)", () => CopyTray(CollectionFormat.Csv, "table"), any);
        yield return UiKit.Rule();
        yield return UiKit.Item("C# string literal", () => CopyText(StringLiterals.CSharp(TrayTarget().Select(c => c.CodePoint)), "C# string"), any);
        yield return UiKit.Item("JSON / JavaScript string", () => CopyText(StringLiterals.Json(TrayTarget().Select(c => c.CodePoint)), "JSON string"), any);
        yield return UiKit.Item("Code points on one line (U+25B6 U+221A …)", () => CopyText(string.Join(' ', TrayTarget().Select(c => c.CodePoint.Hex)), "code points"), any);
    }

    private void CopyTray(CollectionFormat format, string what)
    {
        var items = TrayTarget();
        if (items.Count == 0)
        {
            Say("The collection is empty.");
            return;
        }

        string text = CollectionFormats.Write(items, format, _db);
        CopyText(format == CollectionFormat.Text ? GlyphClipboard.ForCopy(text) : text, what); // only the plain characters; the other formats are code points, tables and JSON
    }

    private void CopyText(string text, string what)
    {
        if (_tray.Count == 0)
        {
            Say("The collection is empty.");
            return;
        }

        Copy(text, what);
    }

    // ---- files ---------------------------------------------------------------------------------------------------

    private void SaveTrayAs()
    {
        var items = TrayTarget();
        if (items.Count == 0)
        {
            Say("The collection is empty.");
            return;
        }

        var dialog = new SaveFileDialog { Title = "Save the collection", Filter = CollectionFormats.SaveFilter, FileName = "characters", AddExtension = true, OverwritePrompt = true };
        if (dialog.ShowDialog() != true) return;

        // the filter lists CollectionFormats.SaveFormats in order; a typed extension that disagrees with the chosen filter wins when it is a known one
        var saveFormats = CollectionFormats.SaveFormats;
        var format      = dialog.FilterIndex is var index && index >= 1 && index <= saveFormats.Count ? saveFormats[index - 1].Format : CollectionFormat.Text;
        if (CollectionFormats.FromExtension(dialog.FileName) is { } typed && typed != CollectionFormat.Text && typed != format) format = typed;

        try
        {
            // Excel and Notepad need the byte-order mark to read the characters back as UTF-8; JSON must not have one
            bool bom = format != CollectionFormat.Json;
            File.WriteAllText(dialog.FileName, CollectionFormats.Write(items, format, _db), new UTF8Encoding(bom));
            Say($"Saved {items.Count:N0} character{(items.Count == 1 ? "" : "s")} to {Path.GetFileName(dialog.FileName)}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PromptDialog.Show("Save the collection", "The file could not be written: " + ex.Message, ["OK"]);
        }
    }

    private void OpenIntoTray()
    {
        var dialog = new OpenFileDialog { Title = "Open a character collection", Filter = CollectionFormats.OpenFilter };
        if (dialog.ShowDialog() != true) return;

        IReadOnlyList<CollectedCharacter> items;
        try
        {
            items = CollectionFormats.Read(File.ReadAllText(dialog.FileName), CollectionFormats.FromExtension(dialog.FileName) is { } f && f != CollectionFormat.Text ? f : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or Newtonsoft.Json.JsonException)
        {
            PromptDialog.Show("Open a character collection", "The file could not be read: " + ex.Message, ["OK"]);
            return;
        }

        if (items.Count == 0)
        {
            Say("There were no characters in that file.");
            return;
        }

        bool replace = false;
        if (_tray.Count > 0)
        {
            var (button, _) = PromptDialog.Show("Open a character collection",
                                                $"The file has {items.Count:N0} character{(items.Count == 1 ? "" : "s")}. Add them to this page, replace it, or put them on a page of their own?",
                                                ["Add", "Replace", "New Page", "Cancel"]);
            if (button is < 0 or 3) return;
            replace = button == 1;
            if (button == 2) NewTrayPage(Path.GetFileNameWithoutExtension(dialog.FileName));
        }

        if (replace)
        {
            _tray.Clear();
            _traySel.Clear();
        }

        if (!HasTrayRoom(items.Count)) return;

        _tray.AddRange(items);
        RefreshTray();
        SaveTray();
        Say($"Loaded {items.Count:N0} character{(items.Count == 1 ? "" : "s")} from {Path.GetFileName(dialog.FileName)}.");
    }

    // ---- keeping it ----------------------------------------------------------------------------------------------

    /// <summary>Writes the collection (every page) to the Silo so it is still there next time; silently skipped when no Silo is open.</summary>
    private void SaveTray()
    {
        if (_trayLoading) return;
        try
        {
            var stored = Stored.At<CollectionBook>(TrayPagesKey);
            if (!stored.IsAvailable) return;

            if (_trayBook.Pages.Count == 1 && _tray.Count == 0) stored.Delete();
            else stored.Set(_trayBook);

            // the collection is kept with its pages now; the old single list would only be read again
            var legacy = Stored.At<CollectedCharacter[]>(TrayKey);
            if (legacy.IsAvailable && legacy.Get() is not null) legacy.Delete();
        }
        catch (Exception ex)
        {
            Say("The collection could not be kept in the Silo: " + ex.Message);
        }
    }

    private void LoadTray()
    {
        bool keep = false;
        _trayLoading = true;
        try
        {
            _traySel.Clear();
            if (Stored.At<CollectionBook>(TrayPagesKey).Get() is { } book) _trayBook = CollectionPages.Normalize(book);
            else if (Stored.At<CollectedCharacter[]>(TrayKey).Get() is { } saved) _trayBook = CollectionPages.FromLegacy(saved.Take(TrayLimit));
            else keep = true; // this Silo has none yet: what was collected goes with the person into it
        }
        catch (Exception)
        {
            // an unreadable value: start empty rather than fail to open the tool
        }
        finally
        {
            _trayLoading = false;
        }

        _foldedByPage.Clear();
        _trayAnchor = -1;
        RefreshTray();
        if (keep && _trayBook.Pages.Any(p => p.Items.Count > 0)) SaveTray();
    }
}
