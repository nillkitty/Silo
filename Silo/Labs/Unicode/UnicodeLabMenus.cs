using System.Collections;
using System.Windows.Controls;
using Silo.Commanding;
using Silo.Tools.UnicodeExplorer;

namespace Silo.Labs.Unicode;

/// <summary>
///     The Unicode Lab's menus for the Lab window, made from the browser's own menu items. The browser makes its items afresh each time they are asked
///     for (so the check marks, the blocks and scripts and what is enabled are as they are then); a <see cref="LiveCommands" /> list does the same for
///     the window, turning each item into a <see cref="ProvidedCommand" /> that clicks the item as it is when the command runs.
/// </summary>
internal static class UnicodeLabMenus
{
    public const string Palette   = "_Palette";
    public const string Developer = "_Developer";

    public static IReadOnlyList<LabMenu> For(UnicodeExplorerView view)
    {
        return
        [
            new LabMenu("_File", new LiveCommands("file", view.FileItems, true)),
            new LabMenu("_Edit", new LiveCommands("edit", view.EditItems, true)),
            // the filters: one dropdown each on the toolbar, rather than a button for every block
            new LabMenu("F_ilter",
                        [
                            Sub("filter:category", "_Category", "Analysis", view.CategoryItems, "Only the characters of a general category"),
                            Sub("filter:block", "_Block", "Layers", view.BlockItems, "Only the characters of a block; Manage Blocks switches whole blocks on and off"),
                            Sub("filter:script", "_Script", "Document", view.ScriptItems, "Only the characters of a script"),
                            Sub("filter:glyph", "_Glyph", "Unicode", view.GlyphFilterItems, "By kind, Unicode version or color mark")
                        ]),
            new LabMenu("_View", new LiveCommands("view", view.ViewItems, true)),
            new LabMenu(Palette, new LiveCommands("palette", view.PaletteItems, true)),
            new LabMenu(Developer, new LiveCommands("developer", view.DeveloperItems, true)),
            new LabMenu("_Help", new LiveCommands("help", view.HelpItems, true))
        ];
    }

    private static ProvidedCommand Sub(string id, string header, string icon, Func<IEnumerable<Control>> items, string tip)
    {
        return new ProvidedCommand(id, header, new DelegateCommand(_ => { }), IconKey: icon, ToolTip: tip, Placement: CommandPlacement.Toolbar,
                                   Children: new LiveCommands(id, items, false));
    }

    /// <summary>
    ///     The browser's items as commands, made again each time the list is read (once within a moment: the window reads the count and then the
    ///     items). A separator is a null at the top of a menu (<paramref name="top" />); inside a submenu, which has no nulls, it starts another
    ///     unnamed group. A command finds its item again by id when it runs, or is asked whether it can, so it acts on the browser as it is then.
    /// </summary>
    private sealed class LiveCommands(string scope, Func<IEnumerable<Control>> items, bool top) : IReadOnlyList<ProvidedCommand>
    {
        private readonly Dictionary<string, MenuItem> _items = new(StringComparer.Ordinal);
        private          List<ProvidedCommand?>?      _made;
        private          long                         _madeAt;

        private List<ProvidedCommand?> Current
        {
            get
            {
                long now = Environment.TickCount64;
                if (_made is null || now - _madeAt > 100)
                {
                    _items.Clear();
                    _made   = Convert(scope, items(), top);
                    _madeAt = now;
                }

                return _made;
            }
        }

        public int Count => Current.Count;

        // a null is a separator (only at the top of a menu: LabMenu's items may be null)
        public ProvidedCommand this[int index] => Current[index]!;

        public IEnumerator<ProvidedCommand> GetEnumerator() => Current.Select(c => c!).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>The item with this id as the browser makes it now.</summary>
        private MenuItem? Find(string id)
        {
            _ = Current;
            return _items.GetValueOrDefault(id);
        }

        private List<ProvidedCommand?> Convert(string path, IEnumerable<Control> controls, bool atTop)
        {
            var  list  = new List<ProvidedCommand?>();
            bool other = false; // which of the two unnamed groups a submenu's entries are in (null or ""): changing it puts a separator between them
            foreach (var control in controls)
            {
                switch (control)
                {
                    case Separator:
                        if (atTop) list.Add(null);
                        else other = !other;
                        break;
                    case MenuItem item when Convert(path, item) is { } command:
                        list.Add(atTop ? command : command with { Group = other ? string.Empty : null });
                        break;
                }
            }

            return list;
        }

        /// <summary>The item as a command: its header, tooltip (with its shortcut, which stays the browser's own), check mark and whether it is enabled.</summary>
        private ProvidedCommand? Convert(string path, MenuItem item)
        {
            if (item.Header is not string header || header.Length == 0) return null;

            string id = $"unicode:{path}:{Slug(header)}";
            _items.TryAdd(id, item);

            string  escaped = header.Replace("_", "__");
            string? tip     = item.ToolTip as string;
            if (item.InputGestureText is { Length: > 0 } gesture) tip = string.IsNullOrEmpty(tip) ? gesture : $"{tip} ({gesture})";

            Func<bool>? isChecked = item.IsCheckable ? () => Find(id)?.IsChecked == true : null;
            if (item.Items.Count > 0)
            {
                var children = Convert(id, item.Items.OfType<Control>(), false).OfType<ProvidedCommand>().ToList();
                return new ProvidedCommand(id, escaped, new DelegateCommand(_ => { }, _ => Find(id)?.IsEnabled ?? true), ToolTip: tip, IsChecked: isChecked, Children: children);
            }

            return new ProvidedCommand(id, escaped,
                                       new DelegateCommand(_ =>
                                                           {
                                                               if (Find(id) is { IsEnabled: true } now) now.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, now));
                                                           }, _ => Find(id)?.IsEnabled ?? false),
                                       ToolTip: tip, IsChecked: isChecked);
        }
    }

    private static string Slug(string header)
    {
        var chars = header.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray();
        return new string(chars).Trim('-');
    }
}
