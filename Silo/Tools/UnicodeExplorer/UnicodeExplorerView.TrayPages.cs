using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Silo.Ui.Windows;
using Silo.Unicode;

namespace Silo.Tools.UnicodeExplorer;

/// <summary>
///     The collection's pages: a tab strip over the characters. Everything else in the collection acts on the page shown; a palette made of the
///     collection gets a tab for each page. Characters move between pages from their menu (Move to Page) or by being dropped on a page's tab.
/// </summary>
public sealed partial class UnicodeExplorerView
{
    // ---- the tabs ------------------------------------------------------------------------------------------------

    private void RefreshTrayTabs()
    {
        _trayTabs.Children.Clear();
        for (int i = 0; i < _trayBook.Pages.Count; i++) _trayTabs.Children.Add(TrayTab(i));

        var add = new Button { Content = "+", Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(2, 0, 0, 2), ToolTip = "A new, empty page" };
        add.Click += (_, _) => NewTrayPage(null);
        _trayTabs.Children.Add(add);
    }

    private Border TrayTab(int index)
    {
        var  page    = _trayBook.Pages[index];
        bool current = index == _trayBook.Current;
        var  text    = new TextBlock { Text = $"{page.Name}  ({page.Items.Count:N0})", FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Theme.Text");

        var tab = new Border
                  {
                      Child = text, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 2, 2), BorderThickness = new Thickness(1, 1, 1, current ? 0 : 1),
                      CornerRadius = new CornerRadius(3, 3, 0, 0), Cursor = Cursors.Hand, AllowDrop = true,
                      ToolTip = "Click to show this page; double-click to rename it. Drop characters here to move them onto it (Ctrl+PageUp / Ctrl+PageDown switch pages)"
                  };
        tab.SetResourceReference(Border.BorderBrushProperty, "Theme.Border");
        tab.SetResourceReference(Border.BackgroundProperty, current ? "Theme.Selection" : "Theme.Surface");

        tab.MouseLeftButtonDown += (_, e) =>
                                   {
                                       if (e.ClickCount == 2) RenameTrayPage(index);
                                       else ShowTrayPage(index);
                                       e.Handled = true;
                                   };
        tab.ContextMenu = new ContextMenu();
        tab.ContextMenuOpening += (_, _) =>
                                  {
                                      var menu = tab.ContextMenu!;
                                      menu.Items.Clear();
                                      foreach (var item in TrayPageMenu(index)) menu.Items.Add(item);
                                  };

        // a drop on a tab: characters from another page move onto it, characters from anywhere else are collected on it
        tab.DragEnter += OnTabDragOver;
        tab.DragOver  += OnTabDragOver;
        tab.DragLeave += (_, _) => tab.SetResourceReference(Border.BackgroundProperty, current ? "Theme.Selection" : "Theme.Surface");
        tab.Drop      += (_, e) =>
                         {
                             e.Handled = true;
                             tab.SetResourceReference(Border.BackgroundProperty, current ? "Theme.Selection" : "Theme.Surface");
                             if (GlyphDrag.Read(e.Data) is { } payload) DropOnTrayPage(index, payload);
                         };
        return tab;

        void OnTabDragOver(object sender, DragEventArgs e)
        {
            var payload = GlyphDrag.Read(e.Data);
            e.Effects = payload is null ? DragDropEffects.None : PageOf(payload.Source) is not null ? DragDropEffects.Move : DragDropEffects.Copy;
            if (payload is not null) tab.SetResourceReference(Border.BackgroundProperty, "Theme.SurfaceHover");
            e.Handled = true;
        }
    }

