using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Threading;
using Silo.Model;
using Silo.Ui.Documents;
using Silo.ViewModel;

using Silo.Design;
namespace Silo.Explorer;

/// <summary>
///     Turns the <see cref="SiloNode" />s that connections, tools and documents contribute (see
///     <see cref="INodeProvider" />
///     and <see cref="NodeHost" />) into <see cref="ExplorerNode" />s, so they show up as roots of the Explorer tree.
/// </summary>
public static class ProvidedNodes
{
    /// <summary>
    ///     The Explorer roots for everything contributed to the app (tools) and to <paramref name="silo" /> (connections,
    ///     documents).
    /// </summary>
    public static IEnumerable<ExplorerNode> For(OpenSilo silo)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        NodeUriCheck.Reset(); // the tree is being built again: every node is checked afresh

        foreach (var (host, scope) in Hosts(silo))
        {
            var roots = host.Roots;
            for (int i = 0; i < roots.Count; i++)
                yield return Adapt(roots[i], scope, i, seen);
        }
    }

    private static IEnumerable<(NodeHost Host, string Scope)> Hosts(OpenSilo silo)
    {
        if (App.Instance?.Nodes is { } app) yield return (app, "app");
        yield return (silo.Nodes, "silo");
    }

    private static ExplorerNode Adapt(SiloNode source, string parentKey, int index, HashSet<string> seen)
    {
        string key  = KeyOf(source, parentKey, index, seen);
        string kind = KindOf(source.DataContext);
        NodeUriCheck.Queue(key, source);

        // children that are read when the node is first expanded: until then it shows a "Loading..." entry, which makes it expandable
        bool lazy = source.ChildLoader is not null && !source.ChildrenLoaded;

        ExplorerNode? self = null;
        var node = new ExplorerNode(key, HeaderOf(source), kind, IconKeyOf(source, kind))
                   {
                       DocKey =
                           source.DataContext is INodeViewProvider
                               ? "provided:" + key
                               : null,
                       Open =
                           source.DataContext is INodeViewProvider
                               provider
                               ? () => provider.BuildView() ??
                                       NodeViews.Build(self!)
                               : null,
                       ExpandByDefault = source.IsExpanded,
                       CollapseOnOpen  = Silo.Connectors.StarterNodes.IsGroup(source.Uri),
                       Stamp = source.Children.Count +
                               (lazy ? "?" : string.Empty),
                       Details = () => DetailsOf(source, kind),
                       Actions = () => ActionsOf(source),
                       Commands =
                           source.DataContext as ICommandProvider,
                       Model    = source.DataContext,
                       // the Silo's own node takes every kind of new thing; a folder says what goes in it
                       NewLocation = (source.DataContext as Silo.Commanding.INewItemContainer)?.NewLocation ?? (kind == "Silo" ? Silo.Commanding.NewLocations.Silo : null),
                       Realm    = (source.DataContext as IRealmed)?.Realm ?? Realm.None,
                       WorldKey = (source.DataContext as IRealmed)?.WorldKey,
                       IsMissing = (source.DataContext as Silo.Contracts.Core.INodeStatus)?.IsMissing ?? false,
                       Activate = ActivateOf(source),
                       LoadChildren =
                           lazy
                               ? () => source.LoadChildrenAsync()
                               : null,
                       Reload =
                           source.ChildLoader is not null
                               ? () => source.ReloadChildrenAsync()
                               : null
                   };

        self = node;
        if (source.ChildLoader is not null) Track(source, node);

        var children = source.Children.ToList();
        for (int i = 0; i < children.Count; i++)
            node.Children.Add(Adapt(children[i], key, i, seen));

        if (lazy && children.Count == 0)
            node.Children.Add(new ExplorerNode(key + "/loading", "Loading...", "Placeholder"));

        return node;
    }

    // ---- a read that ends while the tree still shows "Loading..." ----------------------------------------------------

    private sealed class LoadWatch
    {
        public WeakReference<ExplorerNode>? Latest;
    }

    private static readonly ConditionalWeakTable<SiloNode, LoadWatch> Watches = new();

    /// <summary>
    ///     Keeps hold (weakly) of the newest Explorer node of a node whose children are read on demand, and, once the read is over, makes
    ///     sure that node does not go on showing "Loading..." (a read that found nothing adds no child, so nothing else tells the tree).
    ///     One subscription per source node, however often the tree is rebuilt.
    /// </summary>
    private static void Track(SiloNode source, ExplorerNode node)
    {
        var watch = Watches.GetValue(source, s =>
                                             {
                                                 var created = new LoadWatch();
                                                 s.ChildrenLoadedChanged += (_, _) => OnLoaded(s, created);
                                                 return created;
                                             });
        watch.Latest = new WeakReference<ExplorerNode>(node);
    }

    private static void OnLoaded(SiloNode source, LoadWatch watch)
    {
        if (!source.ChildrenLoaded || Application.Current?.Dispatcher is not { } dispatcher) return;

        // ahead of the rebuild the change of the source queues (at Background): once the children are in place that rebuild finds
        // nothing new and leaves the tree alone
        dispatcher.BeginInvoke(new Action(() =>
                                          {
                                              if (watch.Latest is { } weak && weak.TryGetTarget(out var shown) && source.ChildrenLoaded)
                                                  Splice(source, shown);
                                          }), DispatcherPriority.Normal);
    }

    /// <summary>
    ///     Puts the children <paramref name="source" /> has read under the Explorer node showing it, in place of its "Loading..." entry (or
    ///     what it showed before), so only that node changes on screen. The nodes are made just as a rebuild of the tree would make them
    ///     (same keys and stamps), so the rebuild that follows sees nothing to change.
    /// </summary>
    private static void Splice(SiloNode source, ExplorerNode shown)
    {
        if (shown.ChildrenSpliced is not { } spliced)
        {
            if (shown.Children.Any(c => c.Kind == "Placeholder")) shown.RebuildTree?.Invoke();
            return;
        }

        var seen     = new HashSet<string>(StringComparer.Ordinal);
        var children = source.Children.ToList();
        var made     = new List<ExplorerNode>(children.Count);
        for (int i = 0; i < children.Count; i++)
            made.Add(Adapt(children[i], shown.Key, i, seen));

        shown.Children.Clear();
        foreach (var child in made) shown.Children.Add(child);
        shown.Stamp = source.Children.Count.ToString();
        shown.LinkParents();
        spliced(shown);
    }

    /// <summary>
    ///     Stable across rebuilds (so expansion and selection survive): the path of the node's names down from its scope
    ///     (<c>silo/Your Silo/Saved Objects/Linear</c>), else its place among its siblings when it has no name or another
    ///     node already has the path. Never a URI.
    /// </summary>
    private static string KeyOf(SiloNode source, string parentKey, int index, HashSet<string> seen)
    {
        string name = (source.Text ?? string.Empty).Trim().Replace('/', '_').Replace('\\', '_');
        string key  = name.Length == 0 ? $"{parentKey}/{index}" : $"{parentKey}/{name}";
        if (!seen.Add(key))
        {
            key = $"{parentKey}/{index}";
            seen.Add(key);
        }

        return key;
    }

    private static string HeaderOf(SiloNode source)
    {
        if (!string.IsNullOrWhiteSpace(source.Text)) return source.Text;

        return source.DataContext switch
               {
                   IConnection c => c.DisplayText is { Length: > 0 } name ? name : c.Connector.DisplayName,
                   ITool t => t.Header,
                   IDocumentContent { DocumentTitle: { Length: > 0 } title } => title,
                   var other => other?.ToString() is { Length: > 0 } text ? text : other?.GetType().Name ?? "Node"
               };
    }

    private static string KindOf(object? context)
    {
        return context switch
               {
                   IConnection          => "Connection",
                   INodeDetails details => details.TypeName,
                   ITool                => "Tool",
                   IDocumentContent     => "Document",
                   UIElement            => "Document",
                   null                 => "Node",
                   _                    => context.GetType().Name
               };
    }

    // the Explorer draws icon geometry: a node's icon key (e.g. "Plug") is used when there is such an icon; a picture, or no icon,
    // falls back to the kind's icon
    private static string IconKeyOf(SiloNode source, string kind)
    {
        string? given = source.Icon?.Key;
        if (!string.IsNullOrEmpty(given) && Application.Current?.TryFindResource(given) is Geometry) return given;

        return kind switch
               {
                   "Connection" => "Plug",
                   "Tool"       => "Settings",
                   _            => "Document"
               };
    }

    private static IEnumerable<(string, string)> DetailsOf(SiloNode source, string kind)
    {
        yield return ("Name", HeaderOf(source));
        yield return ("Kind", kind);

        if (source.DataContext is INodeDetails described)
        {
            foreach (var row in described.GetDetails()) yield return row;
            yield break;
        }

        if (source.DataContext is IConnection c)
        {
            yield return ("Connector", c.Connector.DisplayName);
            yield return ("State", c.ConnectionState switch { true => "Connected", false => "Disconnected", _ => "Connectionless" });
        }
        else if (source.DataContext is ITool t)
        {
            yield return ("Open", t.IsChecked ? "Yes" : "No");
        }

        if ((Uri?)source.Uri is { } uri) yield return ("URI", uri.OriginalString);
        if (source.Children.Count > 0) yield return ("Contains", source.Children.Count + " item(s)");
    }

    private static Action? ActivateOf(SiloNode source)
    {
        return source.DataContext switch
               {
                   ITool t               => () => t.Toggle(),
                   Silo.Contracts.Core.INodeActivation a => a.Activate,
                   _                     => null
               };
    }

    private static IEnumerable<ExplorerAction> ActionsOf(SiloNode source)
    {
        switch (source.DataContext)
        {
            case ITool t:
                yield return new ExplorerAction(t.IsChecked ? "_Close" : "_Open", () => t.Toggle());
                break;
            case IConnection c:
                yield return new ExplorerAction("_Open window", () =>
                                                                {
                                                                    if (c.BuildWindow() is { } window) window.Show();
                                                                });
                break;
        }

        // every connection of the Silo can be taken out of it, whatever its kind and whether or not it is connected
        if (App.Instance?.ActiveSilo is { } silo && ConnectionOf(silo, source) is { } connection)
            yield return new ExplorerAction("_Remove Connection...", () => RemoveConnection(silo, connection), "TbDelete", true,
                                            "Takes this connection out of the Silo (nothing it points at is deleted)");
    }

    /// <summary>The Silo's connection that <paramref name="source" /> is the node of (its model, or its node), or null.</summary>
    private static IConnection? ConnectionOf(OpenSilo silo, SiloNode source)
    {
        foreach (var c in silo.Connections)
            if (ReferenceEquals(c, source.DataContext) || ReferenceEquals(c.Node, source))
                return c;

        return null;
    }

    private static void RemoveConnection(OpenSilo silo, IConnection connection)
    {
        string name = connection.DisplayText is { Length: > 0 } text ? text : connection.Node?.Text ?? "this connection";
        var (button, _) = Silo.Ui.Windows.PromptDialog.Show("Remove Connection", $"Remove \"{name}\" from the Silo? Nothing it points at is deleted.", ["_Remove", "Cancel"]);
        if (button != 0) return;

        _ = RemoveAsync();

        async Task RemoveAsync()
        {
            try
            {
                await silo.RemoveConnectionAsync(connection);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Removing the connection {Name} failed", name);
                App.Status($"{name} could not be removed: {ex.Message}");
            }
        }
    }
}