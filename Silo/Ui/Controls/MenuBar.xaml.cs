using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Serilog;
using Silo.Commanding;
using Silo.Design;
using Silo.Drawio.Host;
using Silo.Model;
using Silo.Projects;
using Silo.Tabular;
using Silo.Tasks;
using Silo.Toolbar;
using Silo.Ui.Documents;
using Silo.Ui.Panes;

namespace Silo.Ui;

/// <summary>
///     Interaction logic for MenuBar.xaml
/// </summary>
public partial class MenuBar : Menu
{
    /// <summary>The longest a window's name is in a menu; a page's title can be a whole sentence.</summary>
    private const int WindowNameLimit = 40;

    // ---- the menus made from the layout -------------------------------------------------------------

    /// <summary>The menus made from the layout (<see cref="MenuSettings" />), by id.</summary>
    private readonly Dictionary<string, MenuItem> _menus = [];

    /// <summary>The items listing the pop-out windows in the View menu.</summary>
    private readonly List<Control> _windowItems = [];

    // ---- the menus of the active diagram pane -------------------------------------------------------

    /// <summary>The Font menu, while a diagram pane is active (<see cref="DrawioView.Active" />).</summary>
    private MenuItem? _fontMenu;

    // ---- "Unsaved changes", right of the Help menu --------------------------------------------------

    private MenuItem? _unsaved;
    private OpenSilo? _watchedSilo;

    private MainWindow? Main => Window.GetWindow(this) as MainWindow;