    private IEnumerable<Control> TrayPageMenu(int index)
    {
        var page = _trayBook.Pages[index];
        int last = _trayBook.Pages.Count - 1;
        yield return UiKit.Item("New Page", () => NewTrayPage(null));
        yield return UiKit.Item("Rename Page…", () => RenameTrayPage(index));
        yield return UiKit.Item("Delete Page…", () => DeleteTrayPage(index), _trayBook.Pages.Count > 1, "Delete this page and its characters");
        yield return UiKit.Rule();
        yield return UiKit.Item("Move First", () => MoveTrayPage(index, 0), index > 0);
        yield return UiKit.Item("Move Left", () => MoveTrayPage(index, index - 1), index > 0);
        yield return UiKit.Item("Move Right", () => MoveTrayPage(index, index + 1), index < last);
        yield return UiKit.Item("Move Last", () => MoveTrayPage(index, last), index < last);
        yield return UiKit.Rule();
        yield return UiKit.Item("Create Palette from This Page…", () => CreatePaletteFrom(page.Items.ToList(), false, page.Name, FoldedOf(page)), page.Items.Count > 0,
                                "A palette window with this page's characters, its groups kept");
        yield return UiKit.Item("Create Palette from All Pages…", () => CreatePaletteFromPages(), _trayBook.Pages.Count(p => p.Items.Count > 0) > 0,
                                "A palette window with a tab for each page");
    }

    // ---- pages ---------------------------------------------------------------------------------------------------

    /// <summary>The page whose list the characters were dragged from, or null (from the results, a palette or another program).</summary>
    private CollectionPage? PageOf(object? source) => _trayBook.Pages.FirstOrDefault(p => ReferenceEquals(p.Items, source));

    private void ShowTrayPage(int index)
    {
        if (index < 0 || index >= _trayBook.Pages.Count || index == _trayBook.Current) return;

        _trayBook.Current = index;
        _traySel.Clear();
        _trayAnchor = -1;
        RefreshTray();
        _trayScroll.ScrollToTop();
        SaveTray();
    }

    /// <summary>Adds an empty page after the last and shows it (null: the next "Page N").</summary>
    private void NewTrayPage(string? name)
    {
        var names = _trayBook.Pages.Select(p => p.Name).ToList();
        var page  = new CollectionPage { Name = PaletteRules.UniqueName(names, name ?? CollectionPages.NextName(names), "Page") };
        _trayBook.Pages.Add(page);
        _trayBook.Current = _trayBook.Pages.Count - 1;
        _traySel.Clear();
        _trayAnchor = -1;
        RefreshTray();
        SaveTray();
    }

    private void RenameTrayPage(int index)
    {
        var     page = _trayBook.Pages[index];
        string? name = PromptDialog.Ask("Rename page", "A name for the page (a palette made of the collection names its tab this):", "Rename", page.Name);
        if (string.IsNullOrWhiteSpace(name)) return;

        page.Name = PaletteRules.UniqueName(_trayBook.Pages.Where(p => !ReferenceEquals(p, page)).Select(p => p.Name), name, "Page");
        RefreshTrayTabs();
        SaveTray();
    }

    private void DeleteTrayPage(int index)
    {
        if (_trayBook.Pages.Count <= 1) return;

        var page = _trayBook.Pages[index];
        if (page.Items.Count > 0)
        {
            var (button, _) = PromptDialog.Show("Delete page", $"Delete the page \"{page.Name}\" and its {page.Items.Count:N0} character{(page.Items.Count == 1 ? "" : "s")}?", ["Delete", "Cancel"]);
            if (button != 0) return;
        }

        var shown = _trayBook.Page();
        _trayBook.Pages.RemoveAt(index);
        _foldedByPage.Remove(page);
        _trayBook.Current = ReferenceEquals(shown, page) ? Math.Min(index, _trayBook.Pages.Count - 1) : _trayBook.Pages.IndexOf(shown);
        _traySel.Clear();
        _trayAnchor = -1;
        RefreshTray();
        SaveTray();
    }

    private void MoveTrayPage(int from, int to)
    {
        if (!CollectionPages.MovePage(_trayBook, from, to)) return;

        RefreshTrayTabs();
        SaveTray();
    }

    // ---- moving characters between pages -------------------------------------------------------------------------

