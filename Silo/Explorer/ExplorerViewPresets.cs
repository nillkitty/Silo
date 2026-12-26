using Silo.Design;

namespace Silo.Explorer;

/// <summary>
///     One way the Explorer can show a Silo, chosen from the drop-down in its header. A view does not read the Silo itself: it
///     arranges the nodes <see cref="ExplorerTree.Build" /> made (the grouped tree) into the roots it shows, so every view has
///     the same nodes -- the same keys, commands, details and remembered state -- only placed differently.
/// </summary>
public abstract class ExplorerViewPreset
{
    /// <summary>Identifies the view in the settings; stable across runs.</summary>
    public abstract string Id { get; }

    /// <summary>What the drop-down calls it.</summary>
    public abstract string Name { get; }

    /// <summary>What it shows, for the drop-down's tooltip.</summary>
    public abstract string Description { get; }

    /// <summary>The roots to show, made from the grouped tree (which the view may take apart: it is built afresh for each refresh).</summary>
    public abstract IReadOnlyList<ExplorerNode> Arrange(IReadOnlyList<ExplorerNode> grouped);

    public override string ToString() => Name;
}

/// <summary>The Explorer's views, in the order the drop-down lists them.</summary>
public static class ExplorerViewPresets
{
    public static ExplorerViewPreset Grouped { get; } = new GroupedView();

    public static ExplorerViewPreset Flat { get; } = new FlatView(false);

    public static ExplorerViewPreset FlatByType { get; } = new FlatView(true);

    public static ExplorerViewPreset ByStore { get; } = new StoreView();

    public static IReadOnlyList<ExplorerViewPreset> All { get; } = [Grouped, Flat, FlatByType, ByStore];