    /// <summary>Red text that shows while the active Silo has unsaved changes; clicking it saves the Silo.</summary>
    private MenuItem UnsavedItem
    {
        get
        {
            if (_unsaved is not null) return _unsaved;

            var text = new TextBlock
                       {
                           Text       = "Unsaved changes", FontWeight = FontWeights.SemiBold,
                           Foreground = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D))
                       };
            _unsaved = new MenuItem
                       {
                           Name   = "UnsavedMarker", Header = text, Visibility = Visibility.Collapsed, Cursor = Cursors.Hand,
                           Margin = new Thickness(12, 0, 0, 0)
                       };
            _unsaved.Click += (_, _) => SaveActive();
            return _unsaved;
        }
    }

    /// <summary>
    ///     Makes the menu bar's menus from the layout: each is filled in from the groups it lists each time it opens, so what
    ///     components add
    ///     (<see cref="MenuCommands" />) and what the selection and the open Silo make available is always current. The View
    ///     menu is the one made in XAML.
    /// </summary>
    private void BuildMenus()
    {
        var native = Items.OfType<MenuItem>()
                          .Where(m => m.Name.Length > 0)
                          .ToDictionary(m => m.Name, m => m); // the menus made here have no name
        Items.Clear();
        _menus.Clear();

        foreach (var def in MenuSettings.Layout.Menus)
        {
            if (def.Native)
            {
                if (native.TryGetValue(def.Id + "Menu", out var existing)) Items.Add(existing);
                continue;
            }

            var menu = new MenuItem { Header = def.Header, Tag = def };

            // an empty menu item cannot open, so SubmenuOpened would never come: this stand-in is replaced each time the menu opens
            menu.Items.Add(new MenuItem { Header = "(loading)", IsEnabled = false });
            menu.SubmenuOpened += GroupMenu_SubmenuOpened;
            _menus[def.Id]     =  menu;
            Items.Add(menu);
        }

        _fontMenu = null;
        RefreshDiagramMenus();

        // the unsaved-changes marker stays the last thing on the bar, right of Help
        Items.Add(UnsavedItem);
        RefreshUnsaved();
    }

    private void WatchActiveSilo()
    {
        if (_watchedSilo is not null) _watchedSilo.StateChanged -= OnSiloStateChanged;
        _watchedSilo = App.Instance?.ActiveSilo;
        if (_watchedSilo is not null) _watchedSilo.StateChanged += OnSiloStateChanged;
        RefreshUnsaved();
    }

    private void OnSiloStateChanged(object? sender, EventArgs e)
    {
        Dispatcher.InvokeAsync(RefreshUnsaved);
    }

    private void RefreshUnsaved()
    {
        var  item  = UnsavedItem;
        bool dirty = _watchedSilo is { IsDirty: true };
        item.Visibility = dirty ? Visibility.Visible : Visibility.Collapsed;
        item.ToolTip    = dirty ? $"{_watchedSilo!.Name ?? "This Silo"} has changes that are not saved. Click to save it (Ctrl+S)." : null;
    }

    private void SaveActive()
    {
        if (App.Instance?.ActiveSilo is not { } silo) return;

        ICommand save = silo.Commands.SaveSilo;
        if (save.CanExecute(null)) save.Execute(null);
    }

    /// <summary>
    ///     Adds the Font menu when a diagram pane becomes active (after the Diagram menu, else before Tools / Help),
    ///     removes it when none is.
    /// </summary>
    private void RefreshDiagramMenus()
    {
        bool want = DrawioView.Active is not null;
        if (want == _fontMenu is not null) return;

        if (!want)
        {
            Items.Remove(_fontMenu);
            _fontMenu = null;
            return;
        }

        _fontMenu = DrawioFontMenu.Create();
        int at = Items.Count;
        if (_menus.TryGetValue(MenuGroups.DiagramMenu, out var diagram) && Items.IndexOf(diagram) is >= 0 and var d) at = d + 1;
        else if ((_menus.TryGetValue(MenuGroups.ToolsMenu, out var before) || _menus.TryGetValue(MenuGroups.HelpMenu, out before)) &&
                 Items.IndexOf(before) is >= 0 and var b) at = b;
        if (_unsaved is not null && Items.IndexOf(_unsaved) is >= 0 and var u && u < at) at = u; // the marker stays last
        Items.Insert(at, _fontMenu);
    }

    private void GroupMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        // nested submenus raise this too, and it bubbles up here
        if (!ReferenceEquals(e.OriginalSource, sender) || sender is not MenuItem { Tag: MenuDef def } menu) return;

        var ctx = new MenuContext(Main, NodeCommandHub.Current);
        menu.Items.Clear();
        try
        {
            FillMenu(menu, def, ctx);

            // the active document's own editing entries, below the standard ones
            if (def.Id == MenuGroups.EditMenu) AddDocumentEditEntries(menu);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Building the {menu} menu failed", def.Id);
        }

        // never leave it empty: a menu item with no items cannot open again
        if (menu.Items.Count == 0)
            menu.Items.Add(new MenuItem { Header = def.EmptyText ?? "(nothing here)", IsEnabled = false });
    }

    /// <summary>
    ///     Puts the layout's groups in the menu: each block, a separator between blocks that have entries, a block that
    ///     is a submenu as one.
    /// </summary>
    /// <summary>
    ///     The Silo menu's entries, for the right-click menu of the Silo's own Explorer node (the menu bar and the node offer
    ///     the
    ///     same things). The New block is left out: the node's menu starts with its own New menu.
    /// </summary>
    public static IReadOnlyList<Control> SiloMenuEntries(MenuContext ctx)
    {
        var def = MenuSettings.Layout.Menus.FirstOrDefault(m => m.Id == MenuGroups.SiloMenu);
        if (def is null) return [];

        var trimmed = new MenuDef
                      {
                          Id       = def.Id, Header = def.Header,
                          Sections = [.. def.Sections.Where(s => s.Group != MenuGroups.CreationList)]
                      };
        var holder = new MenuItem();
        try
        {
            FillMenu(holder, trimmed, ctx);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Building the Silo menu for the Explorer failed");
        }

        var items = holder.Items.Cast<Control>().ToList();
        holder.Items.Clear();
        return items;
    }

    internal static void FillMenu(MenuItem menu, MenuDef def, MenuContext ctx)
    {
        foreach (var section in def.Sections)
        {
            var entries = MenuCommands.Entries(section.Group == MenuGroups.Default ? def.Id : section.Group, ctx);
            if (entries.Count == 0) continue;

            if (menu.Items.Count > 0 && menu.Items[^1] is not Separator) menu.Items.Add(new Separator());

            if (section.Submenu is { Length: > 0 } header)
            {
                var sub = new MenuItem { Header = header };
                foreach (var entry in entries) sub.Items.Add(entry);
                menu.Items.Add(sub);
            }
            else
            {
                foreach (var entry in entries) menu.Items.Add(entry);
            }
        }

        while (menu.Items.Count > 0 && menu.Items[^1] is Separator) menu.Items.RemoveAt(menu.Items.Count - 1);
    }

    private void AddDocumentEditEntries(MenuItem editMenu)
    {
        var entries = new List<EditEntry>();
        try
        {
            if (Main?.ActiveEditContributor is { } contributor) entries.AddRange(contributor.EditEntries());
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Building the document's Edit entries failed");
        }

        if (entries.Count > 0 && editMenu.Items.Count > 0) editMenu.Items.Add(new Separator());
        foreach (var entry in entries) editMenu.Items.Add(entry.ToMenuElement());
    }
    // ---- View ----------------------------------------------------------------------------------

    /// <summary>
    ///     Refreshes the pane check marks from what is actually showing (a pane can be closed with its own X), and the
    ///     list of windows.
    /// </summary>
    private void HideEmptyCounted_Click(object sender, RoutedEventArgs e)
    {
        AppDesignSettings.Instance.HideEmptyCountedFolders = HideEmptyCounted.IsChecked;
    }

    /// <summary>View > Show Enum Members: whether the Explorer lists an enum's values under it.</summary>
    private void ShowEnumMembers_Click(object sender, RoutedEventArgs e)
    {
        AppDesignSettings.Instance.ShowEnumMembers = ShowEnumMembers.IsChecked;
    }

    private void ViewMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        // nested submenus (Theme, User Level) raise this too, and it bubbles up here
        if (!ReferenceEquals(e.OriginalSource, sender) || Main is not { } main)
            return;

        HideEmptyCounted.IsChecked = AppDesignSettings.Instance.HideEmptyCountedFolders;
        ShowEnumMembers.IsChecked  = AppDesignSettings.Instance.ShowEnumMembers;
        ViewExplorer.IsChecked     = main.IsExplorerOpen;
        ViewProperties.IsChecked   = main.IsPropertiesOpen;
        ViewToolbox.IsChecked      = main.IsToolboxOpen;
        ViewProblems.IsChecked     = ProblemsTool.Current?.IsChecked ?? false;
        ViewTasks.IsChecked        = TasksTool.Current?.IsChecked    ?? false;
        ViewSelectedItem.IsChecked = main.IsSelectedItemOpen;
        ViewToolbar.IsChecked      = ToolbarSettings.Visible;
        ViewTerminalPane.IsChecked = TerminalTool.Current?.IsChecked ?? false;

        // a panel the Silo's mode disables cannot be opened while it is on
        var mode = ProjectModes.Active;
        ViewExplorer.IsEnabled     = !mode.RoleOf(CommonPanel.Explorer).IsDisabled();
        ViewProperties.IsEnabled   = !mode.RoleOf(CommonPanel.Properties).IsDisabled();
        ViewToolbox.IsEnabled      = !mode.RoleOf(CommonPanel.Toolbox).IsDisabled();
        ViewProblems.IsEnabled     = !mode.RoleOf(CommonPanel.Problems).IsDisabled();
        ViewTasks.IsEnabled        = !mode.RoleOf(CommonPanel.Tasks).IsDisabled();
        ViewSelectedItem.IsEnabled = !mode.RoleOf(CommonPanel.Current).IsDisabled();
        ViewTerminalPane.IsEnabled = !mode.RoleOf(CommonPanel.Terminal).IsDisabled();

        RefreshWindowItems();
    }

    private void Dashboard_Click(object sender, RoutedEventArgs e)
    {
        DashboardView.Open();
    }

    /// <summary>Lists the tables that were popped out into windows, each with Show / Return to tab / Close.</summary>
    private void RefreshWindowItems()
    {
        foreach (var item in _windowItems) ViewMenu.Items.Remove(item);
        _windowItems.Clear();

        var windows = TableEditors.PopOutWindows.OrderBy(w => w.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        ViewWindowsSeparator.Visibility = windows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var window in windows)
        {
            var w = window;

            // "_" would make the next letter an access key
            var entry = new MenuItem { Header = "Window: " + Shorten(w.Title), ToolTip = w.Title };
            entry.Items.Add(Item("_Show",          w.Reveal));
            entry.Items.Add(Item("_Return to tab", w.ReturnToTab));
            entry.Items.Add(Item("_Close",         w.Close));

            ViewMenu.Items.Add(entry);
            _windowItems.Add(entry);
        }
    }

    /// <summary>
    ///     A window's title for a menu: cut at <see cref="WindowNameLimit" /> characters with an ellipsis, and with "_"
    ///     doubled (it would make the next letter an access key).
    /// </summary>
    internal static string Shorten(string? title, int limit = WindowNameLimit)
    {
        string text                   = (title ?? string.Empty).Trim();
        if (text.Length > limit) text = text[..(limit - 1)].TrimEnd() + "\u2026";
        return text.Replace("_", "__");
    }

    private static MenuItem Item(string header, Action click)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => click();
        return item;
    }

    private void ViewToolbar_Click(object sender, RoutedEventArgs e)
    {
        // IsCheckable has already flipped the check mark: it now says what the person asked for
        ToolbarSettings.Visible = ViewToolbar.IsChecked;
    }

    private void CustomizeToolbar_Click(object sender, RoutedEventArgs e)
    {
        CustomizeToolbarWindow.ShowFor(Main);
    }

    private void ResetToolbar_Click(object sender, RoutedEventArgs e)
    {
        ToolbarSettings.Reset();
    }

    private void ResetLayout_Click(object sender, RoutedEventArgs e)
    {
        Main?.ResetWindowLayout();
    }

    private void ViewPane_Click(object sender, RoutedEventArgs e)
    {
        if (Main is not { } main || sender is not MenuItem item)
            return;

        // IsCheckable has already flipped the check mark: it now says what the person asked for
        if (ReferenceEquals(item, ViewExplorer))
        {
            main.SetExplorerOpen(item.IsChecked);
        }
        else if (ReferenceEquals(item, ViewProperties))
        {
            main.SetPropertiesOpen(item.IsChecked);
        }
        else if (ReferenceEquals(item, ViewToolbox))
        {
            main.SetToolboxOpen(item.IsChecked);
        }
        else if (ReferenceEquals(item, ViewProblems))
        {
            if (ProblemsTool.Current is not { } problems) return;
            if (item.IsChecked) problems.Show();
            else if (problems.IsChecked) problems.Toggle();
            item.IsChecked = problems.IsChecked;
        }
        else if (ReferenceEquals(item, ViewTasks))
        {
            if (TasksTool.Current is not { } tasks) return;
            if (item.IsChecked) tasks.Show();
            else if (tasks.IsChecked) tasks.Toggle();
            item.IsChecked = tasks.IsChecked;
        }
        else if (ReferenceEquals(item, ViewTerminalPane))
        {
            if (TerminalTool.Current is not { } terminal) return;
            if (item.IsChecked != terminal.IsChecked) TerminalTool.TogglePane();
            item.IsChecked = terminal.IsChecked;
        }
        else if (ReferenceEquals(item, ViewSelectedItem))
        {
            main.SetSelectedItemOpen(item.IsChecked);
            item.IsChecked = main.IsSelectedItemOpen; // nothing selected: nothing opened
        }
    }

    private void Terminal_Click(object sender, RoutedEventArgs e)
    {
        Main?.StatusStrip.Terminal.FocusInput();
    }

    private void TerminalLog_Click(object sender, RoutedEventArgs e)
    {
        Main?.ShowTerminalLog();
    }

    public MenuBar()
    {
        InitializeComponent();
        BuildMenus();
        MenuSettings.Changed     += (_, _) => Dispatcher.InvokeAsync(BuildMenus);
        DrawioView.ActiveChanged += (_, _) => Dispatcher.InvokeAsync(RefreshDiagramMenus);
        if (App.Instance is { } app) app.ActiveSiloChanged += (_, _) => Dispatcher.InvokeAsync(WatchActiveSilo);
        WatchActiveSilo();

        // MenuBar derives from Menu, and an implicit style only applies to its exact target type, so the themed Menu
        // style (background, text color) is asked for explicitly
        SetResourceReference(StyleProperty, typeof(Menu));
    }
}