    /// <summary>The "Move to Page" submenu of the characters' menu: the other pages, and a new one.</summary>
    private MenuItem MoveToPageItems()
    {
        var item = new MenuItem { Header = "Move to Page", IsEnabled = _traySel.Count > 0 };
        for (int i = 0; i < _trayBook.Pages.Count; i++)
        {
            if (i == _trayBook.Current) continue;

            int target = i;
            item.Items.Add(UiKit.Item(_trayBook.Pages[i].Name.Replace("_", "__"), () => MoveSelectedToPage(target)));
        }

        if (item.Items.Count > 0) item.Items.Add(UiKit.Rule());
        item.Items.Add(UiKit.Item("New Page…", () =>
                                               {
                                                   string? name = PromptDialog.Ask("New page", "A name for the page the selected characters move to:", "Move",
                                                                                   CollectionPages.NextName(_trayBook.Pages.Select(p => p.Name)));
                                                   if (string.IsNullOrWhiteSpace(name)) return;

                                                   var names = _trayBook.Pages.Select(p => p.Name).ToList();
                                                   _trayBook.Pages.Add(new CollectionPage { Name = PaletteRules.UniqueName(names, name, "Page") });
                                                   MoveSelectedToPage(_trayBook.Pages.Count - 1);
                                               }));
        return item;
    }

    private void MoveSelectedToPage(int target)
    {
        var indexes = _traySel.Where(i => i < _tray.Count).ToList();
        if (indexes.Count == 0) return;

        int moved = MoveBetweenPages(_trayBook.Page(), indexes, _trayBook.Pages[target]);
        _traySel.Clear();
        _trayAnchor = -1;
        RefreshTray();
        SaveTray();
        Say($"Moved {moved:N0} character{(moved == 1 ? "" : "s")} to {_trayBook.Pages[target].Name}.");
    }

    /// <summary>A drop on a page's tab: characters from a page move to the end of it; characters from anywhere else are collected there.</summary>
    private void DropOnTrayPage(int target, GlyphDrag.Payload payload)
    {
        var page = _trayBook.Pages[target];
        int count;
        if (PageOf(payload.Source) is { } from)
        {
            if (ReferenceEquals(from, page)) return;

            count = MoveBetweenPages(from, payload.Indexes, page);
            if (ReferenceEquals(from, _trayBook.Page())) _traySel.Clear();
        }
        else
        {
            var have  = page.Items.Select(c => c.CodePoint.Value).ToHashSet();
            var fresh = payload.CodePoints.Where(have.Add).Where(IsCollectable).ToList();
            if (page.Items.Count + fresh.Count > TrayLimit)
            {
                Say($"A page holds up to {TrayLimit:N0} characters.");
                return;
            }

            page.Items.AddRange(fresh.Select(v => new CollectedCharacter(new CodePoint(v))));
            count = fresh.Count;
        }

        RefreshTray();
        SaveTray();
        Say(count == 0 ? $"Those characters are already on {page.Name}." : $"{count:N0} character{(count == 1 ? "" : "s")} now on {page.Name}.");
    }

    /// <summary>Moves the characters at <paramref name="indexes" /> of one page to the end of another, in their groups; returns how many moved.</summary>
    private int MoveBetweenPages(CollectionPage from, IEnumerable<int> indexes, CollectionPage to)
    {
        var picked = indexes.Where(i => i >= 0 && i < from.Items.Count).Distinct().OrderBy(i => i).ToList();
        if (picked.Count == 0 || to.Items.Count + picked.Count > TrayLimit)
        {
            if (picked.Count > 0) Say($"A page holds up to {TrayLimit:N0} characters.");
            return 0;
        }

        var items = picked.Select(i => from.Items[i]).ToList();
        foreach (int i in picked.OrderByDescending(i => i)) from.Items.RemoveAt(i);
        to.Items.AddRange(items);
        return items.Count;
    }

    // ---- palettes ------------------------------------------------------------------------------------------------

    /// <summary>Asks for a name and makes a palette with a tab for each page that has characters.</summary>
    private void CreatePaletteFromPages()
    {
        var pages = PaletteRules.PagesFromCollectionPages(_trayBook.Pages, FoldedOf);
        if (pages.Count == 0)
        {
            Say("There are no characters to make a palette of.");
            return;
        }

        int     chars = pages.Sum(p => p.CodePoints.Count);
        string? name  = PromptDialog.Ask("Create palette", $"A palette of {pages.Count:N0} tab{(pages.Count == 1 ? "" : "s")} ({string.Join(", ", pages.Select(p => p.Name))}) " +
                                                           $"with {chars:N0} character{(chars == 1 ? "" : "s")}. What is it called?", "Create", "Palette");
        if (name is null) return;

        PaletteService.Current.Start();
        PaletteService.Current.CreateWithPages(name, pages);
    }
}