    /// <summary>The view with the id; <see cref="Grouped" /> for an unknown or missing one.</summary>
    public static ExplorerViewPreset Find(string? id) => All.FirstOrDefault(v => string.Equals(v.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Grouped;
}

/// <summary>The categorized tree: the Silo with what it keeps in folders by kind, then its connections, then what tools contribute.</summary>
public sealed class GroupedView : ExplorerViewPreset
{
    public override string Id          => "grouped";
    public override string Name        => "Grouped";
    public override string Description => "Everything in the Silo, in folders by kind, then its connections";

    public override IReadOnlyList<ExplorerNode> Arrange(IReadOnlyList<ExplorerNode> grouped) => grouped;
}

/// <summary>
///     The Silo's node holds every named item it keeps in one list by name, whatever its kind: tables, diagrams, bindings,
///     enums, syntaxes, saved objects and the rest. The folders and groups that hold them are left out; an item keeps what is
///     in it (an enum still opens to its values). Only the Silo is flattened: its connections and what tools contribute stay
///     as they are in the grouped tree. Each item shows its kind in gray after its name; the list is sorted by name, or by
///     kind then name.
/// </summary>
public sealed class FlatView(bool byType) : ExplorerViewPreset
{
    /// <summary>Shorter words for kinds whose name is an identifier.</summary>
    private static readonly Dictionary<string, string> ShortKinds = new(StringComparer.OrdinalIgnoreCase) { ["DataBinding"] = "Binding" };

    /// <summary>Kinds that are items in their own right; what is below them are parts of them, not items of the Silo.</summary>
    internal static readonly HashSet<string> ItemKinds = new(StringComparer.OrdinalIgnoreCase)
                                                        {
                                                            "Connection", "Table", "Diagram", "DataBinding", "Enum", "Syntax", "Document"
                                                        };

    /// <summary>Kinds that only hold or stand for other things: never items themselves.</summary>
    internal static readonly HashSet<string> HolderKinds = new(StringComparer.OrdinalIgnoreCase) { "Folder", "World", "Silo", "Placeholder" };

    public override string Id          => byType ? "flat-by-type" : "flat";
    public override string Name        => byType ? "Flat by type" : "Flat by name";
    public override string Description => byType
                                              ? "Everything the Silo keeps in one list by kind, then its connections"
                                              : "Everything the Silo keeps in one list by name, then its connections";

    /// <summary>The word shown after an item's name: its kind, shortened where the kind is an identifier.</summary>
    public static string ShortKind(string kind) => ShortKinds.GetValueOrDefault(kind, kind);

    public override IReadOnlyList<ExplorerNode> Arrange(IReadOnlyList<ExplorerNode> grouped)
    {
        foreach (var silo in grouped.Where(r => string.Equals(r.Kind, "Silo", StringComparison.OrdinalIgnoreCase)))
        {
            var items = new List<ExplorerNode>();
            var seen  = new HashSet<string>(StringComparer.Ordinal);
            foreach (var child in silo.Children)
                Collect(child, items, seen);

            foreach (var item in items) item.KindNote = ShortKind(item.Kind);

            var sorted = byType
                             ? items.OrderBy(i => i.KindNote, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => i.Display, StringComparer.CurrentCultureIgnoreCase)
                             : items.OrderBy(i => i.Display, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => i.KindNote, StringComparer.CurrentCultureIgnoreCase);

            silo.Children.Clear();
            foreach (var item in sorted)
                silo.Children.Add(item);
            silo.LinkParents();
        }

        return grouped;
    }

    /// <summary>Adds the items at or below <paramref name="node" />.</summary>
    private static void Collect(ExplorerNode node, List<ExplorerNode> items, HashSet<string> seen)
    {
        if (string.Equals(node.Kind, "Tool", StringComparison.OrdinalIgnoreCase)) return; // a tool belongs to the app, not to the Silo
        if (string.Equals(node.Kind, "Placeholder", StringComparison.OrdinalIgnoreCase)) return;

        bool holder = HolderKinds.Contains(node.Kind);

        // an item in its own right; or one whose contents are only read when it is opened (nothing to see past it yet); or a leaf
        if (!holder && (ItemKinds.Contains(node.Kind) || node.LoadChildren is not null || node.Children.Count == 0))
        {
            if (seen.Add(node.Key)) items.Add(node);
            return;
        }

        foreach (var child in node.Children)
            Collect(child, items, seen);
    }
}

/// <summary>
///     The Silo's items in folders by the database they are kept in (the Silo's own, the metaverse, a world...), and within a database, the
///     stored values and documents by the prefix of their key (<c>notebook:</c>, <c>unicodeexplorer:</c>, <c>settings.</c>). Like the flat
///     views, only the Silo's node is rearranged; its connections and what tools contribute stay as they are. A folder whose contents are
///     read on demand is listed under "Not read yet" until it is expanded, and its contents are then sorted in.
/// </summary>
public sealed class StoreView : ExplorerViewPreset
{
    private const string NotStored = "Not in the Silo's databases";
    private const string NotRead   = "Not read yet (expand to sort)";

    public override string Id          => "by-store";
    public override string Name        => "By store";
    public override string Description => "Everything the Silo keeps, by the database it is in and the prefix it is stored under, then its connections";

    public override IReadOnlyList<ExplorerNode> Arrange(IReadOnlyList<ExplorerNode> grouped)
    {
        foreach (var silo in grouped.Where(r => string.Equals(r.Kind, "Silo", StringComparison.OrdinalIgnoreCase)))
        {
            var items  = new List<ExplorerNode>();
            var unread = new List<ExplorerNode>();
            var seen   = new HashSet<string>(StringComparer.Ordinal);
            foreach (var child in silo.Children)
                Collect(child, items, unread, seen);

            foreach (var item in items) item.KindNote = FlatView.ShortKind(item.Kind);

            silo.Children.Clear();
            foreach (var store in items.GroupBy(StoreOf).OrderBy(g => Order(g.Key.Realm)).ThenBy(g => g.Key.Name, StringComparer.CurrentCultureIgnoreCase))
                silo.Children.Add(StoreFolder(silo, store.Key, store.ToList()));

            if (unread.Count > 0)
            {
                var folder = Folder($"{silo.Key}/by-store/unread", $"{NotRead} ({unread.Count})", "History", null);
                foreach (var n in unread.OrderBy(n => n.Display, StringComparer.CurrentCultureIgnoreCase)) folder.Children.Add(n);
                silo.Children.Add(folder);
            }

            silo.LinkParents();
        }

        return grouped;
    }

    /// <summary>Where an item is kept: its database (and world), told by its realm.</summary>
    private static (Realm Realm, string Name) StoreOf(ExplorerNode node)
    {
        if (node.Realm == Realm.None) return (Realm.None, NotStored);
        return (node.Realm, Realms.Describe(node.Realm, node.WorldKey));
    }

    private static int Order(Realm realm) => realm switch
                                             {
                                                 Realm.Global    => 0,
                                                 Realm.Meta      => 1,
                                                 Realm.World     => 2,
                                                 Realm.Universal => 3,
                                                 Realm.Scratch   => 4,
                                                 _               => 5
                                             };

    /// <summary>A database's folder: the items with a key prefix in a folder per prefix, then the rest by name.</summary>
    private static ExplorerNode StoreFolder(ExplorerNode silo, (Realm Realm, string Name) store, List<ExplorerNode> items)
    {
        string key    = $"{silo.Key}/by-store/{store.Realm}/{store.Name}";
        var    folder = Folder(key, $"{store.Name} ({items.Count})", store.Realm == Realm.None ? "Plug" : "Database5", store.Realm);

        foreach (var group in items.GroupBy(PrefixOf).OrderBy(g => g.Key is null).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var sorted = group.OrderBy(i => i.Display, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => i.KindNote, StringComparer.CurrentCultureIgnoreCase);
            if (group.Key is null)
            {
                foreach (var item in sorted) folder.Children.Add(item);
                continue;
            }

            var prefix = Folder($"{key}/{group.Key}", $"{group.Key} ({group.Count()})", "DataStructure", store.Realm);
            foreach (var item in sorted) prefix.Children.Add(item);
            folder.Children.Add(prefix);
        }

        return folder;
    }

    /// <summary>
    ///     The prefix of the key a stored value or document is kept under: up to the first colon (<c>notebook:</c>), else up to the first dot
    ///     (<c>settings.</c>). Null for anything else, and for a key with neither.
    /// </summary>
    public static string? PrefixOf(ExplorerNode node)
    {
        switch (node.Model)
        {
            case global::Silo.Notebooks.SiloDocumentItem doc:
                return doc.DocumentKind.Prefix;
            case global::Silo.Connectors.SavedItem saved:
            {
                string k     = saved.Record.Key;
                int    colon = k.IndexOf(':');
                if (colon > 0) return k[..(colon + 1)];
                int dot = k.IndexOf('.');
                return dot > 0 ? k[..(dot + 1)] : null;
            }
            default:
                return null;
        }
    }

    private static ExplorerNode Folder(string key, string header, string icon, Realm? realm)
    {
        return new ExplorerNode(key, header, "Folder", icon) { ExpandByDefault = true, Realm = realm ?? Realm.None };
    }

    /// <summary>Like the flat views' walk, except that a folder whose contents are not read yet is kept (in <paramref name="unread" />).</summary>
    private static void Collect(ExplorerNode node, List<ExplorerNode> items, List<ExplorerNode> unread, HashSet<string> seen)
    {
        if (string.Equals(node.Kind, "Tool", StringComparison.OrdinalIgnoreCase)) return;
        if (string.Equals(node.Kind, "Placeholder", StringComparison.OrdinalIgnoreCase)) return;

        bool holder = FlatView.HolderKinds.Contains(node.Kind);
        if (holder && node.LoadChildren is not null && node.Children.All(c => c.Kind == "Placeholder"))
        {
            if (seen.Add(node.Key)) unread.Add(node);
            return;
        }

        if (!holder && (FlatView.ItemKinds.Contains(node.Kind) || node.LoadChildren is not null || node.Children.Count == 0))
        {
            if (seen.Add(node.Key)) items.Add(node);
            return;
        }

        foreach (var child in node.Children)
            Collect(child, items, unread, seen);
    }
}
